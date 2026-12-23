using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

// Newline-delimited JSON-RPC-style messages used between the host and a framework worker process.

public sealed record RpcRequest(long Id, string Method, System.Text.Json.JsonElement? Params);

public sealed record RpcResponse(long Id, System.Text.Json.JsonElement? Result, RpcError? Error);

public sealed record RpcError(int Code, string Message, string? Data = null);

public sealed record RpcNotification(string Method, System.Text.Json.JsonElement Params);

public sealed record ValidateRequest(ModulePackage Module);

public sealed record DiscoverRequest(DiscoveryRequest Request);

public sealed record PlanRequest(ExecutionRequest Request);

public sealed record ApplyContext(
    string RunId,
    string StateDirectory,
    bool IsElevated,
    IReadOnlyList<string> GrantedPermissions,
    string TargetPlatform);

public sealed record ApplyRequest(ExecutionPlan Plan, ApplyContext Context);

public static class WorkerProtocol
{
    public const string ProgressMethod = "progress";
    public const string ValidateMethod = "validate";
    public const string DiscoverMethod = "discover";
    public const string PlanMethod = "plan";
    public const string ApplyMethod = "apply";
    public const string RollbackMethod = "rollback";

    public const int MethodNotFound = -32601;
    public const int InvalidRequest = -32600;
    public const int FrameworkRejected = -32010;
    public const int FrameworkError = -32000;
}
