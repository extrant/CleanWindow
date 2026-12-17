using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace CleanWindow;

/// <summary>
/// Hooks the game's DXGI Present call and copies a clean frame from the
/// FFXIV RenderTargetManager for OBS / preview use.
/// </summary>
public sealed unsafe class CleanCapture : IDisposable
{
    private readonly IGameInteropProvider _interopProvider;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly IDalamudPluginInterface _pluginInterface;

    private delegate int PresentDelegate(IntPtr swapChainPtr, int syncInterval, int flags);
    private Hook<PresentDelegate>? _presentHook;

    private readonly RenderTargetManager* _renderTargetManager;

    // Capture configuration.
    private volatile bool _captureRequested;
    private volatile bool _captureIncludeGameUi;
    private int _bufferIndexWithUi = 106;
    private int _bufferIndexWithoutUi = 71;

    // D3D11 resources.
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private ID3D11Texture2D* _captureTexture;
    private ID3D11ShaderResourceView* _captureSrv;
    private ID3D11Texture2D* _outputTexture;
    private ID3D11ShaderResourceView* _outputSrv;
    private ID3D11UnorderedAccessView* _outputUav;
    private ID3D11ComputeShader* _alphaFixShader;

    private int _width;
    private int _height;
    private DXGI_FORMAT _lastFormat = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
    private int _presentSuppression;

    // Address of the game's main DXGI swap chain (Device.Instance()->SwapChain->DXGISwapChain).
    // Published from the framework thread; compared by address only on whatever thread
    // calls Present, so other threads never touch game structures.
    private nint _gameSwapChain;

    // External preview window.
    private bool _externalWindowRequested;
    private ExternalPreviewWindow? _externalPreviewWindow;
    private Configuration? _lastConfig;

    // ── Constructor ───────────────────────────────────────────────

    /// <summary>
    /// Initializes a new instance of the <see cref="CleanCapture"/> class.
    /// </summary>
    /// <param name="pluginInterface">The Dalamud plugin interface.</param>
    /// <param name="interopProvider">The game interop provider for hooking.</param>
    /// <param name="framework">The framework service, used to track the game's main swap chain.</param>
    /// <param name="log">The plugin logger.</param>
    public CleanCapture(
        IDalamudPluginInterface pluginInterface,
        IGameInteropProvider interopProvider,
        IFramework framework,
        IPluginLog log)
    {
        _pluginInterface = pluginInterface ?? throw new ArgumentNullException(nameof(pluginInterface));
        _interopProvider = interopProvider;
        _framework = framework;
        _log = log;
        _renderTargetManager = RenderTargetManager.Instance();
        _framework.Update += OnFrameworkUpdate;
        InitializeHook();
    }

    // ── Main Swap Chain Tracking ──────────────────────────────────

    private void OnFrameworkUpdate(IFramework framework)
    {
        nint address = 0;
        var device = Device.Instance();
        if (device != null)
        {
            var swapChain = device->SwapChain;
            if (swapChain != null)
                address = (nint)swapChain->DXGISwapChain;
        }

        if (Volatile.Read(ref _gameSwapChain) != address)
        {
            Volatile.Write(ref _gameSwapChain, address);
            _log.Debug($"[CleanWindow] Game swap chain: 0x{address:X}");
        }
    }

    // ── Public Properties ─────────────────────────────────────────

    /// <summary>
    /// Gets or sets a value indicating whether a capture should be performed each frame.
    /// </summary>
    public bool CaptureRequested
    {
        get => _captureRequested;
        set => _captureRequested = value;
    }

    /// <summary>
    /// Gets or sets a value indicating whether the captured frame includes game UI elements.
    /// </summary>
    public bool CaptureIncludeGameUi
    {
        get => _captureIncludeGameUi;
        set => _captureIncludeGameUi = value;
    }

