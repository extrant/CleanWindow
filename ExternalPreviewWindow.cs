using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace CleanWindow;

/// <summary>
/// Creates and manages a standalone OS-level window that renders captured game frames.
/// Supports stealth mode to hide the window from the taskbar and Alt+Tab while remaining
/// capturable by OBS via Window Capture.
/// </summary>
internal sealed unsafe class ExternalPreviewWindow : IDisposable
{
    private const int DefaultWidth = 1280;
    private const int DefaultHeight = 720;
    private const int GwlpUserData = -21;
    private const int GwlHwndParent = -8;
    private const uint ErrorClassAlreadyExists = 1410;
    private const uint LwaAlpha = 0x2;

    // Extended window style flags (WS_EX_*).
    private const uint ExToolWindow = 0x00000080;
    private const uint ExNoActivate = 0x08000000;
    private const uint ExLayered = 0x00080000;
    private const uint ExTopmost = 0x00000008;
    private const uint ExTransparent = 0x00000020;
    private const uint ExAppWindow = 0x00040000;

    // SetWindowPos flags (SWP_*).
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChange = 0x0020;

    // HWND z-order constants (not always defined in TerraFX).
    private static readonly HWND HwndBottom = (HWND)1;

    // ShowWindow commands (SW_*).
    private const int SwShownoactivate = 4;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;

    private readonly IPluginLog _log;
    private Thread? _thread;
    private readonly AutoResetEvent _readyEvent = new(false);
    private bool _running;
    private HWND _hwnd;
    private HWND _ownerHwnd;
    private ID3D11Device* _device;
    private IDXGISwapChain* _swapChain;
    private GCHandle _selfHandle;
    private char* _className;
    private char* _windowTitle;
    private bool _classRegistered;
    private readonly object _swapLock = new();

    // Style configuration (can be changed at runtime).
    private string _title = "FFXIV Clean Capture";
    private bool _stealthMode = true;
    private bool _maximized = true;
    private bool _clickThrough = true;
    private byte _opacity = 255;
    private volatile bool _styleDirty;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExternalPreviewWindow"/> class.
    /// </summary>
    /// <param name="log">The plugin logger.</param>
    public ExternalPreviewWindow(IPluginLog log)
    {
        _log = log;
    }

    // ── Public Properties ─────────────────────────────────────────

    /// <summary>
    /// Gets the window handle (zero if not yet created).
    /// </summary>
    public IntPtr WindowHandle => _hwnd != default ? (IntPtr)_hwnd : IntPtr.Zero;

    /// <summary>
    /// Sets initial configuration values before the window is created.
    /// This directly sets the private fields (bypassing the property setters)
    /// so that <c>_styleDirty</c> stays false and the window is created with
    /// the correct style from the start.
    /// </summary>
    public void InitializeFromConfig(string title, bool stealthMode, bool maximized, bool clickThrough, byte opacity)
    {
        _title = title;
        _stealthMode = stealthMode;
        _maximized = maximized;
        _clickThrough = clickThrough;
        _opacity = opacity;
    }

