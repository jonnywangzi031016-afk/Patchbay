using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;

namespace Patchbay.Host.Worker;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string? frameworkDirectory = null;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == "--framework-dir" && i + 1 < args.Length)
                {
                    frameworkDirectory = args[++i];
                }
            }

            if (string.IsNullOrWhiteSpace(frameworkDirectory))
            {
                Console.Error.WriteLine("Usage: Patchbay.Host.Worker --framework-dir <package-directory>");
                return 2;
            }

            var fullDirectory = Path.GetFullPath(frameworkDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var manifestPath = Path.Combine(fullDirectory, "framework.json");
            var parsed = ManifestCodec.ReadFramework(File.ReadAllBytes(manifestPath));
            if (!parsed.IsValid || parsed.Value is null)
            {
                Console.Error.WriteLine("Invalid framework.json: " + string.Join("; ", parsed.Issues.Select(issue => issue.Code + ": " + issue.Message)));
                return 2;
            }

            var manifest = parsed.Value;
            if (manifest.Runtime.Kind != HostApi.DotNetRuntimeKind)
            {
                Console.Error.WriteLine("This worker supports runtime.kind 'dotnet' only in v1; got '" + manifest.Runtime.Kind + "'.");
                return 2;
            }

            var assemblyPath = FullPathInside(fullDirectory, manifest.Runtime.Assembly!);
            if (!File.Exists(assemblyPath))
            {
                Console.Error.WriteLine("Framework assembly is missing: " + assemblyPath);
                return 2;
            }

            Environment.SetEnvironmentVariable("PATCHBAY_FRAMEWORK_DIR", fullDirectory);
            var context = new FrameworkLoadContext(fullDirectory, assemblyPath);
            Assembly assembly;
            try
            {
                assembly = context.LoadFromAssemblyPath(assemblyPath);
            }
            catch (Exception exception) when (exception is BadImageFormatException or FileLoadException or FileNotFoundException)
            {
                Console.Error.WriteLine("Could not load framework assembly: " + exception.Message);
                return 2;
            }

            var entryType = assembly.GetType(manifest.Runtime.EntryType!, throwOnError: false);
            if (entryType is null)
            {
                Console.Error.WriteLine("Framework entry type was not found: " + manifest.Runtime.EntryType);
                return 2;
            }

            if (!typeof(IFramework).IsAssignableFrom(entryType) || entryType.IsAbstract || entryType.GetConstructor(Type.EmptyTypes) is null)
            {
                Console.Error.WriteLine("Framework entry type must be a concrete IFramework implementation with a public parameterless constructor.");
                return 2;
            }

            IFramework framework;
            try
            {
                framework = (IFramework)Activator.CreateInstance(entryType)!;
            }
            catch (TargetInvocationException exception)
            {
                Console.Error.WriteLine("Framework construction failed: " + (exception.InnerException ?? exception).Message);
                return 2;
            }

            if (framework.Manifest is null)
            {
                Console.Error.WriteLine("Framework returned a null Manifest.");
                return 2;
            }

            var server = new WorkerServer(framework);
            return await server.RunAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Worker fatal error: " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    internal static string FullPathInside(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Path escapes the framework package: " + relative);
        }

        return full;
    }
}

internal sealed class FrameworkLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver resolver;
    private readonly string directory;

    public FrameworkLoadContext(string directory, string mainAssemblyPath)
        : base("PatchbayFramework", isCollectible: false)
    {
        this.directory = directory;
        resolver = new AssemblyDependencyResolver(mainAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, typeof(IFramework).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
        {
            return typeof(IFramework).Assembly;
        }

        var resolved = resolver.ResolveAssemblyToPath(assemblyName);
        if (resolved is not null)
        {
            return LoadFromAssemblyPath(resolved);
        }

        var candidate = Path.Combine(directory, "bin", assemblyName.Name + ".dll");
        return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var resolved = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return resolved is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(resolved);
    }
}

