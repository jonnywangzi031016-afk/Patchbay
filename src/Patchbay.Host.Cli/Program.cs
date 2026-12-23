using System.Globalization;
using System.Text;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;
using Patchbay.Localization;
using static Patchbay.Localization.Localizer;

namespace Patchbay.Host.Cli;

internal sealed class CliUsageException(string message) : Exception(message);

internal sealed class ParsedOptions
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);

    public void AddValue(string name, string value)
    {
        if (!values.TryGetValue(name, out var list))
        {
            list = [];
            values[name] = list;
        }

        list.Add(value);
    }

    public void AddFlag(string name) => flags.Add(name);

    public bool Flag(string name) => flags.Contains(name);

    public string? Single(string name) => values.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : null;

    public string Required(string name) => Single(name) is { Length: > 0 } value ? value : throw new CliUsageException(F("Missing required option --{0}.", "缺少必填选项 --{0}。", name));

    public IReadOnlyList<string> Multi(string name) => values.TryGetValue(name, out var list) ? list : [];

    public IReadOnlyDictionary<string, string> ToDictionary() => values.ToDictionary(pair => pair.Key, pair => pair.Value[^1], StringComparer.Ordinal);
}

internal static class Program
{
    private const string UsageEnglish = """
        Patchbay Host CLI 0.1.0
          patchbay version | help
          patchbay framework list | install <dir> | remove <id> [--version <v>] [--platform <p>]
          patchbay module list --framework <id> [--target-platform <arch>] [--section <slug>] [--since <yyyy-MM-dd>]
          patchbay module install <dir> | remove <id> [--framework <id>] [--target-platform <arch>]
          patchbay discover --framework <id> --module <id> [--target-platform <arch>] --root <path>... [--include-aux] [--allow-experimental] [--allow-structural]
          patchbay plan --framework <id> --module <id> --target <path>... [--allow-experimental] [--allow-structural]
          patchbay run --framework <id> --module <id> --target <path>... [--yes] [--dry-run] [--allow-experimental] [--allow-structural]
          patchbay watch --framework <id> --module <id> --root <path>... [--target-platform <arch>] [--interval <seconds>] [--once] [--apply] [--include-aux] [--allow-experimental] [--allow-structural]
          patchbay receipts list | show <runId> | rollback <runId>

        Signing and trust:
          patchbay keygen --private <path> --public <path>
          patchbay sign --manifest <path> --key-id <id> --private <path>
          patchbay trust show
          patchbay trust root-add --key-id <id> --public <path>
          patchbay trust authorize --signer-public <path> --key-id <id> --publisher-id <id> --roles <role[,role]> --root-id <id> --root-private <path>

        Global options accepted by every command:
          --data <dir>              Host data directory (default: %LocalAppData%\Patchbay\data)
          --allow-unsigned-dev      Development mode: bypass package signature policy
          --worker <path>           Explicit path to Patchbay.Host.Worker.dll
          --lang <zh|en>            Force UI language; defaults to the system language
        """;

    private const string UsageChinese = """
        Patchbay Host 命令行 0.1.0
          patchbay version | help
          patchbay framework list | install <目录> | remove <框架ID> [--version <版本>] [--platform <平台>]
          patchbay module list --framework <框架ID> [--target-platform <架构>] [--section <板块>] [--since <yyyy-MM-dd>]
          patchbay module install <目录> | remove <模块ID> [--framework <框架ID>] [--target-platform <架构>]
          patchbay discover --framework <框架ID> --module <模块ID> [--target-platform <架构>] --root <路径>... [--include-aux] [--allow-experimental] [--allow-structural]
          patchbay plan --framework <框架ID> --module <模块ID> --target <文件路径>... [--allow-experimental] [--allow-structural]
          patchbay run --framework <框架ID> --module <模块ID> --target <文件路径>... [--yes] [--dry-run] [--allow-experimental] [--allow-structural]
          patchbay watch --framework <框架ID> --module <模块ID> --root <路径>... [--target-platform <架构>] [--interval <秒>] [--once] [--apply] [--include-aux] [--allow-experimental] [--allow-structural]
          patchbay receipts list | show <运行ID> | rollback <运行ID>

        签名与信任：
          patchbay keygen --private <私钥路径> --public <公钥路径>
          patchbay sign --manifest <清单路径> --key-id <密钥ID> --private <私钥路径>
          patchbay trust show
          patchbay trust root-add --key-id <密钥ID> --public <公钥路径>
          patchbay trust authorize --signer-public <公钥路径> --key-id <密钥ID> --publisher-id <发布者ID> --roles <角色[,角色]> --root-id <根密钥ID> --root-private <根私钥路径>

        所有命令都接受的全局选项：
          --data <目录>              宿主数据目录（默认：%LocalAppData%\Patchbay\data）
          --allow-unsigned-dev       开发模式：跳过包签名策略
          --worker <路径>            显式指定 Patchbay.Host.Worker.dll
          --lang <zh|en>             强制界面语言；默认跟随系统（中文系统用中文，其余用英文）
        """;

    private static string Usage => T(UsageEnglish, UsageChinese);

