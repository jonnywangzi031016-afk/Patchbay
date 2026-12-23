namespace Patchbay.Host.Abstractions;

/// <summary>Version and envelope identifiers shared by the host and every framework.</summary>
public static class HostApi
{
    /// <summary>Semantic version of the host SPI implemented by this assembly.</summary>
    public const string Version = "1.0.0";

    public const string FrameworkEnvelopeV1 = "patchbay.framework/1";
    public const string ModuleEnvelopeV1 = "patchbay.module/1";

    public const string DotNetRuntimeKind = "dotnet";
    public const string ProcessRuntimeKind = "process";

    /// <summary>Runtime platform of a framework worker. These tokens are also directory names.</summary>
    public static readonly IReadOnlyList<string> FrameworkPlatforms = ["win-x64", "win-x86", "win-arm64"];

    /// <summary>Target platform of a module. "any" is reserved for architecture-neutral techniques.</summary>
    public static readonly IReadOnlyList<string> TargetPlatforms = ["win-x64", "win-x86", "win-arm64", "any"];
}
