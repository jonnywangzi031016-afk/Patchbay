using System.Text.Json;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>
/// Layer B5 cache. The admission file is an audit/cache record, not a trust root: every Plan/Apply
/// still requires a live framework and matching content digests.
/// </summary>
public static class AdmissionStore
{
    public static string AdmissionPath(string dataDirectory, string frameworkId, string targetPlatform, string moduleId) =>
        Path.Combine(Path.GetFullPath(dataDirectory), "admissions", frameworkId, targetPlatform, moduleId + ".json");

    public static ModuleAdmission? TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            FileSafety.RejectLinks(path);
            var admission = JsonSerializer.Deserialize<ModuleAdmission>(File.ReadAllBytes(path), PatchbayJson.Options);
            return admission;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(string path, ModuleAdmission admission)
    {
        FileSafety.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(admission, PatchbayJson.IndentedOptions));
    }

    /// <summary>Checks every field that ties a stamp to the exact framework version, module content and payload.</summary>
    public static IReadOnlyList<ValidationIssue> Check(
        ModuleAdmission? admission,
        FrameworkPackage framework,
        ModulePackage module,
        string payloadEntrySha256)
    {
        var issues = new List<ValidationIssue>();
        if (admission is null)
        {
            issues.Add(new("ADMISSION_MISSING", "error", "Framework did not return a module admission stamp."));
            return issues;
        }

        CheckField(issues, "frameworkId", admission.FrameworkId, framework.Manifest.Id);
        CheckField(issues, "frameworkVersion", admission.FrameworkVersion, framework.Manifest.Version);
        CheckField(issues, "frameworkApi", admission.FrameworkApi, HostApi.Version);
        CheckField(issues, "payloadSchema", admission.PayloadSchema, module.Manifest.Requires.PayloadSchema);
        CheckField(issues, "moduleContentSha256", admission.ModuleContentSha256, module.ContentSha256);
        CheckField(issues, "payloadEntrySha256", admission.PayloadEntrySha256, payloadEntrySha256);
        if (admission.ValidatedUtc == default)
        {
            issues.Add(new("ADMISSION_MISMATCH", "error", "admission.validatedUtc is missing."));
        }

        return issues;
    }

    private static void CheckField(List<ValidationIssue> issues, string field, string? actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new("ADMISSION_MISMATCH", "error", $"admission.{field} does not match the verified package ('{actual}' != '{expected}')."));
        }
    }
}
