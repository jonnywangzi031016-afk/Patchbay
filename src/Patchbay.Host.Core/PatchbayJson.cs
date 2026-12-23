using System.Text.Json;
using System.Text.Json.Serialization;

namespace Patchbay.Host.Core;

/// <summary>Shared serializer settings for host records, worker messages, receipts and trust data.</summary>
public static class PatchbayJson
{
    public static readonly JsonSerializerOptions Options = Create(indented: false, enumAsString: true);

    public static readonly JsonSerializerOptions IndentedOptions = Create(indented: true, enumAsString: true);

    /// <summary>Wire options keep enums as strings too; the worker uses the same settings.</summary>
    public static JsonSerializerOptions WireOptions => Options;

    private static JsonSerializerOptions Create(bool indented, bool enumAsString)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        if (enumAsString)
        {
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        }

        return options;
    }
}
