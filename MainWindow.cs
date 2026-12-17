using System;
using System.Numerics;
using CleanWindow;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace CleanWindow;

/// <summary>
/// A fully custom-drawn settings window with no native ImGui chrome.
/// Features a self-drawn title bar, pill-style tab navigation with active
/// indicators, and a modern card-based content layout.
/// </summary>
internal sealed class MainWindow : Window
{
    // ── Color Palette ─────────────────────────────────────────────
    private static readonly Vector4 ColBg = new(0.043f, 0.059f, 0.082f, 1.0f);
    private static readonly Vector4 ColSidebar = new(0.059f, 0.075f, 0.102f, 1.0f);
    private static readonly Vector4 ColCard = new(0.086f, 0.106f, 0.133f, 1.0f);
    private static readonly Vector4 ColCardHover = new(0.106f, 0.125f, 0.157f, 1.0f);
    private static readonly Vector4 ColAccent = new(0.345f, 0.651f, 1.0f, 1.0f);
    private static readonly Vector4 ColAccentDim = new(0.196f, 0.373f, 0.573f, 0.25f);
    private static readonly Vector4 ColAccentBg = new(0.196f, 0.373f, 0.573f, 0.35f);
    private static readonly Vector4 ColText = new(0.788f, 0.82f, 0.851f, 1.0f);
    private static readonly Vector4 ColTextDim = new(0.486f, 0.541f, 0.588f, 1.0f);
    private static readonly Vector4 ColTextBright = new(0.961f, 0.976f, 0.988f, 1.0f);
    private static readonly Vector4 ColSuccess = new(0.247f, 0.725f, 0.314f, 1.0f);
    private static readonly Vector4 ColWarning = new(0.824f, 0.6f, 0.133f, 1.0f);
    private static readonly Vector4 ColError = new(0.973f, 0.318f, 0.286f, 1.0f);
    private static readonly Vector4 ColToggleOff = new(0.25f, 0.27f, 0.31f, 1.0f);
    private static readonly Vector4 ColInputBg = new(0.10f, 0.118f, 0.149f, 1.0f);
    private static readonly Vector4 ColInputBorder = new(0.16f, 0.18f, 0.22f, 1.0f);

    // Toggle switch dimensions.
    private const float ToggleWidth = 38f;
    private const float ToggleHeight = 21f;
    private const float ToggleRounding = 10.5f;
    private const float ThumbRadius = 7.5f;
    private const float ThumbPadding = 3f;

    // Layout constants.
    private const float TitleBarHeight = 44f;
    private const float TabBarHeight = 40f;
    private const float SidebarWidth = 0f; // 0 = horizontal tabs, not sidebar
    private const float ContentPadding = 20f;

    // Tab definitions.
    private enum TabId { Capture, Window, Advanced, About }
    private TabId _activeTab = TabId.Capture;

    private readonly Configuration _config;
    private readonly CleanCapture _capture;
    private readonly LocalizationManager _loc;
    private readonly PreviewWindow _previewWindow;

    private string _windowTitleBuffer = string.Empty;
    private bool _titleBufferDirty = true;

    // Hover animation state for close button.
    private float _closeBtnHover = 0f;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    public MainWindow(Configuration config, CleanCapture capture, LocalizationManager loc, PreviewWindow previewWindow)
        : base("CleanWindow###CleanWindowMain",
               ImGuiWindowFlags.NoTitleBar
               | ImGuiWindowFlags.NoResize
               | ImGuiWindowFlags.NoCollapse
               | ImGuiWindowFlags.NoScrollbar
               | ImGuiWindowFlags.NoScrollWithMouse
               | ImGuiWindowFlags.NoBackground,
               false)
    {
        _config = config;
        _capture = capture;
        _loc = loc;
        _previewWindow = previewWindow;

        Size = new Vector2(720, 560);
        SizeCondition = ImGuiCond.Always;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
    }