    /// <summary>
    /// Gets or sets the RenderTargetManager buffer index for captures WITH game UI.
    /// </summary>
    public int BufferIndexWithUi
    {
        get => _bufferIndexWithUi;
        set => _bufferIndexWithUi = Math.Clamp(value, 0, 150);
    }

    /// <summary>
    /// Gets or sets the RenderTargetManager buffer index for captures WITHOUT game UI.
    /// </summary>
    public int BufferIndexWithoutUi
    {
        get => _bufferIndexWithoutUi;
        set => _bufferIndexWithoutUi = Math.Clamp(value, 0, 150);
    }

    /// <summary>
    /// Gets the output SRV handle for ImGui rendering (in-game preview).
    /// </summary>
    /// <returns>The SRV pointer, or <see cref="IntPtr.Zero"/> if unavailable.</returns>
    public IntPtr GetTextureHandle() => _outputSrv != null ? (IntPtr)_outputSrv : IntPtr.Zero;

    /// <summary>
    /// Gets the dimensions of the captured texture.
    /// </summary>
    /// <returns>A tuple of (width, height).</returns>
    public (int Width, int Height) GetTextureSize() => (_width, _height);

    /// <summary>
    /// Gets the external preview window instance, or <c>null</c> if not created.
    /// </summary>
    internal ExternalPreviewWindow? ExternalWindow => _externalPreviewWindow;

    // ── External Window Management ────────────────────────────────

    /// <summary>
    /// Enables or disables the external system-level preview window.
    /// </summary>
    /// <param name="enabled"><c>true</c> to enable, <c>false</c> to disable.</param>
    public void SetExternalPreviewEnabled(bool enabled)
    {
        _externalWindowRequested = enabled;
        if (!enabled)
        {
            _externalPreviewWindow?.Dispose();
            _externalPreviewWindow = null;
        }
        else
        {
            TryInitializeExternalWindow();
        }
    }

    /// <summary>
    /// Applies configuration settings to the external preview window.
    /// </summary>
    /// <param name="config">The plugin configuration.</param>
    public void ApplyWindowConfig(Configuration config)
    {
        _lastConfig = config;
        if (_externalPreviewWindow == null)
            return;

        _externalPreviewWindow.Title = config.WindowTitle;
        _externalPreviewWindow.StealthMode = config.StealthMode;
        _externalPreviewWindow.Maximized = config.Maximized;
        _externalPreviewWindow.ClickThrough = config.ClickThrough;
        _externalPreviewWindow.Opacity = config.WindowOpacity;
    }

    private void TryInitializeExternalWindow()
    {
        if (!_externalWindowRequested || _externalPreviewWindow != null || _device == null)
            return;

        var preview = new ExternalPreviewWindow(_log);

        // Apply configuration before the window is created so that it starts
        // with the correct style and _styleDirty stays false.
        if (_lastConfig != null)
        {
            preview.InitializeFromConfig(
                _lastConfig.WindowTitle,
                _lastConfig.StealthMode,
                _lastConfig.Maximized,
                _lastConfig.ClickThrough,
                _lastConfig.WindowOpacity);
        }

        if (preview.TryInitialize(_device))
        {
            _externalPreviewWindow = preview;
        }
        else
        {
            preview.Dispose();
            _log.Warning("[CleanWindow] External preview window initialization failed.");
        }
    }

    // ── Hook Initialization ───────────────────────────────────────

