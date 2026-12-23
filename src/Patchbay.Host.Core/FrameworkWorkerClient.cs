using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

/// <summary>
/// Host-side client for a framework worker process. Messages are newline-delimited JSON over stdio.
/// Progress notifications may arrive between responses and are dispatched to the active apply callback.
/// </summary>
public sealed class FrameworkWorkerClient : IAsyncDisposable
{
    private readonly Process process;
    private readonly StreamWriter stdin;
    private readonly Task readLoop;
    private readonly Task stderrLoop;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly StringBuilder stderr = new();
    private long nextId;
    private volatile Action<ProgressEvent>? progressSink;
    private int disposed;

    private FrameworkWorkerClient(Process process)
    {
        this.process = process;
        stdin = process.StandardInput;
        stdin.AutoFlush = false;
        readLoop = Task.Run(ReadLoopAsync);
        stderrLoop = Task.Run(ReadStderrAsync);
    }

    public int ProcessId => process.Id;

    public static string DefaultWorkerPath =>
        Environment.GetEnvironmentVariable("PATCHBAY_WORKER_PATH") is { Length: > 0 } configured
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "worker", "Patchbay.Host.Worker.dll");

    public static FrameworkWorkerClient Start(string frameworkDirectory, string? workerAssemblyPath = null)
    {
        var fullFrameworkDirectory = Path.GetFullPath(frameworkDirectory);
        if (!Directory.Exists(fullFrameworkDirectory))
        {
            throw new DirectoryNotFoundException("Framework directory does not exist: " + fullFrameworkDirectory);
        }

        var workerPath = Path.GetFullPath(workerAssemblyPath ?? DefaultWorkerPath);
        if (!File.Exists(workerPath))
        {
            throw new FileNotFoundException("Patchbay.Host.Worker was not found. Build the solution or set PATCHBAY_WORKER_PATH.", workerPath);
        }

        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = fullFrameworkDirectory,
        };

        if (workerPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = ResolveDotnetHost();
            info.ArgumentList.Add(workerPath);
        }
        else
        {
            info.FileName = workerPath;
        }

        info.ArgumentList.Add("--framework-dir");
        info.ArgumentList.Add(fullFrameworkDirectory);

        var process = Process.Start(info) ?? throw new IOException("Could not start the framework worker process.");
        return new FrameworkWorkerClient(process);
    }

    private static string ResolveDotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath && File.Exists(hostPath))
        {
            return hostPath;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidate = Path.Combine(programFiles, "dotnet", "dotnet.exe");
        return File.Exists(candidate) ? candidate : "dotnet";
    }

    public async Task<ModuleValidation> ValidateAsync(ModulePackage module, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        return await SendAsync<ModuleValidation>(WorkerProtocol.ValidateMethod, new ValidateRequest(module), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiscoveredTarget>> DiscoverAsync(DiscoveryRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await SendAsync<List<DiscoveredTarget>>(WorkerProtocol.DiscoverMethod, new DiscoverRequest(request), ct).ConfigureAwait(false);
    }

    public async Task<ExecutionPlan> PlanAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await SendAsync<ExecutionPlan>(WorkerProtocol.PlanMethod, new PlanRequest(request), ct).ConfigureAwait(false);
    }

    public async Task<ExecutionResult> ApplyAsync(ExecutionPlan plan, ApplyContext context, Action<ProgressEvent>? progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);
        progressSink = progress;
        try
        {
            return await SendAsync<ExecutionResult>(WorkerProtocol.ApplyMethod, new ApplyRequest(plan, context), ct).ConfigureAwait(false);
        }
        finally
        {
            progressSink = null;
        }
    }

    private async Task<T> SendAsync<T>(string method, object parameters, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        var id = Interlocked.Increment(ref nextId);
        var parameterElement = JsonSerializer.SerializeToElement(parameters, parameters.GetType(), PatchbayJson.Options);
        var request = new RpcRequest(id, method, parameterElement);
        var line = JsonSerializer.Serialize(request, PatchbayJson.Options);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(id, completion))
        {
            throw new InvalidOperationException("Duplicate worker request id.");
        }

        using var registration = ct.Register(() => completion.TrySetCanceled(ct));
        try
        {
            await writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await stdin.WriteLineAsync(line).ConfigureAwait(false);
                await stdin.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                writeGate.Release();
            }

            var result = await completion.Task.ConfigureAwait(false);
            return result.Deserialize<T>(PatchbayJson.Options)
                ?? throw new InvalidDataException("Worker returned an empty result for " + method + ".");
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException exception)
                {
                    throw new InvalidDataException("Worker emitted non-JSON output: " + Truncate(line, 300), exception);
                }

                using (document)
                {
                    var root = document.RootElement;
                    if (root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number)
                    {
                        var id = idElement.GetInt64();
                        if (pending.TryRemove(id, out var completion))
                        {
                            if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.Object)
                            {
                                var error = errorElement.Deserialize<RpcError>(PatchbayJson.Options);
                                completion.TrySetException(error is null
                                    ? new InvalidOperationException("Worker returned an unspecified error.")
                                    : error.Code == WorkerProtocol.FrameworkRejected && !string.IsNullOrEmpty(error.Data)
                                        ? new FrameworkRejectedException(error.Data, error.Message)
                                        : new InvalidOperationException($"Worker error {error.Code}: {error.Message}"));
                            }
                            else if (root.TryGetProperty("result", out var resultElement))
                            {
                                completion.TrySetResult(resultElement.Clone());
                            }
                            else
                            {
                                completion.TrySetException(new InvalidDataException("Worker response has neither result nor error."));
                            }
                        }
                    }
                    else if (root.TryGetProperty("method", out var methodElement) && methodElement.GetString() == WorkerProtocol.ProgressMethod &&
                             root.TryGetProperty("params", out var progressElement))
                    {
                        var progress = progressElement.Deserialize<ProgressEvent>(PatchbayJson.Options);
                        if (progress is not null)
                        {
                            try
                            {
                                progressSink?.Invoke(progress);
                            }
                            catch (Exception)
                            {
                                // A progress sink cannot invalidate the worker transaction.
                            }
                        }
                    }
                }
            }

            FailPending(new IOException("Framework worker exited unexpectedly." + StderrSuffix()));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException)
        {
            FailPending(exception);
        }
    }

    private async Task ReadStderrAsync()
    {
        try
        {
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (stderr)
                {
                    if (stderr.Length < 32768)
                    {
                        stderr.AppendLine(line);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
    }

    private string StderrSuffix()
    {
        lock (stderr)
        {
            return stderr.Length == 0 ? string.Empty : " stderr: " + stderr.ToString().Trim();
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var pair in pending)
        {
            pair.Value.TrySetException(exception);
        }

        pending.Clear();
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        lifetime.Cancel();
        try
        {
            await writeGate.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            try
            {
                stdin.Close();
            }
            finally
            {
                writeGate.Release();
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or TimeoutException or IOException)
        {
        }

        try
        {
            if (!process.HasExited)
            {
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                        await process.WaitForExitAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        catch (InvalidOperationException)
        {
        }

        FailPending(new ObjectDisposedException(nameof(FrameworkWorkerClient)));
        try
        {
            await Task.WhenAll(readLoop, stderrLoop).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException or AggregateException)
        {
        }

        process.Dispose();
        writeGate.Dispose();
        lifetime.Dispose();
    }
}