    /// <summary>
    /// Gets or sets the window title. Changes take effect on the next style refresh.
    /// </summary>
    public string Title
    {
        get => _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                _styleDirty = true;
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether stealth mode is enabled.
    /// Stealth mode removes the window from the taskbar and Alt+Tab switcher
    /// by assigning a hidden WS_EX_TOOLWINDOW owner, while keeping the main
    /// window visible to OBS Window Capture.
    /// </summary>
    public bool StealthMode
    {
        get => _stealthMode;
        set
        {
            if (_stealthMode != value)
            {
                _stealthMode = value;
                _styleDirty = true;
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the window is kept maximized.
    /// </summary>
    public bool Maximized
    {
        get => _maximized;
        set
        {
            if (_maximized != value)
            {
                _maximized = value;
                _styleDirty = true;
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether mouse clicks pass through the window.
    /// </summary>
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough != value)
            {
                _clickThrough = value;
                _styleDirty = true;
            }
        }
    }

    /// <summary>
    /// Gets or sets the window opacity (0–255). Only effective in stealth mode.
    /// </summary>
    public byte Opacity
    {
        get => _opacity;
        set
        {
            if (_opacity != value)
            {
                _opacity = value;
                _styleDirty = true;
            }
        }
    }

    // ── Initialization ────────────────────────────────────────────

    /// <summary>
    /// Starts the window thread and waits for initialization.
    /// </summary>
    /// <param name="device">The D3D11 device shared with the game.</param>
    /// <returns><c>true</c> if the window was created successfully.</returns>
    public bool TryInitialize(ID3D11Device* device)
    {
        if (_thread != null)
            return true;
        if (device == null)
            return false;

        _device = device;
        _device->AddRef();
        _selfHandle = GCHandle.Alloc(this);
        _running = true;
        _thread = new Thread(WindowThread)
        {
            IsBackground = true,
            Name = "CleanWindowPreview"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return _readyEvent.WaitOne(TimeSpan.FromSeconds(5));
    }

    // ── Frame Presentation ────────────────────────────────────────

    /// <summary>
    /// Presents a captured texture to the preview window's swap chain.
    /// </summary>
    /// <param name="texture">The source D3D11 texture to display.</param>
    /// <param name="context">The immediate device context.</param>
    /// <param name="sourceWidth">Source texture width.</param>
    /// <param name="sourceHeight">Source texture height.</param>
    public void Present(ID3D11Texture2D* texture, ID3D11DeviceContext* context, uint sourceWidth, uint sourceHeight)
    {
        if (texture == null || context == null)
            return;
        var swap = _swapChain;
        if (swap == null)
            return;

        EnsureBackBufferSize(sourceWidth, sourceHeight);

        lock (_swapLock)
        {
            ID3D11Texture2D* backBuffer = null;
            var texGuid = IID.IID_ID3D11Texture2D;
            if (swap->GetBuffer(0, &texGuid, (void**)&backBuffer) >= 0 && backBuffer != null)
            {
                context->CopyResource((ID3D11Resource*)backBuffer, (ID3D11Resource*)texture);
                backBuffer->Release();
                swap->Present(1, 0);
            }
        }

        // Apply pending style changes on the window thread's message pump.
        if (_styleDirty && _hwnd != default)
        {
            PostMessageW(_hwnd, WM.WM_USER + 0x100, 0, 0);
        }
    }

    private void EnsureBackBufferSize(uint width, uint height)
    {
        if (_swapChain == null || width == 0 || height == 0)
            return;

        DXGI_SWAP_CHAIN_DESC desc = default;
        _swapChain->GetDesc(&desc);
        if (desc.BufferDesc.Width == width && desc.BufferDesc.Height == height)
            return;

        lock (_swapLock)
        {
            _swapChain->ResizeBuffers(0, width, height, desc.BufferDesc.Format, 0);
        }

        // Do NOT resize the window to match the back buffer.
        // The window may be maximized or user-resized; DXGI/DWM stretches the
        // back buffer to fill the window's client area automatically.
    }

    // ── Window Thread ─────────────────────────────────────────────

    private void WindowThread()
    {
        try
        {
            var hInstance = GetModuleHandleW(null);
            _className = AllocUtf16("CleanWindowPreviewClass");

            // Allocate the initial title.
            _windowTitle = AllocUtf16(_title);

            var wc = new WNDCLASSEXW();
            wc.cbSize = (uint)sizeof(WNDCLASSEXW);
            wc.style = CS.CS_HREDRAW | CS.CS_VREDRAW;
            wc.lpfnWndProc = (delegate* unmanaged<HWND, uint, WPARAM, LPARAM, LRESULT>)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&WndProc;
            wc.cbClsExtra = 0;
            wc.cbWndExtra = 0;
            wc.hInstance = hInstance;
            wc.hCursor = LoadCursorW(HINSTANCE.NULL, IDC.IDC_ARROW);
            wc.hbrBackground = HBRUSH.NULL;
            wc.lpszClassName = _className;

            if (RegisterClassExW(&wc) == 0)
            {
                var err = GetLastError();
                if (err != ErrorClassAlreadyExists)
                {
                    _log.Error($"[CleanWindow] RegisterClassExW failed: {err}");
                    _readyEvent.Set();
                    return;
                }
            }
            else
            {
                _classRegistered = true;
            }

            var exStyle = ComputeExtendedStyle();
            uint style = WS.WS_OVERLAPPEDWINDOW | WS.WS_VISIBLE;

            // In stealth mode, create a hidden owner window so the main window
            // disappears from the taskbar and Alt+Tab without using
            // WS_EX_TOOLWINDOW (which hides it from OBS's window picker).
            if (_stealthMode)
            {
                EnsureOwnerWindow();
            }

            _hwnd = CreateWindowExW(
                exStyle,
                _className,
                _windowTitle,
                style,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                DefaultWidth,
                DefaultHeight,
                _stealthMode ? _ownerHwnd : default,
                default,
                hInstance,
                (void*)GCHandle.ToIntPtr(_selfHandle));

            if (_hwnd == default)
            {
                _log.Error($"[CleanWindow] CreateWindowExW failed: {GetLastError()}");
                _readyEvent.Set();
                return;
            }

            // Apply layered window attributes if stealth mode is active.
            ApplyLayeredAttributes();

            if (!CreateSwapChain())
            {
                _readyEvent.Set();
                return;
            }

            ShowWindow(_hwnd, SwShownoactivate);
            UpdateWindow(_hwnd);

            // Maximize the window and place it at the bottom of the z-order.
            // This is only done during initial creation.
            if (_maximized)
            {
                ShowWindow(_hwnd, SwMaximize);
            }
            SetWindowPos(_hwnd, HwndBottom, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate);

            _readyEvent.Set();

            _log.Information("[CleanWindow] External preview window created successfully.");

            MSG msg;
            while (_running && GetMessageW(&msg, default, 0, 0) > 0)
            {
                // Custom message: refresh window style.
                if (msg.message == WM.WM_USER + 0x100)
                {
                    RefreshStyle();
                    continue;
                }

                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[CleanWindow] Window thread exception: {ex}");
            _readyEvent.Set();
        }
    }

    // ── Style Management ──────────────────────────────────────────

    private uint ComputeExtendedStyle()
    {
        uint ex = 0;

        if (_stealthMode)
        {
            // Do NOT set WS_EX_TOOLWINDOW on the capture window — it makes the
            // window invisible to OBS's Window Capture picker.
            //
            // Instead, we assign a hidden WS_EX_TOOLWINDOW *owner* window.
            // Windows hides owned windows from the taskbar / Alt+Tab when their
            // owner is a tool window, while the main window itself remains a
            // normal top-level window that OBS can enumerate and capture.
            ex |= ExNoActivate;

            // WS_EX_LAYERED: allows per-window alpha via SetLayeredWindowAttributes.
            // Only apply when opacity is actually below 255. At full opacity,
            // WS_EX_LAYERED routes the window through DWM's layered composition
            // path, which OBS Window Capture cannot capture properly.
            if (_opacity < 255)
            {
                ex |= ExLayered;
            }
        }
        else
        {
            // Normal mode: show in taskbar.
            ex |= ExAppWindow;
        }

        if (_clickThrough)
        {
            ex |= ExTransparent;
        }

        return ex;
    }

    /// <summary>
    /// Applies layered window alpha attributes. Only effective when WS_EX_LAYERED is set.
    /// </summary>
    private void ApplyLayeredAttributes()
    {
        if (_hwnd == default)
            return;

        var ex = (uint)GetWindowLongPtrW(_hwnd, GWL.GWL_EXSTYLE);
        if ((ex & ExLayered) != 0)
        {
            SetLayeredWindowAttributes(_hwnd, 0, _opacity, LwaAlpha);
        }
    }

    /// <summary>
    /// Refreshes the window's extended style, title, owner, maximized state, and layered attributes.
    /// Called on the window thread when style settings change.
    /// </summary>
    private void RefreshStyle()
    {
        if (_hwnd == default)
            return;

        _styleDirty = false;

        // Update extended style.
        var newEx = ComputeExtendedStyle();
        SetWindowLongPtrW(_hwnd, GWL.GWL_EXSTYLE, (nint)newEx);

        // Update owner for stealth mode.
        if (_stealthMode)
        {
            EnsureOwnerWindow();
            SetWindowLongPtrW(_hwnd, GwlHwndParent, (nint)_ownerHwnd);
        }
        else
        {
            SetWindowLongPtrW(_hwnd, GwlHwndParent, 0);
        }

        // Update window title.
        if (_windowTitle != null)
        {
            Marshal.FreeHGlobal((IntPtr)_windowTitle);
        }
        _windowTitle = AllocUtf16(_title);
        SetWindowTextW(_hwnd, _windowTitle);

        // Apply layered attributes (no-op if WS_EX_LAYERED is not set).
        ApplyLayeredAttributes();

        // Apply maximized / restored state.
        ShowWindow(_hwnd, _maximized ? SwMaximize : SwRestore);

        // Keep the window at the bottom of the z-order.
        SetWindowPos(_hwnd, HwndBottom, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChange);

        // Show without activating.
        ShowWindow(_hwnd, SwShownoactivate);
    }

    // ── Swap Chain ────────────────────────────────────────────────

    private bool CreateSwapChain()
    {
        IDXGIDevice* dxgiDevice = null;
        var riid = IID.IID_IDXGIDevice;
        var hr = ((IUnknown*)_device)->QueryInterface(&riid, (void**)&dxgiDevice);
        if (hr < 0 || dxgiDevice == null)
        {
            _log.Error("[CleanWindow] Failed to get IDXGIDevice.");
            return false;
        }

        IDXGIAdapter* adapter = null;
        dxgiDevice->GetAdapter(&adapter);
        IDXGIFactory* factory = null;
        var factoryGuid = IID.IID_IDXGIFactory;
        adapter->GetParent(&factoryGuid, (void**)&factory);

        DXGI_SWAP_CHAIN_DESC desc = default;
        desc.BufferDesc.Width = DefaultWidth;
        desc.BufferDesc.Height = DefaultHeight;
        desc.BufferDesc.Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferDesc.RefreshRate.Numerator = 60;
        desc.BufferDesc.RefreshRate.Denominator = 1;
        desc.SampleDesc.Count = 1;
        desc.SampleDesc.Quality = 0;
        desc.BufferUsage = DXGI.DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 1;
        desc.OutputWindow = _hwnd;
        desc.Windowed = 1;
        desc.SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_DISCARD;

        IDXGISwapChain* createdSwapChain = null;
        hr = factory->CreateSwapChain((IUnknown*)_device, &desc, &createdSwapChain);
        factory->MakeWindowAssociation(_hwnd, DXGI.DXGI_MWA_NO_ALT_ENTER);

        factory->Release();
        adapter->Release();
        dxgiDevice->Release();

        if (hr < 0 || createdSwapChain == null)
        {
            _log.Error("[CleanWindow] Failed to create SwapChain.");
            return false;
        }

        _swapChain = createdSwapChain;
        return true;
    }

    // ── Message Handling ──────────────────────────────────────────

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (msg == WM.WM_CREATE)
            {
                var create = (CREATESTRUCTW*)lParam.Value;
                SetWindowLongPtrW(hwnd, GwlpUserData, (nint)create->lpCreateParams);
                return DefWindowProcW(hwnd, msg, wParam, lParam);
            }

            var handle = GCHandle.FromIntPtr(GetWindowInstance(hwnd));
            if (handle.IsAllocated && handle.Target is ExternalPreviewWindow window)
            {
                return window.HandleMessage(hwnd, msg, wParam, lParam);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CleanWindow] Preview message error: {ex}");
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private LRESULT HandleMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case WM.WM_CLOSE:
                _running = false;
                DestroyWindow(hwnd);
                return 0;
            case WM.WM_DESTROY:
                SetWindowLongPtrW(hwnd, GwlpUserData, 0);
                PostQuitMessage(0);
                return 0;
            case WM.WM_SIZE:
                var width = (uint)(lParam.Value & 0xFFFF);
                var height = (uint)((lParam.Value >> 16) & 0xFFFF);
                HandleResize(width, height);
                return 0;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void HandleResize(uint width, uint height)
    {
        // Do NOT resize the swap chain here.  The back buffer should always
        // match the source texture size (set in EnsureBackBufferSize), and
        // DXGI/DWM stretches it to fill the window's client area.  Resizing
        // the back buffer to the window size would cause a mismatch with the
        // source texture on the next Present call.
    }

    // ── Cleanup ───────────────────────────────────────────────────

    public void Dispose()
    {
        _running = false;
        if (_hwnd != default)
        {
            PostMessageW(_hwnd, WM.WM_CLOSE, 0, 0);
        }
        _thread?.Join();
        _thread = null;

        if (_swapChain != null)
        {
            _swapChain->Release();
            _swapChain = null;
        }

        if (_hwnd != default)
        {
            DestroyWindow(_hwnd);
            _hwnd = default;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        if (_device != null)
        {
            _device->Release();
            _device = null;
        }

        if (_className != null)
        {
            if (_classRegistered)
            {
                var hInstance = GetModuleHandleW(null);
                UnregisterClassW(_className, hInstance);
            }

            Marshal.FreeHGlobal((IntPtr)_className);
            _className = null;
            _classRegistered = false;
        }

        if (_windowTitle != null)
        {
            Marshal.FreeHGlobal((IntPtr)_windowTitle);
            _windowTitle = null;
        }

        if (_ownerHwnd != default)
        {
            DestroyWindow(_ownerHwnd);
            _ownerHwnd = default;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────

    private static IntPtr GetWindowInstance(HWND hwnd) => (IntPtr)GetWindowLongPtrW(hwnd, GwlpUserData);

    private static char* AllocUtf16(string value)
    {
        var bytes = Encoding.Unicode.GetBytes(value + "\0");
        var ptr = (char*)Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, (IntPtr)ptr, bytes.Length);
        return ptr;
    }

    /// <summary>
    /// Creates a hidden WS_EX_TOOLWINDOW to act as the owner of the main
    /// preview window.  When the main window is owned by a tool window,
    /// Windows hides it from the taskbar and Alt+Tab while the window itself
    /// remains a normal top-level window that OBS can enumerate and capture.
    /// </summary>
    private void EnsureOwnerWindow()
    {
        if (_ownerHwnd != default)
            return;

        var hInstance = GetModuleHandleW(null);
        var staticClass = AllocUtf16("Static");
        var emptyTitle = AllocUtf16("");

        _ownerHwnd = CreateWindowExW(
            ExToolWindow,
            staticClass,
            emptyTitle,
            0, // no visible style
            0, 0, 0, 0,
            default,
            default,
            hInstance,
            null);

        Marshal.FreeHGlobal((IntPtr)staticClass);
        Marshal.FreeHGlobal((IntPtr)emptyTitle);

        if (_ownerHwnd == default)
        {
            _log.Warning($"[CleanWindow] Failed to create stealth owner window: {GetLastError()}");
        }
        else
        {
            _log.Information("[CleanWindow] Stealth owner window created.");
        }
    }
}