    private void InitializeHook()
    {
        DXGI_SWAP_CHAIN_DESC desc = default;
        desc.BufferDesc.Width = 32;
        desc.BufferDesc.Height = 32;
        desc.BufferDesc.Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferDesc.RefreshRate.Numerator = 60;
        desc.BufferDesc.RefreshRate.Denominator = 1;
        desc.SampleDesc.Count = 1;
        desc.SampleDesc.Quality = 0;
        desc.BufferUsage = DXGI.DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 1;
        desc.OutputWindow = (HWND)Process.GetCurrentProcess().MainWindowHandle;
        desc.Windowed = BOOL.TRUE;
        desc.SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_DISCARD;

        IDXGISwapChain* dummySwapChain = null;
        ID3D11Device* dummyDevice = null;
        ID3D11DeviceContext* dummyContext = null;
        var featureLevel = D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0;
        var hr = DirectX.D3D11CreateDeviceAndSwapChain(
            null,
            D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE,
            default,
            (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            &featureLevel,
            1,
            D3D11.D3D11_SDK_VERSION,
            &desc,
            &dummySwapChain,
            &dummyDevice,
            null,
            &dummyContext);

        if (hr < 0 || dummySwapChain == null)
        {
            _log.Error("[CleanWindow] Failed to create dummy SwapChain for hooking.");
            if (dummyContext != null) dummyContext->Release();
            if (dummyDevice != null) dummyDevice->Release();
            return;
        }

        var vtable = *(void***)dummySwapChain;
        var presentPtr = (IntPtr)vtable[8];
        dummyContext->Release();
        dummySwapChain->Release();
        dummyDevice->Release();

        _presentHook = _interopProvider.HookFromAddress<PresentDelegate>(presentPtr, PresentDetour);
        _presentHook.Enable();
        _log.Information($"[CleanWindow] Present hook initialized @0x{presentPtr.ToInt64():X}");
    }

    // ── Present Detour ────────────────────────────────────────────

    private int PresentDetour(IntPtr swapChainPtr, int syncInterval, int flags)
    {
        // The hooked Present is shared by every DXGI swap chain in the process (our own
        // preview window, frame-generation presenters, ImGui viewports, ...). Only the game's
        // main swap chain is captured; every call is still forwarded exactly once below.
        var gameSwapChain = Volatile.Read(ref _gameSwapChain);
        if (_captureRequested &&
            Volatile.Read(ref _presentSuppression) == 0 &&
            gameSwapChain != 0 &&
            swapChainPtr == gameSwapChain)
        {
            try
            {
                CaptureFrame((IDXGISwapChain*)swapChainPtr);
            }
            catch (Exception ex)
            {
                _log.Verbose($"[CleanWindow] Capture failed: {ex.Message}");
            }
        }

        return _presentHook!.Original(swapChainPtr, syncInterval, flags);
    }

    // ── Frame Capture ─────────────────────────────────────────────

    private void CaptureFrame(IDXGISwapChain* swapChain)
    {
        if (swapChain == null)
            return;

        swapChain->AddRef();
        try
        {
            if (!EnsureDevice(swapChain))
                return;

            ID3D11Texture2D* sourceTexture = null;
            var sourceNeedsRelease = false;
            var sourceDesc = new D3D11_TEXTURE2D_DESC();
            try
            {
                sourceTexture = TryGetGameRenderTargetTexture();
                if (sourceTexture != null)
                {
                    ((IUnknown*)sourceTexture)->AddRef();
                    sourceNeedsRelease = true;
                }
                else
                {
                    var texGuid = IID.IID_ID3D11Texture2D;
                    var hr = swapChain->GetBuffer(0, &texGuid, (void**)&sourceTexture);
                    if (hr < 0 || sourceTexture == null)
                        return;
                    sourceNeedsRelease = true;
                }

                sourceTexture->GetDesc(&sourceDesc);
                EnsureTextures(in sourceDesc);
                if (_captureTexture == null || _outputTexture == null)
                    return;

                _context->CopyResource((ID3D11Resource*)_captureTexture, (ID3D11Resource*)sourceTexture);
            }
            finally
            {
                if (sourceNeedsRelease && sourceTexture != null)
                    ((IUnknown*)sourceTexture)->Release();
            }

            FixAlphaChannel((int)sourceDesc.Width, (int)sourceDesc.Height);

            if (_externalPreviewWindow != null)
            {
                var width = (uint)_width;
                var height = (uint)_height;
                RunWithPresentSuppressed(() => _externalPreviewWindow.Present(_outputTexture, _context, width, height));
            }
        }
        finally
        {
            swapChain->Release();
        }
    }

    /// <summary>
    /// Attempts to retrieve the game's render target texture from the RenderTargetManager.
    /// Uses the configured buffer index based on whether UI should be included.
    /// </summary>
    private ID3D11Texture2D* TryGetGameRenderTargetTexture()
    {
        if (_renderTargetManager == null)
            return null;

        var index = _captureIncludeGameUi ? _bufferIndexWithUi : _bufferIndexWithoutUi;
        index = Math.Min(Math.Max(index, 0), 129);

        try
        {
            var rtManagerAddr = ((ulong)_renderTargetManager) + 0x20;
            var texture = *(Texture**)(rtManagerAddr + (ulong)(0x8 * index));
            if (texture == null || texture->D3D11Texture2D == null)
                return null;

            return (ID3D11Texture2D*)texture->D3D11Texture2D;
        }
        catch
        {
            return null;
        }
    }

    // ── Device Management ─────────────────────────────────────────

    /// <summary>
    /// Makes sure the cached device and context belong to the given swap chain.
    /// </summary>
    /// <returns><c>false</c> if the device or its context is unavailable; the frame must be skipped.</returns>
    private bool EnsureDevice(IDXGISwapChain* swapChain)
    {
        ID3D11Device* device = null;
        var deviceGuid = IID.IID_ID3D11Device;
        var hr = swapChain->GetDevice(&deviceGuid, (void**)&device);
        if (hr < 0 || device == null)
            return false;

        if (_device == device)
        {
            device->Release();
            return _context != null;
        }

        var changed = _device != null;
        if (changed)
        {
            // Everything created on the old device is unusable now, including the
            // preview window's swap chain; it is recreated once textures exist again.
            _externalPreviewWindow?.Dispose();
            _externalPreviewWindow = null;
            ReleaseTextures();
            ReleaseCom(ref _alphaFixShader);
            ReleaseCom(ref _context);
            ReleaseCom(ref _device);
        }

        ID3D11DeviceContext* ctx = null;
        device->GetImmediateContext(&ctx);
        if (ctx == null)
        {
            device->Release();
            return false;
        }

        _device = device;
        _context = ctx;
        CreateAlphaFixShader();
        _log.Information(changed
            ? "[CleanWindow] Device changed, reinitialized."
            : "[CleanWindow] Acquired D3D11 device reference.");
        return true;
    }

    // ── Texture Management ────────────────────────────────────────

    private void EnsureTextures(in D3D11_TEXTURE2D_DESC backBufferDesc)
    {
        if (_device == null)
            return;

        if (_captureTexture != null &&
            _width == backBufferDesc.Width &&
            _height == backBufferDesc.Height &&
            _lastFormat == backBufferDesc.Format)
            return;

        ReleaseTextures();

        // Capture texture (copy of source).
        var captureDesc = stackalloc D3D11_TEXTURE2D_DESC[1];
        *captureDesc = backBufferDesc;
        captureDesc->BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
        captureDesc->CPUAccessFlags = 0;
        captureDesc->MiscFlags = 0;
        captureDesc->Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT;

        ID3D11Texture2D* captureTexture = null;
        ThrowIfFailed(_device->CreateTexture2D(captureDesc, null, &captureTexture));
        _captureTexture = captureTexture;

        var captureSrvDesc = stackalloc D3D11_SHADER_RESOURCE_VIEW_DESC[1];
        captureSrvDesc->Format = captureDesc->Format;
        captureSrvDesc->ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D;
        captureSrvDesc->Anonymous.Texture2D.MipLevels = 1;
        captureSrvDesc->Anonymous.Texture2D.MostDetailedMip = 0;
        ID3D11ShaderResourceView* captureSrv = null;
        ThrowIfFailed(_device->CreateShaderResourceView((ID3D11Resource*)_captureTexture, captureSrvDesc, &captureSrv));
        _captureSrv = captureSrv;

        // Output texture (after alpha fix, for OBS / preview).
        var outputDesc = stackalloc D3D11_TEXTURE2D_DESC[1];
        outputDesc->Width = backBufferDesc.Width;
        outputDesc->Height = backBufferDesc.Height;
        outputDesc->MipLevels = 1;
        outputDesc->ArraySize = 1;
        outputDesc->Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        outputDesc->SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 };
        outputDesc->Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT;
        outputDesc->BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS);
        outputDesc->CPUAccessFlags = 0;
        outputDesc->MiscFlags = 0;

