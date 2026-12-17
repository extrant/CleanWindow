using System;
using System.Numerics;
using CleanWindow;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace CleanWindow;

/// <summary>
/// An in-game ImGui window that displays the captured clean frame as a preview overlay.
/// Uses a custom-drawn frame with no native chrome, matching the main window's design language.
/// </summary>
internal sealed class PreviewWindow : Window
{
    private static readonly Vector4 ColText = new(0.788f, 0.82f, 0.851f, 1.0f);
    private static readonly Vector4 ColTextDim = new(0.486f, 0.541f, 0.588f, 1.0f);
    private static readonly Vector4 ColSuccess = new(0.247f, 0.725f, 0.314f, 1.0f);
    private static readonly Vector4 ColAccent = new(0.345f, 0.651f, 1.0f, 1.0f);
    private static readonly Vector4 ColBg = new(0.043f, 0.059f, 0.082f, 1.0f);
    private static readonly Vector4 ColOverlayBg = new(0.059f, 0.075f, 0.102f, 1.0f);

    /// <summary>
    /// Fixed height of the bottom status bar.  Text positions are anchored
    /// relative to this bar so the layout never shifts when the window resizes.
    /// </summary>
    private const float OverlayHeight = 40f;

    private readonly CleanCapture _capture;
    private readonly LocalizationManager _loc;

    /// <summary>
    /// Initializes a new instance of the <see cref="PreviewWindow"/> class.
    /// </summary>
    /// <param name="capture">The capture module providing the texture.</param>
    /// <param name="loc">The localization manager.</param>
    public PreviewWindow(CleanCapture capture, LocalizationManager loc)
        : base("Clean Preview###CleanWindowPreview",
               ImGuiWindowFlags.NoTitleBar
               | ImGuiWindowFlags.NoScrollbar
               | ImGuiWindowFlags.NoScrollWithMouse
               | ImGuiWindowFlags.NoCollapse
               | ImGuiWindowFlags.NoSavedSettings
               | ImGuiWindowFlags.NoBackground,
               false)
    {
        _capture = capture;
        _loc = loc;

        Size = new Vector2(560, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
    }

    /// <inheritdoc />
    public override void Draw()
    {
        var windowPos = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var handle = _capture.GetTextureHandle();
        var (texWidth, texHeight) = _capture.GetTextureSize();
        var hasTexture = handle != IntPtr.Zero && texWidth > 0 && texHeight > 0;

        var drawList = ImGui.GetWindowDrawList();

        // ── Window background ─────────────────────────────────
        drawList.AddRectFilled(
            windowPos, windowPos + windowSize,
            ImGui.ColorConvertFloat4ToU32(ColBg), 8f);

        // ── Texture area: everything above the fixed overlay bar ──
        // The overlay is a separate solid bar at the bottom; the texture
        // never overlaps with it.
        var textureAreaSize = new Vector2(windowSize.X, windowSize.Y - OverlayHeight);
        if (hasTexture && textureAreaSize.X > 0 && textureAreaSize.Y > 0)
        {
            DrawFullFrame(drawList, handle, texWidth, texHeight, windowPos, textureAreaSize);
        }

        // ── Bottom status bar (fixed layout) ──────────────────
        DrawOverlay(drawList, hasTexture, windowPos, windowSize);
    }

    private void DrawFullFrame(ImDrawListPtr drawList, IntPtr textureHandle, int texWidth, int texHeight, Vector2 areaMin, Vector2 areaSize)
    {
        float textureAspect = texWidth / (float)texHeight;
        var renderSize = areaSize;
        float contentAspect = renderSize.X / renderSize.Y;

        if (contentAspect > textureAspect)
        {
            renderSize.X = renderSize.Y * textureAspect;
        }
        else
        {
            renderSize.Y = renderSize.X / textureAspect;
        }

        var renderPos = new Vector2(
            areaMin.X + (areaSize.X - renderSize.X) * 0.5f,
            areaMin.Y + (areaSize.Y - renderSize.Y) * 0.5f);
        var renderEnd = renderPos + renderSize;

        drawList.AddImage(
            new ImTextureID(textureHandle),
            renderPos,
            renderEnd,
            new Vector2(0f, 0f),
            new Vector2(1f, 1f));
    }

    /// <summary>
    /// Draws the bottom status bar.  All text positions are computed from the
    /// bar's own origin so the layout is identical regardless of window size.
    /// </summary>
    private void DrawOverlay(ImDrawListPtr drawList, bool hasTexture, Vector2 windowPos, Vector2 windowSize)
    {
        var overlayMin = new Vector2(windowPos.X, windowPos.Y + windowSize.Y - OverlayHeight);
        var overlayMax = new Vector2(windowPos.X + windowSize.X, windowPos.Y + windowSize.Y);

        // Solid bar background with rounded bottom corners.
        drawList.AddRectFilled(
            overlayMin, overlayMax,
            ImGui.ColorConvertFloat4ToU32(ColOverlayBg),
            8f, ImDrawFlags.RoundCornersBottom);

        // Thin separator line at the top of the bar.
        drawList.AddRectFilled(
            overlayMin,
            new Vector2(overlayMax.X, overlayMin.Y + 1f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.15f, 0.17f, 0.21f, 0.6f)));

        // Vertical center of the bar — the anchor for all text.
        var centerY = overlayMin.Y + OverlayHeight * 0.5f;

        // ── Status indicator (left side) ──────────────────────
        var captureActive = _capture.CaptureRequested;
        var statusColor = hasTexture
            ? (captureActive ? ColSuccess : ColTextDim)
            : ColTextDim;

        // Pulsing dot.
        var dotPos = new Vector2(windowPos.X + 16f, centerY);
        drawList.AddCircleFilled(dotPos, 4f, ImGui.ColorConvertFloat4ToU32(statusColor));

        // Status text.
        var statusText = hasTexture
            ? (captureActive ? _loc.Get("Status.Running", "Running") : _loc.Get("Status.Inactive", "Inactive"))
            : _loc.Get("Status.Waiting", "Waiting for game frame...");

        var statusSize = ImGui.CalcTextSize(statusText);
        drawList.AddText(
            new Vector2(dotPos.X + 12f, centerY - statusSize.Y * 0.5f),
            ImGui.ColorConvertFloat4ToU32(ColText),
            statusText);

        // ── Plugin name (right side) ──────────────────────────
        var nameText = _loc.Get("Plugin.Name", "CleanWindow");
        var nameSize = ImGui.CalcTextSize(nameText);
        drawList.AddText(
            new Vector2(overlayMax.X - nameSize.X - 16f, centerY - nameSize.Y * 0.5f),
            ImGui.ColorConvertFloat4ToU32(ColTextDim),
            nameText);
    }
}