internal sealed class WorkerServer
{
    private readonly IFramework framework;
    private readonly TextReader input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, 65536);
    private readonly TextWriter output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 65536) { AutoFlush = true };
    private readonly object writeGate = new();

    public WorkerServer(IFramework framework)
    {
        this.framework = framework;
    }

    public async Task<int> RunAsync()
    {
        while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            long id = 0;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                id = root.GetProperty("id").GetInt64();
                var method = root.GetProperty("method").GetString() ?? string.Empty;
                var parameters = root.TryGetProperty("params", out var paramsElement) ? paramsElement : default;
                object? result = await DispatchAsync(method, parameters).ConfigureAwait(false);
                var resultElement = JsonSerializer.SerializeToElement(result, result?.GetType() ?? typeof(object), PatchbayJson.Options);
                Write(new RpcResponse(id, resultElement, null));
            }
            catch (FrameworkRejectedException exception)
            {
                Write(new RpcResponse(id, null, new RpcError(WorkerProtocol.FrameworkRejected, exception.Message, exception.Code)));
            }
            catch (TargetChangedException exception)
            {
                Write(new RpcResponse(id, null, new RpcError(WorkerProtocol.FrameworkError, exception.Message, "TARGET_CHANGED")));
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException or HostCapabilityDeniedException or OperationCanceledException or IOException)
            {
                Write(new RpcResponse(id, null, new RpcError(WorkerProtocol.FrameworkError, exception.Message)));
            }
            catch (Exception exception)
            {
                Write(new RpcResponse(id, null, new RpcError(WorkerProtocol.FrameworkError, exception.GetType().Name + ": " + exception.Message)));
            }
        }

        return 0;
    }

    private Task<object?> DispatchAsync(string method, JsonElement parameters)
    {
        switch (method)
        {
            case WorkerProtocol.ValidateMethod:
            {
                var request = parameters.Deserialize<ValidateRequest>(PatchbayJson.Options) ?? throw new InvalidDataException("validate params are missing.");
                return Task.FromResult<object?>(framework.Validate(request.Module));
            }

            case WorkerProtocol.DiscoverMethod:
            {
                var request = parameters.Deserialize<DiscoverRequest>(PatchbayJson.Options) ?? throw new InvalidDataException("discover params are missing.");
                IReadOnlyList<DiscoveredTarget> targets = framework is IDiscoverableFramework discoverable
                    ? discoverable.Discover(request.Request, CancellationToken.None)
                    : [];
                return Task.FromResult<object?>(targets);
            }

            case WorkerProtocol.PlanMethod:
            {
                var request = parameters.Deserialize<PlanRequest>(PatchbayJson.Options) ?? throw new InvalidDataException("plan params are missing.");
                return Task.FromResult<object?>(framework.Plan(request.Request, CancellationToken.None));
            }

            case WorkerProtocol.ApplyMethod:
                return ApplyAsync(parameters);

            default:
                throw new JsonException("Unknown worker method: " + method);
        }
    }

    private async Task<object?> ApplyAsync(JsonElement parameters)
    {
        var request = parameters.Deserialize<ApplyRequest>(PatchbayJson.Options) ?? throw new InvalidDataException("apply params are missing.");
        Directory.CreateDirectory(request.Context.StateDirectory);
        var granted = new HashSet<string>(request.Context.GrantedPermissions, StringComparer.Ordinal);
        var session = new HostSession(
            request.Context.RunId,
            request.Context.StateDirectory,
            request.Context.IsElevated,
            granted,
            progress => Notify(WorkerProtocol.ProgressMethod, progress));
        return await framework.ApplyAsync(request.Plan, session, CancellationToken.None).ConfigureAwait(false);
    }

    private void Notify(string method, object payload)
    {
        var element = JsonSerializer.SerializeToElement(payload, payload.GetType(), PatchbayJson.Options);
        Write(new RpcNotification(method, element));
    }

    private void Write<T>(T message)
    {
        var line = JsonSerializer.Serialize(message, PatchbayJson.Options);
        lock (writeGate)
        {
            output.WriteLine(line);
            output.Flush();
        }
    }
}