        ID3D11Texture2D* outputTexture = null;
        ThrowIfFailed(_device->CreateTexture2D(outputDesc, null, &outputTexture));
        _outputTexture = outputTexture;

        var outputSrvDesc = stackalloc D3D11_SHADER_RESOURCE_VIEW_DESC[1];
        outputSrvDesc->Format = outputDesc->Format;
        outputSrvDesc->ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D;
        outputSrvDesc->Anonymous.Texture2D.MipLevels = 1;
        outputSrvDesc->Anonymous.Texture2D.MostDetailedMip = 0;
        ID3D11ShaderResourceView* outputSrv = null;
        ThrowIfFailed(_device->CreateShaderResourceView((ID3D11Resource*)_outputTexture, outputSrvDesc, &outputSrv));
        _outputSrv = outputSrv;

        var uavDesc = stackalloc D3D11_UNORDERED_ACCESS_VIEW_DESC[1];
        uavDesc->Format = outputDesc->Format;
        uavDesc->ViewDimension = D3D11_UAV_DIMENSION.D3D11_UAV_DIMENSION_TEXTURE2D;
        ID3D11UnorderedAccessView* outputUav = null;
        ThrowIfFailed(_device->CreateUnorderedAccessView((ID3D11Resource*)_outputTexture, uavDesc, &outputUav));
        _outputUav = outputUav;

