using System.Text.Json;

namespace Patchbay.Host.Core;

/// <summary>
/// Per-module application allowlist stored in the host data directory. A missing entry means every
/// supported application is enabled; an explicit empty list means none are enabled.
/// </summary>
public sealed class ModuleAppPreferences
{
    private readonly string path;
    private readonly Dictionary<string, List<string>> entries = new(StringComparer.OrdinalIgnoreCase);

    public ModuleAppPreferences(string dataDirectory)
    {
        path = Path.Combine(Path.GetFullPath(dataDirectory), "preferences", "module-apps.json");
        Load();
    }

    public string FilePath => path;

    public IReadOnlySet<string>? GetEnabledApps(string frameworkId, string targetPlatform, string moduleId)
    {
        var key = Key(frameworkId, targetPlatform, moduleId);
        return entries.TryGetValue(key, out var apps) ? new HashSet<string>(apps, StringComparer.OrdinalIgnoreCase) : null;
    }

    public void SetEnabledApps(string frameworkId, string targetPlatform, string moduleId, IEnumerable<string> appIds)
    {
        var key = Key(frameworkId, targetPlatform, moduleId);
        entries[key] = appIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        Save();
    }

    public void Clear(string frameworkId, string targetPlatform, string moduleId)
    {
        if (entries.Remove(Key(frameworkId, targetPlatform, moduleId)))
        {
            Save();
        }
    }

    public void ClearFramework(string frameworkId)
    {
        var prefix = frameworkId + "/";
        var keys = entries.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (keys.Count == 0)
        {
            return;
        }

        foreach (var key in keys)
        {
            entries.Remove(key);
        }

        Save();
    }

    public void ClearModule(string moduleId, string? frameworkId = null, string? targetPlatform = null)
    {
        var keys = entries.Keys.Where(key =>
        {
            var parts = key.Split('/');
            return parts.Length == 3
                && string.Equals(parts[2], moduleId, StringComparison.OrdinalIgnoreCase)
                && (frameworkId is null || string.Equals(parts[0], frameworkId, StringComparison.OrdinalIgnoreCase))
                && (targetPlatform is null || string.Equals(parts[1], targetPlatform, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        if (keys.Count == 0)
        {
            return;
        }

        foreach (var key in keys)
        {
            entries.Remove(key);
        }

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
            var loaded = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(bytes.AsSpan(offset), PatchbayJson.Options);
            if (loaded is null)
            {
                return;
            }

            foreach (var pair in loaded)
            {
                entries[pair.Key] = pair.Value?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            entries.Clear();
        }
    }

    private void Save()
    {
        var ordered = entries.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        FileSafety.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(ordered, PatchbayJson.IndentedOptions));
    }

    private static string Key(string frameworkId, string targetPlatform, string moduleId) => frameworkId + "/" + targetPlatform + "/" + moduleId;
}
