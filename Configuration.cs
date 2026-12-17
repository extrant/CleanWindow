using System;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace CleanWindow;

/// <summary>
/// Plugin configuration persisted to disk via <see cref="IDalamudPluginInterface"/>.
/// </summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    /// <summary>
    /// Gets or sets the configuration schema version for migration purposes.
    /// </summary>
    public int Version { get; set; } = 1;

    // ── Capture Settings ──────────────────────────────────────────

    /// <summary>
    /// Gets or sets a value indicating whether frame capture is active.
    /// </summary>
    public bool CaptureEnabled { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether the captured frame includes game UI elements.
    /// </summary>
    public bool CaptureIncludeGameUi { get; set; } = false;

    /// <summary>
    /// Gets or sets the RenderTargetManager buffer index used when capturing WITH game UI.
    /// </summary>
    public int BufferIndexWithUi { get; set; } = 11;

    /// <summary>
    /// Gets or sets the RenderTargetManager buffer index used when capturing WITHOUT game UI.
    /// </summary>
    public int BufferIndexWithoutUi { get; set; } = 9;

    // ── External Preview Window Settings ──────────────────────────

    /// <summary>
    /// Gets or sets a value indicating whether the external system-level preview window is active.
    /// </summary>
    public bool ExternalPreviewEnabled { get; set; } = false;

    /// <summary>
    /// Gets or sets the title displayed on the external preview window.
    /// </summary>
    public string WindowTitle { get; set; } = "FFXIV Clean Capture";

    /// <summary>
    /// Gets or sets a value indicating whether stealth mode is enabled.
    /// When enabled, the window is hidden from the taskbar and Alt+Tab.
    /// </summary>
    public bool StealthMode { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the preview window is kept maximized.
    /// </summary>
    public bool Maximized { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether mouse clicks pass through the preview window.
    /// </summary>
    public bool ClickThrough { get; set; } = true;

    /// <summary>
    /// Gets or sets the window opacity (0–255). Lower values make the window less visible on screen.
    /// OBS should still capture full content at most opacity levels.
    /// </summary>
    public byte WindowOpacity { get; set; } = 255;

    // ── In-Game Preview Settings ──────────────────────────────────

    /// <summary>
    /// Gets or sets a value indicating whether the in-game ImGui preview window is visible.
    /// </summary>
    public bool InGamePreviewEnabled { get; set; } = false;

    // ── General Settings ──────────────────────────────────────────

    /// <summary>
    /// Gets or sets the active language code (e.g. "en", "zh").
    /// </summary>
    public string Language { get; set; } = "zh";

    /// <summary>
    /// Gets or sets a value indicating whether the main settings window is visible on plugin load.
    /// Always false — the main window is never auto-opened.
    /// </summary>
    public bool MainWindowVisible { get; set; } = false;

    // ── Persistence ───────────────────────────────────────────────

    private IDalamudPluginInterface? _pluginInterface;

    /// <summary>
    /// Initializes the configuration with the plugin interface for saving.
    /// </summary>
    /// <param name="pluginInterface">The Dalamud plugin interface.</param>
    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        _pluginInterface = pluginInterface;
    }

    /// <summary>
    /// Saves the configuration to disk.
    /// </summary>
    public void Save()
    {
        _pluginInterface?.SavePluginConfig(this);
    }
}
