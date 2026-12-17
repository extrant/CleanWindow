using System;
using CleanWindow;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CleanWindow;

/// <summary>
/// Main plugin entry point. Orchestrates capture, UI, configuration, and localization.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    /// <inheritdoc />
    public string Name => "CleanWindow";

    private const string CommandName = "/cleanwindow";
    private const string CommandAlias = "/cw";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IPluginLog _log;

    private readonly Configuration _config;
    private readonly LocalizationManager _loc;
    private readonly CleanCapture _capture;
    private readonly WindowSystem _windowSystem;
    private readonly MainWindow _mainWindow;
    private readonly PreviewWindow _previewWindow;

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// Services are injected by Dalamud's DI container.
    /// </summary>
    /// <param name="pluginInterface">The Dalamud plugin interface.</param>
    /// <param name="commandManager">The command manager for registering slash commands.</param>
    /// <param name="gameInteropProvider">The interop provider for native hooking.</param>
    /// <param name="framework">The framework service.</param>
    /// <param name="pluginLog">The plugin logger.</param>
    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IGameInteropProvider gameInteropProvider,
        IFramework framework,
        IPluginLog pluginLog)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _log = pluginLog;

        // 1. Load configuration.
        _config = (Configuration?)_pluginInterface.GetPluginConfig() ?? new Configuration();
        _config.Initialize(_pluginInterface);

        // Force-disable the external preview window on every plugin load.
        // The user must explicitly enable it via settings or command.
        _config.ExternalPreviewEnabled = false;

        // Never auto-open the main settings window on plugin load.
        _config.MainWindowVisible = false;

        // 2. Initialize localization.
        _loc = new LocalizationManager(_config.Language, _log);

        // 3. Initialize capture module.
        _capture = new CleanCapture(_pluginInterface, gameInteropProvider, framework, _log);
        SyncCaptureFromConfig();

        // 4. Initialize UI.
        _windowSystem = new WindowSystem("CleanWindow");
        _previewWindow = new PreviewWindow(_capture, _loc);
        _mainWindow = new MainWindow(_config, _capture, _loc, _previewWindow);
        _mainWindow.RefreshLanguage();
        _windowSystem.AddWindow(_mainWindow);
        _windowSystem.AddWindow(_previewWindow);

        // Main window is never auto-opened.
        _mainWindow.IsOpen = false;
        _previewWindow.IsOpen = _config.InGamePreviewEnabled;

        // 5. Register commands.
        var helpMsg = _loc.Get("Command.Help", "Toggle the CleanWindow settings panel. Subcommands: capture, ui, window, stealth");
        _commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = helpMsg,
        });
        _commandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand)
        {
            HelpMessage = helpMsg,
        });

        // 6. Hook UI events.
        _pluginInterface.UiBuilder.Draw += DrawUI;
        _pluginInterface.UiBuilder.OpenConfigUi += OnOpenConfigUi;

        _log.Information("[CleanWindow] Plugin initialized successfully.");
    }

    // ── Command Handler ───────────────────────────────────────────

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim().ToLowerInvariant();
        switch (trimmed)
        {
            case "stealth":
                _config.StealthMode = !_config.StealthMode;
                _capture.ApplyWindowConfig(_config);
                _config.Save();
                _log.Information($"[CleanWindow] Stealth mode toggled: {_config.StealthMode}");
                break;

            case "capture":
                _config.CaptureEnabled = !_config.CaptureEnabled;
                SyncCaptureFromConfig();
                _config.Save();
                _log.Information($"[CleanWindow] Capture toggled: {_config.CaptureEnabled}");
                break;

            case "ui":
                _config.CaptureIncludeGameUi = !_config.CaptureIncludeGameUi;
                SyncCaptureFromConfig();
                _config.Save();
                _log.Information($"[CleanWindow] Include game UI toggled: {_config.CaptureIncludeGameUi}");
                break;

            case "window":
                _config.ExternalPreviewEnabled = !_config.ExternalPreviewEnabled;
                SyncCaptureFromConfig();
                _config.Save();
                _log.Information($"[CleanWindow] External preview window toggled: {_config.ExternalPreviewEnabled}");
                break;

            default:
                _mainWindow.IsOpen = !_mainWindow.IsOpen;
                break;
        }
    }

    // ── UI Events ─────────────────────────────────────────────────

    private void DrawUI()
    {
        _windowSystem.Draw();
    }

    private void OnOpenConfigUi()
    {
        _mainWindow.IsOpen = true;
    }

    // ── Config Sync ───────────────────────────────────────────────

    /// <summary>
    /// Applies all configuration settings to the capture module.
    /// Called on plugin load and when settings change.
    /// </summary>
    private void SyncCaptureFromConfig()
    {
        _capture.CaptureRequested = _config.CaptureEnabled;
        _capture.CaptureIncludeGameUi = _config.CaptureIncludeGameUi;
        _capture.BufferIndexWithUi = _config.BufferIndexWithUi;
        _capture.BufferIndexWithoutUi = _config.BufferIndexWithoutUi;
        _capture.SetExternalPreviewEnabled(_config.ExternalPreviewEnabled);
        _capture.ApplyWindowConfig(_config);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Save current in-game preview visibility (but NOT main window state —
        // the main window should never auto-open on plugin load).
        _config.InGamePreviewEnabled = _previewWindow.IsOpen;
        _config.MainWindowVisible = false;
        _config.Save();

        // Unhook UI events.
        _pluginInterface.UiBuilder.Draw -= DrawUI;
        _pluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfigUi;

        // Remove commands.
        _commandManager.RemoveHandler(CommandName);
        _commandManager.RemoveHandler(CommandAlias);

        // Dispose components in reverse order.
        _windowSystem.RemoveWindow(_mainWindow);
        _windowSystem.RemoveWindow(_previewWindow);
        _capture.Dispose();

        _log.Information("[CleanWindow] Plugin disposed.");
    }
}
