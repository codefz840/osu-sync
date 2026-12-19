using System.Globalization;

namespace OsuSync.Core;

/// <summary>User-visible text in Traditional Chinese, Simplified Chinese or English: the language chosen in Settings, else the system's (LANG on Linux, display language on Windows).</summary>
// shortcut: all languages sit inline at each call site, move them to .resx when a fourth language is added.
public static class L
{
    /// <summary>The codes <see cref="AppConfig.Language"/> can hold; "" follows the system.</summary>
    public static readonly string[] Codes = ["", "zh-Hant", "zh-Hans", "en"];

    public static string Lang = system();

    public static void Set(string configured) => Lang = configured != "" && Codes.Contains(configured) ? configured : system();

    public static string T(string hant, string hans, string en) => Lang switch { "zh-Hant" => hant, "zh-Hans" => hans, _ => en };

    static string system()
    {
        string n = CultureInfo.CurrentUICulture.Name;
        if (!n.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "en";
        return n.Contains("Hant") || n.EndsWith("TW") || n.EndsWith("HK") || n.EndsWith("MO") ? "zh-Hant" : "zh-Hans";
    }
}
