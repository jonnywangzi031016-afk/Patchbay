namespace Patchbay.Host.Abstractions;

/// <summary>Thrown when a framework requests a host service it did not declare or was not granted.</summary>
public sealed class HostCapabilityDeniedException(string message) : UnauthorizedAccessException(message);

/// <summary>Expected, non-crash rejection reported by a framework Validate or Plan implementation.</summary>
public sealed class FrameworkRejectedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Thrown when a target changed between Plan and Apply.</summary>
public sealed class TargetChangedException(string message) : IOException(message);