    /// <summary>
    /// Updates the window title for the current language.
    /// </summary>
    public void RefreshLanguage()
    {
        WindowName = $"{_loc.Get("Plugin.Name", "CleanWindow")}###CleanWindowMain";
        _previewWindow.WindowName = $"{_loc.Get("Window.PreviewTitle", "Clean Preview")}###CleanWindowPreview";
        _titleBufferDirty = true;
    }

    /// <inheritdoc />
    public override void Draw()
    {
        if (_titleBufferDirty)
        {
            _windowTitleBuffer = _config.WindowTitle;
            _titleBufferDirty = false;
        }

        var drawList = ImGui.GetWindowDrawList();
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();

        // ── Draw window background ─────────────────────────────
        drawList.AddRectFilled(winPos, winPos + winSize, ImGui.ColorConvertFloat4ToU32(ColBg), 10f);

        // ── Draw subtle border ────────────────────────────────
        var borderCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.15f, 0.17f, 0.21f, 0.6f));
        drawList.AddRect(winPos, winPos + winSize, borderCol, 10f, ImDrawFlags.None, 1f);

        // ── Draw custom title bar ─────────────────────────────
        DrawTitleBar(drawList, winPos, winSize);

        // ── Draw custom tab bar ───────────────────────────────
        var tabY = winPos.Y + TitleBarHeight;
        DrawTabBar(drawList, winPos with { Y = tabY }, winSize.X);

        // ── Draw content area ─────────────────────────────────
        var contentPos = new Vector2(winPos.X, winPos.Y + TitleBarHeight + TabBarHeight);
        var contentSize = new Vector2(winSize.X, winSize.Y - TitleBarHeight - TabBarHeight);

        ImGui.SetCursorScreenPos(contentPos + new Vector2(ContentPadding, ContentPadding));
        var innerSize = new Vector2(contentSize.X - ContentPadding * 2, contentSize.Y - ContentPadding * 2);

        // Use a child window for scrollable content.
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, ColCard);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, ColAccent);

        // Apply common control styling.
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ColInputBg);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.Button, ColCard);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, ColAccent);
        ImGui.PushStyleColor(ImGuiCol.Header, ColAccentBg);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColAccentBg);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, ColAccentBg);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8));

        try
        {
            ImGui.BeginChild("###content_scroll", innerSize, false, ImGuiWindowFlags.NoBackground);
            DrawActiveTab();
            ImGui.EndChild();
        }
        finally
        {
            ImGui.PopStyleVar(4);
            ImGui.PopStyleColor(11);
        }

        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar();
    }

    // ── Custom Title Bar ──────────────────────────────────────────

    private void DrawTitleBar(ImDrawListPtr drawList, Vector2 winPos, Vector2 winSize)
    {
        // Gradient background.
        var barMin = winPos;
        var barMax = new Vector2(winPos.X + winSize.X, winPos.Y + TitleBarHeight);
        var c1 = ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.16f, 0.30f, 1.0f));
        var c2 = ImGui.ColorConvertFloat4ToU32(new Vector4(0.16f, 0.30f, 0.46f, 1.0f));

        // Rounded base rect (fills behind the gradient to preserve rounded top corners).
        drawList.AddRectFilled(barMin, barMax, c1, 10f, ImDrawFlags.RoundCornersTop);

        // Smooth horizontal gradient in a single draw call.
        // Inset by the corner radius so the gradient stays inside the rounded base.
        drawList.AddRectFilledMultiColor(
            new Vector2(barMin.X + 10f, barMin.Y),
            new Vector2(barMax.X - 10f, barMax.Y),
            c1, c2, c2, c1);

        // Title text.
        var titleText = _loc.Get("Plugin.Name", "CleanWindow");
        ImGui.SetCursorScreenPos(new Vector2(winPos.X + 18f, winPos.Y + 8f));
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextBright);
        ImGui.SetWindowFontScale(1.15f);
        ImGui.Text(titleText);
        ImGui.SetWindowFontScale(1.0f);
        ImGui.PopStyleColor();

        // Status indicator.
        var captureActive = _capture.CaptureRequested;
        var statusText = captureActive
            ? _loc.Get("Status.Active", "Active")
            : _loc.Get("Status.Inactive", "Inactive");
        var statusColor = captureActive ? ColSuccess : ColTextDim;

        // Measure title width to position status.
        var titleWidth = ImGui.CalcTextSize(titleText).X * 1.15f;
        var statusX = winPos.X + 18f + titleWidth + 16f;
        var statusY = winPos.Y + 14f;

        // Status dot.
        drawList.AddCircleFilled(new Vector2(statusX, statusY + 5f), 4f, ImGui.ColorConvertFloat4ToU32(statusColor));

        // Status text.
        ImGui.SetCursorScreenPos(new Vector2(statusX + 10f, statusY));
        ImGui.PushStyleColor(ImGuiCol.Text, statusColor);
        ImGui.Text(statusText);
        ImGui.PopStyleColor();

        // Close button (X) on the right.
        var closeBtnSize = 22f;
        var closeBtnX = winPos.X + winSize.X - closeBtnSize - 12f;
        var closeBtnY = winPos.Y + (TitleBarHeight - closeBtnSize) * 0.5f;
        var closeBtnPos = new Vector2(closeBtnX, closeBtnY);
        var closeBtnEnd = closeBtnPos + new Vector2(closeBtnSize, closeBtnSize);

        // Hover detection.
        var mousePos = ImGui.GetMousePos();
        var isHoveringClose = mousePos.X >= closeBtnPos.X && mousePos.X <= closeBtnEnd.X
                            && mousePos.Y >= closeBtnPos.Y && mousePos.Y <= closeBtnEnd.Y;

        // Smooth hover animation.
        var target = isHoveringClose ? 1f : 0f;
        _closeBtnHover += (target - _closeBtnHover) * 0.2f;

        // Draw close button background.
        var hoverBg = Vector4.Lerp(new Vector4(0, 0, 0, 0), ColError with { W = 0.3f }, _closeBtnHover);
        drawList.AddRectFilled(closeBtnPos, closeBtnEnd, ImGui.ColorConvertFloat4ToU32(hoverBg), 5f);

        // Draw X icon.
        var xColor = Vector4.Lerp(ColTextDim, ColTextBright, _closeBtnHover);
        var xColU32 = ImGui.ColorConvertFloat4ToU32(xColor);
        var pad = 6f;
        drawList.AddLine(
            closeBtnPos + new Vector2(pad, pad),
            closeBtnEnd - new Vector2(pad, pad),
            xColU32, 1.5f);
        drawList.AddLine(
            new Vector2(closeBtnEnd.X - pad, closeBtnPos.Y + pad),
            new Vector2(closeBtnPos.X + pad, closeBtnEnd.Y - pad),
            xColU32, 1.5f);

        // Click handling.
        if (isHoveringClose && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            IsOpen = false;
        }

        // Draggable title bar area (excluding close button).
        ImGui.SetCursorScreenPos(barMin);
        ImGui.InvisibleButton("###titlebar_drag", new Vector2(winSize.X - closeBtnSize - 24f, TitleBarHeight));
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            var delta = ImGui.GetIO().MouseDelta;
            var newPos = winPos + delta;
            ImGui.SetWindowPos(newPos);
        }
    }

    // ── Custom Tab Bar ────────────────────────────────────────────

    private void DrawTabBar(ImDrawListPtr drawList, Vector2 barPos, float barWidth)
    {
        // Subtle separator line under title bar.
        drawList.AddRectFilled(
            barPos,
            new Vector2(barPos.X + barWidth, barPos.Y + 1f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.15f, 0.17f, 0.21f, 0.5f)));

        var tabs = new (TabId id, string label)[]
        {
            (TabId.Capture, _loc.Get("Tab.Capture", "Capture")),
            (TabId.Window, _loc.Get("Tab.Window", "Preview Window")),
            (TabId.Advanced, _loc.Get("Tab.Advanced", "Advanced")),
            (TabId.About, _loc.Get("Tab.About", "About")),
        };

        // Calculate tab layout: evenly distributed.
        var tabWidth = barWidth / tabs.Length;
        var tabHeight = TabBarHeight - 4f;
        var tabY = barPos.Y + 2f;

        for (var i = 0; i < tabs.Length; i++)
        {
            var (id, label) = tabs[i];
            var tabX = barPos.X + i * tabWidth;
            var tabMin = new Vector2(tabX, tabY);
            var tabMax = new Vector2(tabX + tabWidth, tabY + tabHeight);
            var isActive = _activeTab == id;

            // Hover detection.
            var mousePos = ImGui.GetMousePos();
            var isHovering = mousePos.X >= tabMin.X && mousePos.X <= tabMax.X
                           && mousePos.Y >= tabMin.Y && mousePos.Y <= tabMax.Y;

            // Draw tab background.
            if (isActive)
            {
                // Active: accent-tinted background.
                drawList.AddRectFilled(tabMin + new Vector2(8, 0), tabMax - new Vector2(8, 0),
                    ImGui.ColorConvertFloat4ToU32(ColAccentBg), 6f);

                // Active indicator: accent bar at bottom.
                var indicatorY = tabMax.Y - 1f;
                drawList.AddRectFilled(
                    new Vector2(tabMin.X + tabWidth * 0.3f, indicatorY - 2f),
                    new Vector2(tabMax.X - tabWidth * 0.3f, indicatorY),
                    ImGui.ColorConvertFloat4ToU32(ColAccent), 2f);
            }
            else if (isHovering)
            {
                // Hover: subtle highlight.
                drawList.AddRectFilled(tabMin + new Vector2(8, 0), tabMax - new Vector2(8, 0),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(1, 1, 1, 0.04f)), 6f);
            }

            // Draw tab label.
            var labelText = label;
            var labelSize = ImGui.CalcTextSize(labelText);
            var labelPos = new Vector2(
                tabMin.X + (tabWidth - labelSize.X) * 0.5f,
                tabMin.Y + (tabHeight - labelSize.Y) * 0.5f);

            var textColor = isActive ? ColTextBright : (isHovering ? ColText : ColTextDim);
            drawList.AddText(labelPos, ImGui.ColorConvertFloat4ToU32(textColor), labelText);

            // Click handling.
            ImGui.SetCursorScreenPos(tabMin);
            ImGui.PushID($"tab_{i}");
            ImGui.InvisibleButton("tab", new Vector2(tabWidth, tabHeight));
            if (ImGui.IsItemClicked())
            {
                _activeTab = id;
            }
            ImGui.PopID();
        }

        // Bottom border for tab bar.
        drawList.AddRectFilled(
            new Vector2(barPos.X, barPos.Y + TabBarHeight - 1f),
            new Vector2(barPos.X + barWidth, barPos.Y + TabBarHeight),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.12f, 0.14f, 0.17f, 0.8f)));
    }

    // ── Tab Content Dispatch ──────────────────────────────────────

    private void DrawActiveTab()
    {
        switch (_activeTab)
        {
            case TabId.Capture:
                DrawCaptureTab();
                break;
            case TabId.Window:
                DrawWindowTab();
                break;
            case TabId.Advanced:
                DrawAdvancedTab();
                break;
            case TabId.About:
                DrawAboutTab();
                break;
        }
    }

    // ── Capture Tab ───────────────────────────────────────────────

    private void DrawCaptureTab()
    {
        DrawSectionHeader(_loc.Get("Section.Capture", "Capture Settings"));

        var captureEnabled = _config.CaptureEnabled;
        if (DrawToggleRow(_loc.Get("Toggle.EnableCapture", "Enable Frame Capture"),
                          _loc.Get("Toggle.EnableCapture.Desc", ""),
                          ref captureEnabled))
        {
            _config.CaptureEnabled = captureEnabled;
            ApplyCaptureChanges();
        }

        var includeUi = _config.CaptureIncludeGameUi;
        if (DrawToggleRow(_loc.Get("Toggle.IncludeGameUI", "Include Game UI"),
                          _loc.Get("Toggle.IncludeGameUI.Desc", ""),
                          ref includeUi))
        {
            _config.CaptureIncludeGameUi = includeUi;
            ApplyCaptureChanges();
        }

        ImGui.Spacing();
        DrawSectionHeader(_loc.Get("Section.Status", "Status"));

        DrawCard("status_card", () =>
        {
            var (w, h) = _capture.GetTextureSize();
            var hasTexture = _capture.GetTextureHandle() != IntPtr.Zero && w > 0 && h > 0;

            DrawStatusRow(_loc.Get("Status.CaptureState", "Capture State"),
                          _config.CaptureEnabled ? _loc.Get("Status.Active", "Active") : _loc.Get("Status.Inactive", "Inactive"),
                          _config.CaptureEnabled ? ColSuccess : ColTextDim);

            DrawStatusRow(_loc.Get("Status.CaptureResolution", "Capture Resolution"),
                          hasTexture ? $"{w} x {h}" : _loc.Get("Status.NoTexture", "No texture"),
                          hasTexture ? ColText : ColTextDim);

            var window = _capture.ExternalWindow;
            DrawStatusRow(_loc.Get("Status.WindowHandle", "Window Handle"),
                          window != null ? $"0x{window.WindowHandle.ToInt64():X}" : _loc.Get("Status.WindowNotCreated", "Not created"),
                          window != null ? ColSuccess : ColTextDim);
        });

        ImGui.Spacing();
        var inGamePreview = _config.InGamePreviewEnabled;
        if (DrawToggleRow(_loc.Get("Toggle.InGamePreview", "Show In-Game Preview"),
                          _loc.Get("Toggle.InGamePreview.Desc", ""),
                          ref inGamePreview))
        {
            _config.InGamePreviewEnabled = inGamePreview;
            _previewWindow.IsOpen = inGamePreview;
            _config.Save();
        }
    }

    // ── Preview Window Tab ────────────────────────────────────────

    private void DrawWindowTab()
    {
        DrawSectionHeader(_loc.Get("Section.Window", "Preview Window Settings"));

        var extEnabled = _config.ExternalPreviewEnabled;
        if (DrawToggleRow(_loc.Get("Toggle.ExternalWindow", "Create System Preview Window"),
                          _loc.Get("Toggle.ExternalWindow.Desc", ""),
                          ref extEnabled))
        {
            _config.ExternalPreviewEnabled = extEnabled;
            ApplyCaptureChanges();
        }

        ImGui.Spacing();

        // Window title input.
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.Text(_loc.Get("Label.WindowTitle", "Window Title"));
        ImGui.PopStyleColor();
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
        ImGui.Text(_loc.Get("Label.WindowTitle.Desc", ""));
        ImGui.PopStyleColor();
        ImGui.Spacing();

        ImGui.PushItemWidth(-1);
        if (ImGui.InputText("###window_title", ref _windowTitleBuffer, 128))
        {
            _config.WindowTitle = _windowTitleBuffer;
            _capture.ApplyWindowConfig(_config);
            _config.Save();
        }
        ImGui.PopItemWidth();

        ImGui.Spacing();
        DrawSectionHeader(_loc.Get("Section.Stealth", "Stealth Mode"));

        var stealth = _config.StealthMode;
        if (DrawToggleRow(_loc.Get("Toggle.StealthMode", "Stealth Mode"),
                          _loc.Get("Toggle.StealthMode.Desc", ""),
                          ref stealth))
        {
            _config.StealthMode = stealth;
            _capture.ApplyWindowConfig(_config);
            _config.Save();
        }

        var maximized = _config.Maximized;
        if (DrawToggleRow(_loc.Get("Toggle.Maximized", "Keep Maximized"),
                          _loc.Get("Toggle.Maximized.Desc", ""),
                          ref maximized))
        {
            _config.Maximized = maximized;
            _capture.ApplyWindowConfig(_config);
            _config.Save();
        }

        var clickThrough = _config.ClickThrough;
        if (DrawToggleRow(_loc.Get("Toggle.ClickThrough", "Click-Through"),
                          _loc.Get("Toggle.ClickThrough.Desc", ""),
                          ref clickThrough))
        {
            _config.ClickThrough = clickThrough;
            _capture.ApplyWindowConfig(_config);
            _config.Save();
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.Text(_loc.Get("Label.WindowOpacity", "Window Opacity"));
        ImGui.PopStyleColor();
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
        ImGui.Text(_loc.Get("Label.WindowOpacity.Desc", ""));
        ImGui.PopStyleColor();
        ImGui.Spacing();

        var opacity = (int)_config.WindowOpacity;
        ImGui.PushItemWidth(-1);
        if (ImGui.SliderInt("###opacity_slider", ref opacity, 1, 255, $"{opacity} / 255"))
        {
            _config.WindowOpacity = (byte)opacity;
            _capture.ApplyWindowConfig(_config);
            _config.Save();
        }
        ImGui.PopItemWidth();

        if (_config.StealthMode)
        {
            ImGui.Spacing();
            DrawInfoBanner(_loc.Get("Hint.StealthActive", "Stealth mode is active."), ColWarning);

            if (_config.WindowOpacity < 255)
            {
                ImGui.Spacing();
                DrawInfoBanner(_loc.Get("Hint.StealthOpacityWarning", "Opacity below 255 may break OBS capture."), ColError);
            }
        }

        ImGui.Spacing();
        DrawInfoBanner(_loc.Get("Hint.ObsCapture", "In OBS, add a Window Capture source and select the preview window by title."), ColAccent);
    }

    // ── Advanced Tab ──────────────────────────────────────────────

    private void DrawAdvancedTab()
    {
        DrawSectionHeader(_loc.Get("Section.Advanced", "Advanced Buffer Indices"));

        DrawInfoBanner(_loc.Get("Hint.BufferIndexWarning", "Incorrect buffer indices may result in blank or incorrect captures."), ColWarning);

        ImGui.Spacing();

        var withUi = _config.BufferIndexWithUi;
        ImGui.PushItemWidth(200);
        if (ImGui.InputInt(_loc.Get("Label.BufferIndexWithUI", "Buffer Index (With UI)"), ref withUi))
        {
            _config.BufferIndexWithUi = Math.Clamp(withUi, 0, 150);
            _capture.BufferIndexWithUi = _config.BufferIndexWithUi;
            _config.Save();
        }

        var withoutUi = _config.BufferIndexWithoutUi;
        if (ImGui.InputInt(_loc.Get("Label.BufferIndexWithoutUI", "Buffer Index (Without UI)"), ref withoutUi))
        {
            _config.BufferIndexWithoutUi = Math.Clamp(withoutUi, 0, 150);
            _capture.BufferIndexWithoutUi = _config.BufferIndexWithoutUi;
            _config.Save();
        }
        ImGui.PopItemWidth();

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
        ImGui.Text(_loc.Get("Label.BufferIndex.Hint", "Reference: With UI = 106, Without UI = 71"));
        ImGui.PopStyleColor();

        ImGui.Spacing();
        DrawSectionHeader(_loc.Get("Label.Language", "Language"));

        var langs = LocalizationManager.SupportedLanguages;
        var displayNames = new string[langs.Length];
        var currentIndex = 0;
        for (var i = 0; i < langs.Length; i++)
        {
            displayNames[i] = LocalizationManager.LanguageDisplayNames.TryGetValue(langs[i], out var name) ? name : langs[i];
            if (langs[i] == _config.Language)
                currentIndex = i;
        }

        ImGui.PushItemWidth(200);
        if (ImGui.Combo("###language_combo", ref currentIndex, displayNames, displayNames.Length))
        {
            _config.Language = langs[currentIndex];
            _loc.LoadLanguage(_config.Language);
            RefreshLanguage();
            _config.Save();
        }
        ImGui.PopItemWidth();
    }

    // ── About Tab ────────────────────────────────────────────────

    private void DrawAboutTab()
    {
        DrawSectionHeader(_loc.Get("Section.About", "About CleanWindow"));

        DrawCard("about_card", () =>
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ColTextBright);
            ImGui.SetWindowFontScale(1.1f);
            ImGui.Text(_loc.Get("Plugin.Name", "CleanWindow"));
            ImGui.SetWindowFontScale(1.0f);
            ImGui.PopStyleColor();

            ImGui.Spacing();

            ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
            ImGui.Text($"{_loc.Get("About.Version", "Version")}: 1.0.0.0");
            ImGui.Text($"{_loc.Get("About.Author", "Author")}: Siren");
            ImGui.PopStyleColor();

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, ColText);
            ImGui.Text(_loc.Get("About.Description", ""));
            ImGui.PopStyleColor();

            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
            ImGui.Text(_loc.Get("About.License", ""));
            ImGui.PopStyleColor();
        });
    }

    // ── Custom UI Widgets ─────────────────────────────────────────

    /// <summary>
    /// Draws a section header with an accent underline.
    /// </summary>
    private void DrawSectionHeader(string title)
    {
        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextBright);
        ImGui.Text(title);
        ImGui.PopStyleColor();

        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, new Vector2(pos.X + width, pos.Y + 1.5f),
            ImGui.ColorConvertFloat4ToU32(ColAccentDim));
        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + 6f));
        ImGui.Spacing();
    }

    /// <summary>
    /// Draws a card container with rounded corners and custom background.
    /// Uses draw-list channel splitting to render the background behind content.
    /// </summary>
    private void DrawCard(string id, System.Action content)
    {
        var drawList = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var availX = ImGui.GetContentRegionAvail().X;

        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 12));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
        ImGui.SetCursorScreenPos(min + new Vector2(16, 12));

        ImGui.BeginGroup();
        content();
        ImGui.EndGroup();

        var contentMax = ImGui.GetCursorScreenPos();
        ImGui.PopStyleVar(2);

        drawList.ChannelsSetCurrent(0);
        var bgMax = new Vector2(min.X + availX, contentMax.Y + 12);
        drawList.AddRectFilled(min, bgMax, ImGui.ColorConvertFloat4ToU32(ColCard), 8f);

        // Subtle top highlight.
        drawList.AddRectFilled(min, new Vector2(min.X + availX, min.Y + 1f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(1, 1, 1, 0.03f)), 8f, ImDrawFlags.RoundCornersTop);

        drawList.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(min.X, bgMax.Y + 8));
    }

    /// <summary>
    /// Draws an info banner with a colored left border and tinted background.
    /// Uses default text wrapping (wraps at content region width).
    /// </summary>
    private void DrawInfoBanner(string text, Vector4 accentColor)
    {
        var drawList = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var availX = ImGui.GetContentRegionAvail().X;
        var textStart = min + new Vector2(16, 10);

        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.SetCursorScreenPos(textStart);
        ImGui.PushTextWrapPos(textStart.X + availX - 32f);
        ImGui.TextWrapped(text);
        ImGui.PopTextWrapPos();

        var textSize = ImGui.GetItemRectSize();
        var bgMax = new Vector2(min.X + availX, textStart.Y + textSize.Y + 10);

        // Tinted background.
        var bgColor = new Vector4(accentColor.X, accentColor.Y, accentColor.Z, 0.08f);
        drawList.AddRectFilled(min, bgMax, ImGui.ColorConvertFloat4ToU32(bgColor), 6f);

        // Left accent bar.
        drawList.AddRectFilled(min, new Vector2(min.X + 3f, bgMax.Y),
            ImGui.ColorConvertFloat4ToU32(accentColor), 2f);

        ImGui.PopStyleColor();
        ImGui.SetCursorScreenPos(new Vector2(min.X, bgMax.Y + 8));
    }

    /// <summary>
    /// Draws a toggle switch row with label and description.
    /// Description is shown on a separate line below the label (no auto-wrapping).
    /// </summary>
    private bool DrawToggleRow(string label, string description, ref bool value)
    {
        var changed = false;
        var drawList = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var availX = ImGui.GetContentRegionAvail().X;

        var hasDesc = !string.IsNullOrEmpty(description);
        var rowHeight = hasDesc ? 48f : 28f;

        ImGui.PushID(label);
        ImGui.InvisibleButton("row", new Vector2(-1, rowHeight));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();

        // Row hover background.
        if (hovered)
        {
            drawList.AddRectFilled(pos, new Vector2(pos.X + availX, pos.Y + rowHeight),
                ImGui.ColorConvertFloat4ToU32(new Vector4(1, 1, 1, 0.02f)), 4f);
        }

        // Label (top line).
        ImGui.SetCursorScreenPos(new Vector2(pos.X + 4f, pos.Y + 4f));
        ImGui.PushStyleColor(ImGuiCol.Text, hovered ? ColTextBright : ColText);
        ImGui.Text(label);
        ImGui.PopStyleColor();

        // Description (bottom line, no wrapping).
        if (hasDesc)
        {
            ImGui.SetCursorScreenPos(new Vector2(pos.X + 4f, pos.Y + 25f));
            ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
            ImGui.Text(description);
            ImGui.PopStyleColor();
        }

        // Toggle switch (right-aligned, vertically centered).
        var toggleX = pos.X + availX - ToggleWidth;
        var toggleY = pos.Y + (rowHeight - ToggleHeight) * 0.5f;

        var trackColor = value
            ? ImGui.ColorConvertFloat4ToU32(hovered ? new Vector4(0.4f, 0.7f, 1.0f, 1.0f) : ColAccent)
            : ImGui.ColorConvertFloat4ToU32(hovered ? new Vector4(0.3f, 0.32f, 0.36f, 1.0f) : ColToggleOff);

        drawList.AddRectFilled(
            new Vector2(toggleX, toggleY),
            new Vector2(toggleX + ToggleWidth, toggleY + ToggleHeight),
            trackColor, ToggleRounding);

        var thumbX = value
            ? toggleX + ToggleWidth - ThumbRadius * 2 - ThumbPadding
            : toggleX + ThumbPadding;
        var thumbY = toggleY + (ToggleHeight - ThumbRadius * 2) * 0.5f;
        drawList.AddCircleFilled(
            new Vector2(thumbX + ThumbRadius, thumbY + ThumbRadius),
            ThumbRadius, ImGui.ColorConvertFloat4ToU32(ColTextBright));

        if (clicked)
        {
            value = !value;
            changed = true;
        }

        ImGui.PopID();
        return changed;
    }

    /// <summary>
    /// Draws a status row with label, value, and colored value text.
    /// </summary>
    private void DrawStatusRow(string label, string value, Vector4 valueColor)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ColTextDim);
        ImGui.Text(label);
        ImGui.PopStyleColor();

        ImGui.SameLine();
        var availWidth = ImGui.GetContentRegionAvail().X;
        var valueWidth = ImGui.CalcTextSize(value).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + availWidth - valueWidth);

        ImGui.PushStyleColor(ImGuiCol.Text, valueColor);
        ImGui.Text(value);
        ImGui.PopStyleColor();
    }

    // ── Config Sync ───────────────────────────────────────────────

    private void ApplyCaptureChanges()
    {
        _capture.CaptureRequested = _config.CaptureEnabled;
        _capture.CaptureIncludeGameUi = _config.CaptureIncludeGameUi;
        _capture.BufferIndexWithUi = _config.BufferIndexWithUi;
        _capture.BufferIndexWithoutUi = _config.BufferIndexWithoutUi;
        _capture.SetExternalPreviewEnabled(_config.ExternalPreviewEnabled);
        _capture.ApplyWindowConfig(_config);
        _config.Save();
    }
}
