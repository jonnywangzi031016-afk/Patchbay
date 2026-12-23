using System.Globalization;

namespace Patchbay.Localization;

/// <summary>UI languages supported by the Patchbay shell and command-line tools.</summary>
public enum UiLanguage
{
    English,
    ChineseSimplified,
}

/// <summary>
/// Patchbay defaults to English regardless of the operating-system UI language.
/// Chinese is selected only by an explicit --lang override, the PATCHBAY_LANG environment
/// variable, or the persisted language preference set from Manage... → Language.
/// </summary>
public static class Localizer
{
    private static UiLanguage current = UiLanguage.English;

    public static UiLanguage Current => current;

    public static bool IsChinese => current == UiLanguage.ChineseSimplified;

    /// <summary>Applies an explicit language code when supplied; otherwise uses PATCHBAY_LANG; otherwise English.</summary>
    public static void Configure(string? overrideCode = null)
    {
        current = DetectLanguage(overrideCode, Environment.GetEnvironmentVariable("PATCHBAY_LANG"));
    }

    public static UiLanguage DetectLanguage(string? explicitOverride, string? environmentOverride = null)
    {
        var code = FirstNonEmpty(explicitOverride, environmentOverride);
        return IsChineseCode(code) ? UiLanguage.ChineseSimplified : UiLanguage.English;
    }

    public static bool IsChineseCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) &&
        (code.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase) || code.Trim().Equals("chinese", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the Chinese text only when the active UI language is Chinese; otherwise English.</summary>
    public static string T(string english, string chinese) => IsChinese ? chinese : english;

    /// <summary>Formats the active language's composite format string.</summary>
    public static string F(string englishFormat, string chineseFormat, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, IsChinese ? chineseFormat : englishFormat, args);

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
