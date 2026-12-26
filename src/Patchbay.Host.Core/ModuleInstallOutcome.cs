using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>Result of installing one selected module package as part of a batch.</summary>
public sealed record ModuleInstallOutcome(string Source, ModulePackage? Package, string? Error)
{
    public bool Succeeded => Package is not null;
}
