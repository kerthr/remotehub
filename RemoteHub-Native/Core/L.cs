using System.Globalization;
using System.Text.Json;

namespace RemoteHub;

/// <summary>
/// Interface language. The texts in the code are Russian; for English they are looked up in the embedded
/// Core/Lang/en.json (Russian text → English). A text with no translation is shown in Russian.
/// </summary>
public static class L
{
    static Dictionary<string, string> _map;

    /// <summary>"ru" or "en"; set once at startup (a change applies after a restart).</summary>
    public static string Lang { get; private set; } = "ru";
    public static bool En => Lang == "en";

    /// <summary>Language from the settings; empty = from Windows (Russian for ru/uk/be/kk, English otherwise).</summary>
    public static void Init(string setting)
    {
        var lang = setting;
        if (string.IsNullOrWhiteSpace(lang))
            lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "ru" or "uk" or "be" or "kk" ? "ru" : "en";
        lang = Environment.GetEnvironmentVariable("RH_LANG") is { Length: > 0 } forced ? forced : lang;   // test hook
        Lang = lang == "en" ? "en" : "ru";
        _map = null;
        if (!En) return;
        try
        {
            using var s = typeof(L).Assembly.GetManifestResourceStream("RemoteHub.Lang.en.json");
            if (s != null) _map = JsonSerializer.Deserialize<Dictionary<string, string>>(s);
        }
        catch { _map = null; }
    }

    /// <summary>Translates a text.</summary>
    public static string T(string ru)
    {
        if (_map == null || ru == null) return ru;
        if (_map.TryGetValue(ru, out var en) && !string.IsNullOrEmpty(en)) return en;
        Missing(ru);
        return ru;
    }

    /// <summary>Translates a format string ("{0}" placeholders) and fills it in.</summary>
    public static string F(string ru, params object[] args)
    {
        var fmt = T(ru);
        try { return string.Format(CultureInfo.CurrentCulture, fmt, args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, ru, args); }
    }

    static void Missing(string ru)
    {
        if (Environment.GetEnvironmentVariable("RH_LANG_MISSING") is not { Length: > 0 } file) return;   // test hook: collect untranslated texts
        try { File.AppendAllText(file, ru.Replace("\r", "\\r").Replace("\n", "\\n") + Environment.NewLine); } catch { }
    }
}
