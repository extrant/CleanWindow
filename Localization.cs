using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace CleanWindow;

/// <summary>
/// Manages plugin localization with embedded JSON language files.
/// Supports loading built-in languages (en, zh) and custom external files.
/// </summary>
public sealed class LocalizationManager
{
    private const string ResourcePrefix = "CleanWindow.loc.";
    private const string FallbackLanguage = "en";

    private readonly Dictionary<string, string> _fallbackStrings = new();
    private Dictionary<string, string> _activeStrings = new();
    private readonly IPluginLog? _log;

    /// <summary>
    /// Gets the currently active language code (e.g. "en", "zh").
    /// </summary>
    public string CurrentLanguage { get; private set; } = FallbackLanguage;

    /// <summary>
    /// Gets the list of supported built-in language codes.
    /// </summary>
    public static string[] SupportedLanguages => new[] { "en", "zh" };

    /// <summary>
    /// Gets the display names for supported languages.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LanguageDisplayNames => new Dictionary<string, string>
    {
        { "en", "English" },
        { "zh", "中文" },
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalizationManager"/> class.
    /// </summary>
    /// <param name="language">The initial language code.</param>
    /// <param name="log">Optional plugin logger for diagnostics.</param>
    public LocalizationManager(string language = FallbackLanguage, IPluginLog? log = null)
    {
        _log = log;
        // Always load the fallback first so missing keys fall back to English.
        _fallbackStrings = LoadLanguageData(FallbackLanguage);
        LoadLanguageInternal(language);
    }

    /// <summary>
    /// Loads the specified language and switches the active culture.
    /// </summary>
    /// <param name="language">The language code to load (e.g. "en", "zh").</param>
    public void LoadLanguage(string language)
    {
        LoadLanguageInternal(language);
    }

    private void LoadLanguageInternal(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            language = FallbackLanguage;
        }

        CurrentLanguage = language;

        if (language == FallbackLanguage)
        {
            _activeStrings = new Dictionary<string, string>(_fallbackStrings);
            return;
        }

        var loaded = LoadLanguageData(language);
        // Merge: use loaded strings, but fall back to English for missing keys.
        var merged = new Dictionary<string, string>(_fallbackStrings);
        foreach (var (key, value) in loaded)
        {
            merged[key] = value;
        }

        _activeStrings = merged;
    }

    private Dictionary<string, string> LoadLanguageData(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = $"{ResourcePrefix}{language}.json";

        try
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                _log?.Warning($"[Localization] Embedded resource not found: {resourceName}. Available: {string.Join(", ", assembly.GetManifestResourceNames())}");
                return new Dictionary<string, string>();
            }

            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            var result = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (result == null || result.Count == 0)
            {
                _log?.Warning($"[Localization] Language file '{language}' loaded but contained no strings.");
            }
            return result ?? new Dictionary<string, string>();
        }
        catch (Exception ex)
        {
            _log?.Error($"[Localization] Failed to load language '{language}' from resource '{resourceName}': {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    /// <summary>
    /// Retrieves a localized string by key.
    /// </summary>
    /// <param name="key">The localization key.</param>
    /// <param name="fallback">The fallback string if the key is not found.</param>
    /// <returns>The localized or fallback string.</returns>
    public string Get(string key, string? fallback = null)
    {
        if (_activeStrings.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (_fallbackStrings.TryGetValue(key, out var fallbackValue) && !string.IsNullOrEmpty(fallbackValue))
        {
            return fallbackValue;
        }

        return fallback ?? key;
    }
}