        _width = (int)backBufferDesc.Width;
        _height = (int)backBufferDesc.Height;
        _lastFormat = backBufferDesc.Format;
        _log.Information($"[CleanWindow] Texture size updated: {_width}x{_height}");

        TryInitializeExternalWindow();
    }

    // ── Alpha Fix Shader ──────────────────────────────────────────

    private void FixAlphaChannel(int width, int height)
    {
        if (_alphaFixShader == null || _captureSrv == null || _outputUav == null)
            return;

        var srv = _captureSrv;
        _context->CSSetShader(_alphaFixShader, null, 0);
        _context->CSSetShaderResources(0, 1, &srv);

        var uav = _outputUav;
        uint append = 0;
        _context->CSSetUnorderedAccessViews(0, 1, &uav, &append);

        uint dispatchX = (uint)Math.Max(1, (width + 7) / 8);
        uint dispatchY = (uint)Math.Max(1, (height + 7) / 8);
        _context->Dispatch(dispatchX, dispatchY, 1);

        ID3D11ShaderResourceView* nullSrv = null;
        _context->CSSetShaderResources(0, 1, &nullSrv);
        ID3D11UnorderedAccessView* nullUav = null;
        uint zero = 0;
        _context->CSSetUnorderedAccessViews(0, 1, &nullUav, &zero);
        _context->CSSetShader(null, null, 0);
    }

    private void CreateAlphaFixShader()
    {
        ReleaseCom(ref _alphaFixShader);
        if (_device == null)
            return;

        const string shaderCode = @"
Texture2D<float4> InputTexture : register(t0);
RWTexture2D<float4> OutputTexture : register(u0);
[numthreads(8, 8, 1)]
void CSMain(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    float4 color = InputTexture[dispatchThreadID.xy];
    color.a = 1.0f;
    OutputTexture[dispatchThreadID.xy] = color;
}";

        var sourceBytes = Encoding.UTF8.GetBytes(shaderCode);
        fixed (byte* shaderPtr = sourceBytes)
        {
            byte* entryPtr = stackalloc byte[16];
            var entrySpan = new Span<byte>(entryPtr, 16);
            var entryLen = Encoding.UTF8.GetBytes("CSMain", entrySpan);
            entrySpan[entryLen] = 0;

            byte* targetPtr = stackalloc byte[16];
            var targetSpan = new Span<byte>(targetPtr, 16);
            var targetLen = Encoding.UTF8.GetBytes("cs_5_0", targetSpan);
            targetSpan[targetLen] = 0;

            ID3DBlob* shaderBlob = null;
            ID3DBlob* errorBlob = null;
            var hr = D3DCompile(
                shaderPtr,
                (nuint)sourceBytes.Length,
                null,
                null,
                null,
                (sbyte*)entryPtr,
                (sbyte*)targetPtr,
                0,
                0,
                &shaderBlob,
                &errorBlob);

            if (hr < 0 || shaderBlob == null)
            {
                string message = "unknown";
                if (errorBlob != null)
                {
                    message = Marshal.PtrToStringAnsi((IntPtr)errorBlob->GetBufferPointer(), (int)errorBlob->GetBufferSize()) ?? "unknown";
                }

                _log.Error($"[CleanWindow] Alpha shader compilation failed: {message}");
                ReleaseBlob(ref errorBlob);
                ReleaseBlob(ref shaderBlob);
                return;
            }

            ID3D11ComputeShader* shader = null;
            ThrowIfFailed(_device->CreateComputeShader(shaderBlob->GetBufferPointer(), shaderBlob->GetBufferSize(), null, &shader));
            ReleaseBlob(ref shaderBlob);
            ReleaseBlob(ref errorBlob);
            _alphaFixShader = shader;
        }
    }

    // ── Suppression Helper ────────────────────────────────────────

    private void RunWithPresentSuppressed(Action action)
    {
        Interlocked.Increment(ref _presentSuppression);
        try
        {
            action();
        }
        finally
        {
            Interlocked.Decrement(ref _presentSuppression);
        }
    }

    // ── Cleanup ───────────────────────────────────────────────────

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(
        void* pSrcData,
        nuint SrcDataSize,
        sbyte* pSourceName,
        void* pDefines,
        ID3DInclude* pInclude,
        sbyte* pEntryPoint,
        sbyte* pTarget,
        uint Flags1,
        uint Flags2,
        ID3DBlob** ppCode,
        ID3DBlob** ppErrorMsgs);

    private static void ThrowIfFailed(int hr)
    {
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    private static void ReleaseBlob(ref ID3DBlob* blob)
    {
        if (blob != null)
        {
            blob->Release();
            blob = null;
        }
    }

    private static void ReleaseCom<T>(ref T* com) where T : unmanaged
    {
        if (com != null)
        {
            ((IUnknown*)com)->Release();
            com = null;
        }
    }

    private void ReleaseTextures()
    {
        ReleaseCom(ref _captureSrv);
        ReleaseCom(ref _outputSrv);
        ReleaseCom(ref _outputUav);
        ReleaseCom(ref _captureTexture);
        ReleaseCom(ref _outputTexture);
        _width = 0;
        _height = 0;
        _lastFormat = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _captureRequested = false;
        _framework.Update -= OnFrameworkUpdate;
        Volatile.Write(ref _gameSwapChain, 0);
        _presentHook?.Disable();
        _presentHook?.Dispose();
        _presentHook = null;

        ReleaseTextures();
        ReleaseCom(ref _alphaFixShader);
        ReleaseCom(ref _context);
        ReleaseCom(ref _device);

        _externalPreviewWindow?.Dispose();
        _externalPreviewWindow = null;
    }
}
