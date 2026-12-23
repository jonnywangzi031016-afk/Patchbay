using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>Result of parsing and semantically validating a package manifest.</summary>
public sealed record ManifestResult<T>(T? Value, IReadOnlyList<ValidationIssue> Issues)
    where T : class
{
    public bool IsValid => Value is not null && Issues.Count == 0;
}

/// <summary>
/// Strict manifest reader: UTF-8 without BOM, strict JSON, no comments or trailing commas,
/// camelCase property names, unknown members rejected. Shape is validated separately per envelope.
/// </summary>
public static class ManifestCodec
{
    public const int MaxManifestBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static ManifestResult<FrameworkManifest> ReadFramework(ReadOnlySpan<byte> utf8Json)
    {
        var parsed = Read<FrameworkManifest>(utf8Json, "framework.json");
        if (parsed.Value is null)
        {
            return parsed;
        }

        var issues = new List<ValidationIssue>(parsed.Issues);
        issues.AddRange(FrameworkManifestValidator.Validate(parsed.Value));
        return new(issues.Count == 0 ? parsed.Value : null, issues);
    }

    public static ManifestResult<ModuleManifest> ReadModule(ReadOnlySpan<byte> utf8Json)
    {
        var parsed = Read<ModuleManifest>(utf8Json, "module.json");
        if (parsed.Value is null)
        {
            return parsed;
        }

        var issues = new List<ValidationIssue>(parsed.Issues);
        issues.AddRange(ModuleManifestValidator.Validate(parsed.Value));
        return new(issues.Count == 0 ? parsed.Value : null, issues);
    }

    public static byte[] WriteToUtf8<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    private static ManifestResult<T> Read<T>(ReadOnlySpan<byte> utf8Json, string label)
        where T : class
    {
        var issues = new List<ValidationIssue>();
        if (utf8Json.Length == 0)
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": manifest is empty."));
            return new(null, issues);
        }

        if (utf8Json.Length > MaxManifestBytes)
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": manifest exceeds 1 MiB."));
            return new(null, issues);
        }

        if (utf8Json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": UTF-8 BOM is not allowed."));
            return new(null, issues);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(utf8Json);
            var value = JsonSerializer.Deserialize<T>(utf8Json, Options);
            if (value is null)
            {
                issues.Add(Error(ProblemCodes.InvalidManifest, label + ": manifest deserialized to null."));
            }

            return new(value, issues);
        }
        catch (JsonException exception)
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": " + exception.Message));
            return new(null, issues);
        }
        catch (DecoderFallbackException exception)
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": invalid UTF-8: " + exception.Message));
            return new(null, issues);
        }
        catch (NotSupportedException exception)
        {
            issues.Add(Error(ProblemCodes.InvalidManifest, label + ": " + exception.Message));
            return new(null, issues);
        }
    }

    private static ValidationIssue Error(string code, string message) => new(code, "error", message);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            NumberHandling = JsonNumberHandling.Strict,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }
}