    private static readonly string[] GlobalValueOptions = ["data", "worker", "lang"];
    private static readonly string[] GlobalFlags = ["allow-unsigned-dev", "json"];

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (Exception exception) when (exception is IOException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            // Redirected or exotic consoles may not support changing output encoding; localized text still works with defaults.
        }

        Configure(ExtractLanguageOverride(args));
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            args = NormalizeGlobalOptions(args);
            if (args.Length == 0)
            {
                Console.WriteLine(Usage);
                return 2;
            }

            if (args[0] is "help" or "--help" or "-h")
            {
                Console.WriteLine(Usage);
                return 0;
            }

            if (args[0] is "version" or "--version")
            {
                Console.WriteLine($"Patchbay {PatchbayHost.HostVersion} (hostApi {HostApi.Version})");
                return 0;
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            return args[0] switch
            {
                "framework" => FrameworkCommand(args, cancellation.Token),
                "module" => ModuleCommand(args, cancellation.Token),
                "discover" => await DiscoverCommandAsync(args, cancellation.Token).ConfigureAwait(false),
                "plan" => await PlanCommandAsync(args, cancellation.Token).ConfigureAwait(false),
                "run" => await RunCommandAsync(args, cancellation.Token).ConfigureAwait(false),
                "watch" => await WatchCommandAsync(args, cancellation.Token).ConfigureAwait(false),
                "receipts" => ReceiptsCommand(args),
                "keygen" => KeygenCommand(args),
                "sign" => SignCommand(args),
                "trust" => TrustCommand(args),
                _ => throw new CliUsageException(F("Unknown command: {0}", "未知命令：{0}", args[0])),
            };
        }
        catch (CliUsageException exception)
        {
            Console.Error.WriteLine(T("error: ", "错误：") + exception.Message);
            Console.Error.WriteLine(T("Run 'patchbay help' for usage.", "运行 'patchbay help' 查看用法。"));
            return 2;
        }
        catch (FrameworkRejectedException exception)
        {
            Console.Error.WriteLine(F("rejected [{0}]: {1}", "已拒绝 [{0}]：{1}", exception.Code, exception.Message));
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(T("Cancelled.", "已取消。"));
            return 130;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or TrustStoreException or ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine(T("error: ", "错误：") + exception.Message);
            return 1;
        }
    }

    private static string? ExtractLanguageOverride(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--lang")
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>Allows global options before or after the command; they are re-appended after the command tokens.</summary>
    private static string[] NormalizeGlobalOptions(string[] args)
    {
        var commandTokens = new List<string>();
        var globals = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token is "--data" or "--worker" or "--lang")
            {
                if (i + 1 >= args.Length)
                {
                    throw new CliUsageException(F("Missing value for {0}", "选项 {0} 缺少值。", token));
                }

                globals.Add(token);
                globals.Add(args[++i]);
            }
            else if (token is "--allow-unsigned-dev" or "--json")
            {
                globals.Add(token);
            }
            else
            {
                commandTokens.Add(token);
            }
        }

        if (commandTokens.Count == 0)
        {
            return [];
        }

        commandTokens.AddRange(globals);
        return commandTokens.ToArray();
    }

    private static ParsedOptions Parse(string[] args, int start, string[] valueOptions, string[] multiOptions, string[] flagOptions)
    {
        var values = new HashSet<string>(GlobalValueOptions.Concat(valueOptions).Concat(multiOptions), StringComparer.Ordinal);
        var multi = new HashSet<string>(multiOptions, StringComparer.Ordinal);
        var flags = new HashSet<string>(GlobalFlags.Concat(flagOptions), StringComparer.Ordinal);
        var options = new ParsedOptions();
        for (var i = start; i < args.Length; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                throw new CliUsageException(F("Unexpected positional argument: {0}", "意外的位置参数：{0}", token));
            }

            var name = token[2..];
            if (flags.Contains(name))
            {
                options.AddFlag(name);
                continue;
            }

            if (!values.Contains(name))
            {
                throw new CliUsageException(F("Unknown option: {0}", "未知选项：{0}", token));
            }

            if (i + 1 >= args.Length)
            {
                throw new CliUsageException(F("Missing value for {0}", "选项 {0} 缺少值。", token));
            }

            var value = args[++i];
            if (multi.Contains(name))
            {
                options.AddValue(name, value);
            }
            else
            {
                if (options.Single(name) is not null)
                {
                    throw new CliUsageException(F("Duplicate option: {0}", "重复的选项：{0}", token));
                }

                options.AddValue(name, value);
            }
        }

        return options;
    }

    private static PatchbayHost CreateHost(ParsedOptions options)
    {
        var data = options.Single("data") ?? HostOptions.DefaultDataDirectory();
        var worker = options.Single("worker");
        if (worker is not null && !File.Exists(worker))
        {
            throw new CliUsageException(T("Worker assembly was not found: ", "找不到 Worker 程序集：") + worker);
        }

        return new PatchbayHost(new HostOptions
        {
            DataDirectory = data,
            AllowUnsignedDev = options.Flag("allow-unsigned-dev"),
            WorkerAssemblyPath = worker,
        });
    }

    private static int FrameworkCommand(string[] args, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            throw new CliUsageException(T("framework requires a subcommand: list, install or remove.", "framework 需要子命令：list、install 或 remove。"));
        }

        switch (args[1])
        {
            case "list":
            {
                var options = Parse(args, 2, [], [], []);
                var host = CreateHost(options);
                var frameworks = host.GetFrameworks();
                if (frameworks.Count == 0)
                {
                    Console.WriteLine(T("No frameworks installed in ", "以下目录中没有已安装的框架：") + host.FrameworksRoot);
                }

                foreach (var framework in frameworks)
                {
                    if (framework.Package is null)
                    {
                        Console.WriteLine(F("INVALID  {0}: {1}", "无效     {0}: {1}", framework.Directory, framework.Error));
                        continue;
                    }

                    var manifest = framework.Package.Manifest;
                    var trustLabel = framework.Package.Trust.Level == TrustLevel.LocalUnsigned ? T("unsigned-dev", "未签名开发版") : T("verified", "已验证");
                    Console.WriteLine(F("{0}  {1}  {2}  {3}  scope={4} app(s)  {5}", "{0}  {1}  {2}  {3}  范围={4} 个应用  {5}", trustLabel, manifest.Id, manifest.Version, manifest.Platform, manifest.Scope.Apps.Count, framework.Directory));
                }

                return 0;
            }

            case "install":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("framework install requires a package directory.", "framework install 需要提供包目录。"));
                }

                var options = Parse(args, 3, [], [], []);
                var host = CreateHost(options);
                var package = host.InstallFramework(args[2]);
                Console.WriteLine(F("Installed framework {0} {1} [{2}] at {3} (trust: {4}).", "已安装框架 {0} {1} [{2}]，位置：{3}（信任：{4}）。", package.Manifest.Id, package.Manifest.Version, package.Manifest.Platform, package.RootPath, package.Trust.Level));
                return 0;
            }

            case "remove":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("framework remove requires a framework id.", "framework remove 需要提供框架 ID。"));
                }

                var options = Parse(args, 3, ["version", "platform"], [], []);
                var host = CreateHost(options);
                var removed = host.RemoveFramework(args[2], options.Single("version"), options.Single("platform"));
                Console.WriteLine(F("Removed {0} framework package(s).", "已移除 {0} 个框架包。", removed));
                return removed > 0 ? 0 : 1;
            }

            default:
                throw new CliUsageException(F("Unknown framework subcommand: {0}", "未知的 framework 子命令：{0}", args[1]));
        }
    }

    private static int ModuleCommand(string[] args, CancellationToken ct)
    {
        if (args.Length < 2)
        {
            throw new CliUsageException(T("module requires a subcommand: list, install or remove.", "module 需要子命令：list、install 或 remove。"));
        }

        switch (args[1])
        {
            case "list":
            {
                var options = Parse(args, 2, ["framework", "target-platform", "section", "since"], [], []);
                var host = CreateHost(options);
                var frameworkId = options.Required("framework");
                var framework = host.GetFramework(frameworkId) ?? throw new InvalidOperationException(F("Framework '{0}' is not installed for {1}.", "框架“{0}”未安装（当前运行架构：{1}）。", frameworkId, PatchbayHost.CurrentRuntimePlatform));
                DateOnly? since = null;
                if (options.Single("since") is { } sinceText)
                {
                    if (!PackagePathRules.TryParseReleaseDate(sinceText, out var parsedSince))
                    {
                        throw new CliUsageException(T("--since must be a date in yyyy-MM-dd format.", "--since 必须是 yyyy-MM-dd 格式的日期。"));
                    }

                    since = parsedSince;
                }

                var probes = host.ProbeModulesAsync(framework, options.Single("target-platform"), options.Single("section"), since, admit: true, ct).GetAwaiter().GetResult();
                if (probes.Count == 0)
                {
                    Console.WriteLine(T("No modules found in framework namespace ", "该框架命名空间中没有找到模块：") + framework.Manifest.Id);
                }

                foreach (var probe in probes)
                {
                    var platform = probe.Package?.Manifest.TargetPlatform ?? "?";
                    var detail = probe.Admitted ? T(probe.Detail, "框架已验证载荷并签发准入凭条。") : probe.Detail;
                    Console.WriteLine($"{StatusTextCli(probe.Status),-22} {probe.ModuleId,-28} {platform,-9} {detail}");
                    if (probe.Admission is not null && probe.Admitted)
                    {
                        Console.WriteLine(F("    admission: framework {0}, payload {1}..., content {2}...", "    准入凭条：框架 {0}，载荷 {1}...，内容 {2}...", probe.Admission.FrameworkVersion, probe.Admission.PayloadEntrySha256[..16], probe.Admission.ModuleContentSha256[..16]));
                    }
                }

                return 0;
            }

            case "install":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("module install requires a package directory.", "module install 需要提供包目录。"));
                }

                var options = Parse(args, 3, [], [], []);
                var host = CreateHost(options);
                var module = host.InstallModule(args[2]);
                Console.WriteLine(F("Installed module {0} for {1} [{2}] (trust: {3}). Run 'patchbay module list --framework {1}' to admit it.", "已安装模块 {0}（框架 {1}，目标架构 {2}，信任：{3}）。运行 'patchbay module list --framework {1}' 完成准入。", module.Manifest.Id, module.Manifest.Requires.Framework.Id, module.Manifest.TargetPlatform, module.Trust.Level));
                return 0;
            }

            case "remove":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("module remove requires a module id.", "module remove 需要提供模块 ID。"));
                }

                var options = Parse(args, 3, ["framework", "target-platform"], [], []);
                var host = CreateHost(options);
                var removed = host.RemoveModule(args[2], options.Single("framework"), options.Single("target-platform"));
                Console.WriteLine(F("Removed {0} module package(s).", "已移除 {0} 个模块包。", removed));
                return removed > 0 ? 0 : 1;
            }

            default:
                throw new CliUsageException(F("Unknown module subcommand: {0}", "未知的 module 子命令：{0}", args[1]));
        }
    }

    private static async Task<ModulePackage> ResolveModuleAsync(PatchbayHost host, FrameworkPackage framework, string moduleId, string? targetPlatform, CancellationToken ct)
    {
        var probes = await host.ProbeModulesAsync(framework, targetPlatform, admit: true, ct: ct).ConfigureAwait(false);
        var matches = probes.Where(probe => probe.Admitted && probe.Package is not null && string.Equals(probe.Package.Manifest.Id, moduleId, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            var related = probes.Where(probe => string.Equals(probe.ModuleId, moduleId, StringComparison.Ordinal)).Select(probe => probe.Status + ": " + probe.Detail).ToList();
            throw new InvalidOperationException(F("Module '{0}' is not admitted for framework '{1}'.", "模块“{0}”尚未在框架“{1}”下通过准入。", moduleId, framework.Manifest.Id) + (related.Count > 0 ? " " + string.Join(" | ", related) : string.Empty));
        }

        if (matches.Count > 1)
        {
            throw new InvalidOperationException(T("Module is admitted for multiple target platforms; specify --target-platform.", "该模块在多个目标架构下都已准入；请指定 --target-platform。"));
        }

        return matches[0].Package!;
    }

    private static async Task<int> DiscoverCommandAsync(string[] args, CancellationToken ct)
    {
        var options = Parse(args, 1, ["framework", "module", "target-platform"], ["root"], ["include-aux", "allow-experimental", "allow-structural"]);
        var host = CreateHost(options);
        var frameworkId = options.Required("framework");
        var framework = host.GetFramework(frameworkId) ?? throw new InvalidOperationException(F("Framework '{0}' is not installed for {1}.", "框架“{0}”未安装（当前运行架构：{1}）。", frameworkId, PatchbayHost.CurrentRuntimePlatform));
        var module = await ResolveModuleAsync(host, framework, options.Required("module"), options.Single("target-platform"), ct).ConfigureAwait(false);
        var roots = options.Multi("root");
        if (roots.Count == 0)
        {
            throw new CliUsageException(T("discover requires at least one --root <path>.", "discover 至少需要一个 --root <路径>。"));
        }

        var requestOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (options.Flag("allow-experimental"))
        {
            requestOptions["allowExperimental"] = "true";
        }

        if (options.Flag("allow-structural"))
        {
            requestOptions["allowStructural"] = "true";
        }

        var targets = await host.DiscoverAsync(framework, module, roots, options.Flag("include-aux"), requestOptions, null, ct).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            Console.WriteLine(T("No targets matched this module under the supplied roots.", "在指定的根目录下没有找到与该模块匹配的目标。"));
            return 0;
        }

        foreach (var target in targets)
        {
            Console.WriteLine($"{(target.Eligible ? T("eligible", "可修补") : T("not-eligible", "不可修补")),-12} {StatusTextCli(target.StatusCode),-22} {target.AppVersion,-16} {target.Target.Locator}");
            if (!string.IsNullOrEmpty(target.Detail))
            {
                Console.WriteLine("    " + target.Detail);
            }
        }

        return 0;
    }

    private static Dictionary<string, string> PlanOptions(ParsedOptions options)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (options.Flag("allow-experimental"))
        {
            result["allowExperimental"] = "true";
        }

        if (options.Flag("allow-structural"))
        {
            result["allowStructural"] = "true";
        }

        return result;
    }

    private static List<TargetRef> TargetRefs(ParsedOptions options, ModulePackage module)
    {
        var paths = options.Multi("target");
        if (paths.Count == 0)
        {
            throw new CliUsageException(T("At least one --target <path> is required.", "至少需要一个 --target <路径>。"));
        }

        var kind = (module.Manifest.TargetKinds ?? []).Contains("file.pe", StringComparer.Ordinal) ? "file.pe" : "file.text";
        // Both kinds carry an absolute file path; the framework validates target kind membership and the actual file.
        return paths.Select(path => new TargetRef(kind, Path.GetFullPath(path))).ToList();
    }

    private static void PrintPlan(ExecutionPlan plan)
    {
        Console.WriteLine(F("Plan {0}", "计划 {0}", plan.PlanId));
        Console.WriteLine("  " + plan.Summary);
        Console.WriteLine(F("  assurance: {0}  risk: {1}  targets: {2}  steps: {3}", "  保证等级：{0}  风险：{1}  目标数：{2}  步骤数：{3}", AssuranceTextCli(plan.Assurance), RiskTextCli(plan.Risk), plan.Targets.Count, plan.Steps.Count));
        foreach (var step in plan.Steps)
        {
            var where = step.Offset is { } offset ? $" @ 0x{offset:X}" : string.Empty;
            Console.WriteLine($"    [{step.Kind}] {step.Rule ?? step.Kind}{where}: {step.Description}");
        }
    }

    private static async Task<int> PlanCommandAsync(string[] args, CancellationToken ct)
    {
        var options = Parse(args, 1, ["framework", "module", "target-platform"], ["target"], ["allow-experimental", "allow-structural"]);
        var host = CreateHost(options);
        var frameworkId = options.Required("framework");
        var framework = host.GetFramework(frameworkId) ?? throw new InvalidOperationException(F("Framework '{0}' is not installed for {1}.", "框架“{0}”未安装（当前运行架构：{1}）。", frameworkId, PatchbayHost.CurrentRuntimePlatform));
        var module = await ResolveModuleAsync(host, framework, options.Required("module"), options.Single("target-platform"), ct).ConfigureAwait(false);
        var targets = TargetRefs(options, module);
        var plan = await host.PlanAsync(framework, module, targets, PlanOptions(options), ct).ConfigureAwait(false);
        PrintPlan(plan);
        return 0;
    }

    private static async Task<int> RunCommandAsync(string[] args, CancellationToken ct)
    {
        var options = Parse(args, 1, ["framework", "module", "target-platform"], ["target"], ["yes", "dry-run", "allow-experimental", "allow-structural"]);
        var host = CreateHost(options);
        var frameworkId = options.Required("framework");
        var framework = host.GetFramework(frameworkId) ?? throw new InvalidOperationException(F("Framework '{0}' is not installed for {1}.", "框架“{0}”未安装（当前运行架构：{1}）。", frameworkId, PatchbayHost.CurrentRuntimePlatform));
        var module = await ResolveModuleAsync(host, framework, options.Required("module"), options.Single("target-platform"), ct).ConfigureAwait(false);
        var targets = TargetRefs(options, module);
        var planOptions = PlanOptions(options);

        if (options.Flag("dry-run"))
        {
            var dryPlan = await host.PlanAsync(framework, module, targets, planOptions, ct).ConfigureAwait(false);
            PrintPlan(dryPlan);
            Console.WriteLine(T("Dry run only; nothing was changed.", "仅试运行，未修改任何文件。"));
            return 0;
        }

        var preview = await host.PlanAsync(framework, module, targets, planOptions, ct).ConfigureAwait(false);
        PrintPlan(preview);
        if (!options.Flag("yes"))
        {
            Console.Write(T("Apply this plan? [y/N] ", "是否应用此计划？[y/N] "));
            var answer = Console.ReadLine();
            if (answer is null || !answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(T("Cancelled; nothing was changed.", "已取消，未修改任何文件。"));
                return 0;
            }
        }

        var outcome = await host.RunAsync(framework, module, targets, planOptions, progress =>
        {
            var counter = progress.Total > 0 ? $" ({progress.Index}/{progress.Total})" : string.Empty;
            Console.WriteLine($"  [{progress.Phase}] {progress.Message}{counter}");
        }, ct).ConfigureAwait(false);

        var result = outcome.Result!;
        Console.WriteLine(F("Result: {0} — {1}", "结果：{0} — {1}", StatusTextCli(result.Status.ToString()), result.Summary));
        foreach (var target in result.Targets)
        {
            Console.WriteLine($"  {StatusTextCli(target.StatusCode),-16} {target.Target.Locator}");
        }

        if (result.FileCommits is { Count: > 0 })
        {
            Console.WriteLine(F("  File commits: {0}", "  文件提交数：{0}", result.FileCommits.Count));
            foreach (var commit in result.FileCommits)
            {
                Console.WriteLine($"    {commit.TargetPath}: {commit.BeforeSha256[..12]}... -> {commit.AfterSha256[..12]}... backup={commit.BackupPath}");
            }
        }

        if (outcome.RunId is not null)
        {
            Console.WriteLine(F("Receipt: {0} (rollback with: patchbay receipts rollback {0} --data \"{1}\")", "收据：{0}（回滚命令：patchbay receipts rollback {0} --data \"{1}\"）", outcome.RunId, host.DataDirectory));
        }

        return result.Status is ExecutionStatus.Completed or ExecutionStatus.AlreadyApplied or ExecutionStatus.NothingToDo ? 0 : 1;
    }

    private static async Task<int> WatchCommandAsync(string[] args, CancellationToken ct)
    {
        var options = Parse(args, 1, ["framework", "module", "target-platform", "interval"], ["root"], ["once", "apply", "include-aux", "allow-experimental", "allow-structural"]);
        var host = CreateHost(options);
        var frameworkId = options.Required("framework");
        var moduleId = options.Required("module");
        var roots = options.Multi("root");
        if (roots.Count == 0)
        {
            throw new CliUsageException(T("watch requires at least one --root <path>.", "watch 至少需要一个 --root <路径>。"));
        }

        var seconds = 30d;
        if (options.Single("interval") is { } intervalText && (!double.TryParse(intervalText, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || seconds < 1 || seconds > 86400))
        {
            throw new CliUsageException(T("--interval must be a number of seconds between 1 and 86400.", "--interval 必须是 1 到 86400 之间的秒数。"));
        }

        var requestOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (options.Flag("allow-experimental"))
        {
            requestOptions["allowExperimental"] = "true";
        }

        if (options.Flag("allow-structural"))
        {
            requestOptions["allowStructural"] = "true";
        }

        var apply = options.Flag("apply");
        var once = options.Flag("once");
        var watch = new WatchService(host, frameworkId, moduleId, roots, options.Single("target-platform"), options.Flag("include-aux"), requestOptions, apply,
            progress =>
            {
                var counter = progress.Total > 0 ? $" ({progress.Index}/{progress.Total})" : string.Empty;
                Console.WriteLine($"    [{progress.Phase}] {progress.Message}{counter}");
            });
        Console.WriteLine(F("Watching framework {0}, module {1}, {2} root(s), interval {3:0.#}s, apply={4}. Press Ctrl+C to stop.", "正在监控框架 {0}、模块 {1}，扫描根目录 {2} 个，间隔 {3:0.#} 秒，自动修补={4}。按 Ctrl+C 停止。", frameworkId, moduleId, roots.Count, seconds, apply));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await watch.RunCycleAsync(ct).ConfigureAwait(false);
                Console.WriteLine(F("Watch cycle {0} at {1}: {2} target(s), {3} stable target(s).", "监控周期 {0}（{1}）：发现 {2} 个目标，其中 {3} 个连续两次扫描一致。", result.Cycle, result.CompletedUtc.ToLocalTime().ToString("HH:mm:ss"), result.Targets.Count, result.StableTargets.Count));
                foreach (var target in result.Targets)
                {
                    var marker = result.StableTargets.Any(stable => string.Equals(stable.Target.Locator, target.Target.Locator, StringComparison.OrdinalIgnoreCase)) ? " *" : string.Empty;
                    Console.WriteLine($"  {(target.Eligible ? T("eligible", "可修补") : T("not-eligible", "不可修补")),-10} {StatusTextCli(target.StatusCode),-18} {target.AppVersion,-16} {target.Target.Locator}{marker}");
                }

                if (result.Result is not null)
                {
                    Console.WriteLine(F("Auto-apply: {0} - {1}", "自动修补：{0} - {1}", StatusTextCli(result.Result.Status.ToString()), result.Result.Summary));
                    if (result.RunId is not null)
                    {
                        Console.WriteLine(F("Receipt: {0} (rollback with: patchbay receipts rollback {0} --data \"{1}\")", "收据：{0}（回滚命令：patchbay receipts rollback {0} --data \"{1}\"）", result.RunId, host.DataDirectory));
                    }
                }
                else if (result.StableTargets.Count > 0 && !apply)
                {
                    Console.WriteLine(T("Stable target(s) are ready. Run with --apply to patch after two stable scans.", "已确认稳定目标。使用 --apply 运行时会在连续两次扫描一致后自动修补。"));
                }
                else if (result.Targets.Any(target => target.Eligible) && result.StableTargets.Count == 0)
                {
                    Console.WriteLine(T("Waiting for a second identical scan before patching eligible targets.", "已发现可修补目标，等待下一次哈希一致的扫描以确认稳定。"));
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or FrameworkRejectedException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(T("Watch cycle error: ", "监控周期错误：") + exception.Message);
                if (once)
                {
                    throw;
                }
            }

            if (once)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
        }

        return 0;
    }

    private static int ReceiptsCommand(string[] args)
    {
        if (args.Length < 2)
        {
            throw new CliUsageException(T("receipts requires a subcommand: list, show or rollback.", "receipts 需要子命令：list、show 或 rollback。"));
        }

        switch (args[1])
        {
            case "list":
            {
                var host = CreateHost(Parse(args, 2, [], [], []));
                var receipts = host.GetReceipts();
                if (receipts.Count == 0)
                {
                    Console.WriteLine(T("No receipts recorded in ", "以下目录中还没有收据：") + host.ReceiptsRoot);
                }

                foreach (var receipt in receipts)
                {
                    Console.WriteLine($"{receipt.RunId}  {receipt.FinishedUtc:O}  {StatusTextCli(receipt.Status.ToString()),-14} {receipt.FrameworkId} {receipt.FrameworkVersion} / {receipt.ModuleId}  commits={receipt.FileCommits?.Count ?? 0}");
                }

                return 0;
            }

            case "show":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("receipts show requires a run id.", "receipts show 需要提供运行 ID。"));
                }

                var host = CreateHost(Parse(args, 3, [], [], []));
                var receipt = host.GetReceipt(args[2]) ?? throw new InvalidOperationException(T("Receipt not found: ", "找不到收据：") + args[2]);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(receipt, PatchbayJson.IndentedOptions));
                return 0;
            }

            case "rollback":
            {
                if (args.Length < 3)
                {
                    throw new CliUsageException(T("receipts rollback requires a run id.", "receipts rollback 需要提供运行 ID。"));
                }

                var host = CreateHost(Parse(args, 3, [], [], []));
                var outcome = host.Rollback(args[2]);
                Console.WriteLine(LocalizeRollbackSummary(outcome));
                return 0;
            }

            default:
                throw new CliUsageException(F("Unknown receipts subcommand: {0}", "未知的 receipts 子命令：{0}", args[1]));
        }
    }

    private static string StatusTextCli(string status) => status switch
    {
        "admitted" => T("admitted", "已准入"),
        "rejected-by-framework" => T("rejected-by-framework", "被框架拒绝"),
        "rejected-package" => T("rejected-package", "包校验失败"),
        "admission-mismatch" => T("admission-mismatch", "准入凭条不匹配"),
        "out-of-scope" => T("out-of-scope", "超出框架范围"),
        "incompatible-framework" => T("incompatible-framework", "框架不兼容"),
        "incompatible-platform" => T("incompatible-platform", "架构不兼容"),
        "incompatible" => T("incompatible", "不兼容"),
        "candidate" => T("candidate", "候选"),
        "ready" => T("ready", "就绪"),
        "patched" => T("patched", "已修补"),
        "relocated" => T("relocated", "已重定位"),
        "already-applied" => T("already-applied", "无需重复修补"),
        "needs-review" => T("needs-review", "需审阅"),
        "unsupported" => T("unsupported", "不支持"),
        "beta-candidate" => T("beta-candidate", "测试版候选"),
        "experimental-candidate" => T("experimental-candidate", "实验性候选"),
        "adaptive-candidate" => T("adaptive-candidate", "自适应候选"),
        "ambiguous-profile" => T("ambiguous-profile", "配置冲突"),
        "unreadable" => T("unreadable", "无法读取"),
        "failed" => T("failed", "失败"),
        "cancelled" => T("cancelled", "已取消"),
        "completed" => T("completed", "已完成"),
        "Completed" => T("Completed", "已完成"),
        "AlreadyApplied" => T("AlreadyApplied", "无需重复修补"),
        "NothingToDo" => T("NothingToDo", "无需操作"),
        "Failed" => T("Failed", "失败"),
        "Cancelled" => T("Cancelled", "已取消"),
        _ => status,
    };

    private static string AssuranceTextCli(PlanAssurance assurance) => assurance == PlanAssurance.Exact
        ? T("exact (complete output hash)", "精确（完整输出哈希）")
        : T("structural (runtime unverified)", "结构验证（运行时未验证）");

    private static string RiskTextCli(RiskLevel risk) => risk switch
    {
        RiskLevel.Low => T("low", "低"),
        RiskLevel.Medium => T("medium", "中"),
        _ => T("high", "高"),
    };

    private static string LocalizeRollbackSummary(RollbackOutcome outcome)
    {
        if (!Localizer.IsChinese)
        {
            return outcome.Summary;
        }

        return outcome.RestoredFiles == 0
            ? "该收据没有可由宿主回滚的文件提交记录。"
            : $"已从校验过的原始备份恢复 {outcome.RestoredFiles} 个文件。";
    }

    private static int KeygenCommand(string[] args)
    {
        var options = Parse(args, 1, ["private", "public"], [], []);
        var privatePath = Path.GetFullPath(options.Required("private"));
        var publicPath = Path.GetFullPath(options.Required("public"));
        if (string.Equals(privatePath, publicPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliUsageException(T("Private and public key paths must differ.", "私钥和公钥文件路径不能相同。"));
        }

        if (File.Exists(privatePath) || File.Exists(publicPath))
        {
            throw new IOException(T("Key files already exist; refusing to overwrite.", "密钥文件已存在，拒绝覆盖。"));
        }

        var (privatePem, publicPem) = PackageCrypto.GenerateKeyPair();
        Directory.CreateDirectory(Path.GetDirectoryName(privatePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(publicPath)!);
        File.WriteAllText(privatePath, privatePem, new UTF8Encoding(false));
        File.WriteAllText(publicPath, publicPem, new UTF8Encoding(false));
        Console.WriteLine(T("Created RSA-3072 key pair. Private: ", "已生成 RSA-3072 密钥对。私钥：") + privatePath + T(" Public: ", " 公钥：") + publicPath);
        Console.WriteLine(T("Public key SHA-256 fingerprint: ", "公钥 SHA-256 指纹：") + PackageCrypto.PublicKeyFingerprint(publicPem));
        return 0;
    }

    private static int SignCommand(string[] args)
    {
        var options = Parse(args, 1, ["manifest", "key-id", "private"], [], []);
        var manifestPath = Path.GetFullPath(options.Required("manifest"));
        var keyId = options.Required("key-id");
        var privatePem = File.ReadAllText(options.Required("private"));
        if (keyId.Length > 128 || !keyId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
        {
            throw new CliUsageException(T("--key-id may contain only letters, digits, '.', '_' and '-'.", "--key-id 只能包含字母、数字、'.'、'_' 和 '-'。"));
        }

        FileSafety.RejectLinks(manifestPath);
        var manifestBytes = File.ReadAllBytes(manifestPath);
        var signature = PackageCrypto.Sign(manifestBytes, privatePem);
        var signatureDirectory = Path.Combine(Path.GetDirectoryName(manifestPath)!, "META-INF", "signatures");
        Directory.CreateDirectory(signatureDirectory);
        var signaturePath = Path.Combine(signatureDirectory, keyId + ".sig");
        File.WriteAllBytes(signaturePath, signature);
        Console.WriteLine(F("Signed {0} ({1} bytes) -> {2}", "已签名 {0}（{1} 字节） -> {2}", Path.GetFileName(manifestPath), manifestBytes.Length, signaturePath));
        return 0;
    }

    private static int TrustCommand(string[] args)
    {
        if (args.Length < 2)
        {
            throw new CliUsageException(T("trust requires a subcommand: show, root-add or authorize.", "trust 需要子命令：show、root-add 或 authorize。"));
        }

        switch (args[1])
        {
            case "show":
            {
                var host = CreateHost(Parse(args, 2, [], [], []));
                if (!host.Trust.IsConfigured)
                {
                    Console.WriteLine(T("Trust store is not configured in ", "信任库尚未配置，数据目录：") + host.DataDirectory);
                    return 0;
                }

                Console.WriteLine(T("Trust roots: ", "信任根密钥：") + string.Join(", ", host.Trust.RootKeyIds));
                foreach (var signer in host.Trust.Signers)
                {
                    Console.WriteLine($"  signer {signer.KeyId} publisher={signer.PublisherId} roles={string.Join(',', signer.Roles)} fingerprint={PackageCrypto.PublicKeyFingerprint(signer.PublicKeyPem)[..16]}...");
                }

                return 0;
            }

            case "root-add":
            {
                var options = Parse(args, 2, ["key-id", "public"], [], []);
                var dataDirectory = Path.GetFullPath(options.Single("data") ?? HostOptions.DefaultDataDirectory());
                var publicPem = File.ReadAllText(options.Required("public"));
                TrustStoreAdmin.InstallRootPublicKey(dataDirectory, options.Required("key-id"), publicPem);
                Console.WriteLine(F("Installed root public key '{0}' in {1}. Now authorize signer keys with a root-signed policy.", "已安装根公钥“{0}”，位置：{1}。接下来请用根密钥签名的策略授权发布者密钥。", options.Required("key-id"), dataDirectory));
                return 0;
            }

            case "authorize":
            {
                var options = Parse(args, 2, ["signer-public", "key-id", "publisher-id", "roles", "root-id", "root-private"], [], []);
                var dataDirectory = Path.GetFullPath(options.Single("data") ?? HostOptions.DefaultDataDirectory());
                var keyId = options.Required("key-id");
                var publisherId = options.Required("publisher-id");
                var roles = options.Required("roles").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
                if (roles.Length == 0 || roles.Any(role => !TrustRoles.IsKnownRole(role)))
                {
                    throw new CliUsageException(F("--roles must be a comma-separated list of: {0}, {1}.", "--roles 必须是逗号分隔的角色列表：{0}、{1}。", TrustRoles.FrameworkSigner, TrustRoles.ModuleSigner));
                }

                var signerPublic = File.ReadAllText(options.Required("signer-public"));
                using (var _ = PackageCrypto.ImportPublicKey(signerPublic))
                {
                }

                var existingPolicy = TrustStore.Load(dataDirectory).Policy;
                var signers = existingPolicy?.Signers.Where(signer => !string.Equals(signer.KeyId, keyId, StringComparison.Ordinal)).ToList() ?? [];
                signers.Add(new TrustedSigner(keyId, publisherId, roles, signerPublic));
                signers = signers.OrderBy(signer => signer.KeyId, StringComparer.Ordinal).ToList();
                var policy = new TrustPolicy(1, signers, existingPolicy?.HighRiskThreshold ?? 2);
                TrustStoreAdmin.WriteSignedPolicy(dataDirectory, policy, options.Required("root-id"), File.ReadAllText(options.Required("root-private")));
                var verified = TrustStore.Load(dataDirectory);
                Console.WriteLine(F("Authorized signer '{0}' for [{1}]. Trust policy now lists {2} signer(s).", "已授权签名者“{0}”，角色：[{1}]。信任策略当前共有 {2} 个签名者。", keyId, string.Join(", ", roles), verified.Signers.Count));
                return 0;
            }

            default:
                throw new CliUsageException(F("Unknown trust subcommand: {0}", "未知的 trust 子命令：{0}", args[1]));
        }
    }
}
