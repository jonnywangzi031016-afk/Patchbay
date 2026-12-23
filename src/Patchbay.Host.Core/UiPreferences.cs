using System.Text.Json;

namespace Patchbay.Host.Core;

/// <summary>Persisted user-interface preferences. Language defaults to English and never follows the OS culture.</summary>
public sealed class UiPreferences
{
    private readonly string path;

    public UiPreferences(string dataDirectory)
    {
        path = Path.Combine(Path.GetFullPath(dataDirectory), "preferences", "ui.json");
        Load();
    }

    public string FilePath => path;

    /// <summary>Canonical UI language code: "en" or "zh-CN".</summary>
    public string Language { get; private set; } = "en";

    public static string NormalizeLanguage(string? code) =>
        !string.IsNullOrWhiteSpace(code) && (code.Trim().StartsWith("zh", StringComparison.OrdinalIgnoreCase) || code.Trim().Equals("chinese", StringComparison.OrdinalIgnoreCase))
            ? "zh-CN"
            : "en";

    public void SetLanguage(string? code)
    {
        var normalized = NormalizeLanguage(code);
        if (string.Equals(Language, normalized, StringComparison.Ordinal))
        {
            return;
        }

        Language = normalized;
        Save();
    }

    private void Load()
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var document = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes.AsSpan(offset), PatchbayJson.Options);
            if (document is not null && document.TryGetValue("language", out var code))
            {
                Language = NormalizeLanguage(code);
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            Language = "en";
        }
    }

    private void Save()
    {
        var document = new Dictionary<string, string> { ["language"] = Language };
        FileSafety.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(document, PatchbayJson.IndentedOptions));
    }
}
