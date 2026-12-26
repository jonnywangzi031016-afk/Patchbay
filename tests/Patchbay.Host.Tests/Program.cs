using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Patchbay.Host.Abstractions;
using Patchbay.Host.Core;
using Patchbay.Localization;

namespace Patchbay.Host.Tests;

internal static class Program
{
    private const string ShaA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ShaB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static int passed;
    private static int failed;
    private static readonly string TestRoot = Path.Combine(Path.GetTempPath(), "Patchbay.Host.Tests-" + Guid.NewGuid().ToString("N"));

    public static async Task<int> Main()
    {
        Run("semver: parses valid versions", () =>
        {
            True(SemanticVersion.TryParse("1.0.0", out var v1));
            Equal(1, v1!.Major);
            Equal(0, v1.Minor);
            Equal(0, v1.Patch);
            True(!v1.IsPrerelease);
            True(SemanticVersion.TryParse("2.3.4-beta.1+build.5", out var v2));
            Equal("2.3.4-beta.1+build.5", v2!.ToString());
            True(v2.IsPrerelease);
            Equal("build.5", v2.BuildMetadata);
        });

        Run("semver: rejects malformed versions", () =>
        {
            foreach (var bad in new[] { "", "1.0", "01.2.3", "1.02.3", "1.2.3.4", "v1.2.3", "1.2.3-", "1.2.3+", "1.2.3-01", " 1.2.3" })
            {
                True(!SemanticVersion.TryParse(bad, out _), "should reject: " + bad);
            }
        });

        Run("semver: precedence chain and build metadata", () =>
        {
            var ordered = new[]
            {
                "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2",
                "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0",
            }.Select(SemanticVersion.Parse).ToArray();
            for (var i = 0; i < ordered.Length - 1; i++)
            {
                True(ordered[i].CompareTo(ordered[i + 1]) < 0, $"{ordered[i]} should sort before {ordered[i + 1]}");
            }

            True(SemanticVersion.Parse("1.0.0+build.1").Equals(SemanticVersion.Parse("1.0.0+build.2")));
            True(SemanticVersion.Parse("1.0.0-alpha") != SemanticVersion.Parse("1.0.0"));
        });

        Run("range: comparator AND groups", () =>
        {
            True(SemanticVersionRange.TryParse(">=1.0.0 <2.0.0", out var range, out _));
            True(range!.Satisfies(SemanticVersion.Parse("1.0.0")));
            True(range.Satisfies(SemanticVersion.Parse("1.5.0")));
            True(!range.Satisfies(SemanticVersion.Parse("2.0.0")));
            True(!range.Satisfies(SemanticVersion.Parse("0.9.9")));
            True(SemanticVersionRange.TryParse(">=1.0.0-rc.1 <1.0.0", out var prereleaseRange, out _));
            True(prereleaseRange!.Satisfies(SemanticVersion.Parse("1.0.0-rc.2")));
            True(!prereleaseRange.Satisfies(SemanticVersion.Parse("1.0.0")));
        });

        Run("range: OR alternatives, bare equality and invalid forms", () =>
        {
            True(SemanticVersionRange.TryParse("=1.2.3 || >=2.0.0 <2.1.0", out var range, out _));
            True(range!.Satisfies(SemanticVersion.Parse("1.2.3")));
            True(range.Satisfies(SemanticVersion.Parse("2.0.5")));
            True(!range.Satisfies(SemanticVersion.Parse("1.2.4")));
            True(!range.Satisfies(SemanticVersion.Parse("2.1.0")));
            True(SemanticVersionRange.TryParse("1.2.3", out var exact, out _));
            True(exact!.Satisfies(SemanticVersion.Parse("1.2.3")));
            True(!exact.Satisfies(SemanticVersion.Parse("1.2.4")));
            foreach (var bad in new[] { "", " ", "^1.2.3", "~1.2.3", ">=1.2", ">=1.0.0 ||", "|| >=1.0.0", ">=1.0.0, <2.0.0", "1.0.0 - 2.0.0", ">=1.0.0 <" })
            {
                True(!SemanticVersionRange.TryParse(bad, out _, out _), "should reject range: " + bad);
            }
        });

        Run("naming: software module id is software-yyyyMMdd", () =>
        {
            var date = new DateOnly(2026, 12, 23);
            Equal("sample-20261223", PackagePathRules.BuildModuleId("sample", date));
            Equal("motion-20240229", PackagePathRules.BuildModuleId("motion", new DateOnly(2024, 2, 29)));
            Equal("after-effects-20261223", PackagePathRules.BuildModuleId("after-effects", date));
            Equal("creative-cloud-20261223", PackagePathRules.BuildModuleId("creative-cloud", date));
            True(PackagePathRules.TryParseModuleId("sample-20261223", out var section, out var parsed));
            Equal("sample", section);
            Equal(date, parsed);
            True(PackagePathRules.TryParseModuleId("after-effects-20261223", out var software, out var parsedSoftware));
            Equal("after-effects", software);
            Equal(date, parsedSoftware);
            foreach (var bad in new[] { "photography-20261332", "Photography-20261223", "photography-20260229", "sample-20261223-r1", "photography.20261223", "photography-2026122", "sample-202612230", "photography-00000000", null })
            {
                True(!PackagePathRules.TryParseModuleId(bad, out _, out _), "should reject module id: " + bad);
            }

            True(PackagePathRules.IsValidModuleIdFor("sample-20261223", "sample", date));
            True(PackagePathRules.IsValidModuleIdFor("after-effects-20261223", "after-effects", date));
            True(!PackagePathRules.IsValidModuleIdFor("sample-20261223", "motion", date));
            True(!PackagePathRules.IsValidModuleIdFor("sample-20261224", "sample", date));
        });

        Run("naming: platforms, slugs, payload schema and hashes", () =>
        {
            True(PackagePathRules.IsValidFrameworkPlatform("win-x64"));
            True(PackagePathRules.IsValidFrameworkPlatform("win-arm64"));
            True(!PackagePathRules.IsValidFrameworkPlatform("any"));
            True(PackagePathRules.IsValidTargetPlatform("any"));
            True(!PackagePathRules.IsValidTargetPlatform("linux-x64"));
            True(PackagePathRules.IsValidSection("cloud"));
            True(PackagePathRules.IsValidSection("after-effects"));
            True(PackagePathRules.IsValidSection("creative-cloud"));
            True(!PackagePathRules.IsValidSection("-leading"));
            True(!PackagePathRules.IsValidSection("trailing-"));
            True(!PackagePathRules.IsValidSection("Photography"));
            True(PackagePathRules.IsValidPayloadSchema("example.framework.rule-pack/1"));
            True(!PackagePathRules.IsValidPayloadSchema("example.framework.rule-pack/0"));
            True(!PackagePathRules.IsValidPayloadSchema("profile pack"));
            True(PackagePathRules.IsValidSha256(ShaA));
            True(!PackagePathRules.IsValidSha256(ShaA.ToUpperInvariant()));
            True(!PackagePathRules.IsValidSha256("abc"));
        });

        Run("paths: relative package paths and reserved metadata", () =>
        {
            True(PackagePathRules.IsSafePackageRelativePath("payload/pack.json"));
            True(PackagePathRules.IsSafePackageRelativePath("bin/Example.Framework.dll"));
            foreach (var bad in new[] { "", "/abs", "../escape", "payload/../../x", "payload\\x", "C:/x", "payload//x", "payload/", "payload/x.", "payload/x ", "payload/./x", null })
            {
                True(!PackagePathRules.IsSafePackageRelativePath(bad), "should reject package path: " + bad);
            }

            True(PackagePathRules.IsReservedMetadataPath("framework.json"));
            True(PackagePathRules.IsReservedMetadataPath("META-INF/signatures/key.sig"));
            True(!PackagePathRules.IsReservedMetadataPath("payload/framework.json"));
        });

        Run("remarks: English-only policy", () =>
        {
            True(EnglishRemark.IsEnglish("Only builds listed in apps[].builds are handled."));
            True(EnglishRemark.IsEnglish("Line one.\nLine two."));
            True(!EnglishRemark.IsEnglish(""));
            True(!EnglishRemark.IsEnglish("12345"));
            True(!EnglishRemark.IsEnglish("This contains a Chinese comma："));
            True(!EnglishRemark.IsEnglish("Only builds 已声明"));
            True(!EnglishRemark.IsEnglish("Café"));
        });

        Run("localization: defaults to English regardless of system culture; Chinese requires an explicit override", () =>
        {
            Equal(UiLanguage.English, Localizer.DetectLanguage(null));
            Equal(UiLanguage.English, Localizer.DetectLanguage(""));
            Equal(UiLanguage.English, Localizer.DetectLanguage("en-US"));
            Equal(UiLanguage.English, Localizer.DetectLanguage("de-DE"));
            Equal(UiLanguage.English, Localizer.DetectLanguage("ja-JP"));
            Equal(UiLanguage.English, Localizer.DetectLanguage("en", "zh-CN"));
            Equal(UiLanguage.English, Localizer.DetectLanguage(null, "en"));
            Equal(UiLanguage.ChineseSimplified, Localizer.DetectLanguage("zh-CN"));
            Equal(UiLanguage.ChineseSimplified, Localizer.DetectLanguage("zh-TW"));
            Equal(UiLanguage.ChineseSimplified, Localizer.DetectLanguage("zh-Hans-CN"));
            Equal(UiLanguage.ChineseSimplified, Localizer.DetectLanguage(null, "zh"));
        });

        Run("localization: text and format helpers switch with active language", () =>
        {
            var previous = Localizer.Current;
            try
            {
                Localizer.Configure("zh-CN");
                True(Localizer.IsChinese);
                Equal("刷新", Localizer.T("Refresh", "刷新"));
                Equal("已安装 3 个模块", Localizer.F("Installed {0} module(s)", "已安装 {0} 个模块", 3));
                Localizer.Configure("en-US");
                True(!Localizer.IsChinese);
                Equal("Refresh", Localizer.T("Refresh", "刷新"));
                Equal("Installed 3 module(s)", Localizer.F("Installed {0} module(s)", "已安装 {0} 个模块", 3));
            }
            finally
            {
                Localizer.Configure(previous == UiLanguage.ChineseSimplified ? "zh-CN" : "en-US");
            }
        });

        Run("module app preferences: default all enabled, explicit lists persist including empty", () =>
        {
            var data = Path.Combine(TestRoot, "app-preferences");
            var preferences = new ModuleAppPreferences(data);
            True(preferences.GetEnabledApps("example.framework", "win-x64", "sample-20261223") is null);
            preferences.SetEnabledApps("example.framework", "win-x64", "sample-20261223", ["example.editor", "example.catalog", "example.editor"]);
            var reloaded = new ModuleAppPreferences(data);
            var enabled = reloaded.GetEnabledApps("example.framework", "win-x64", "sample-20261223");
            True(enabled is not null);
            True(enabled!.SetEquals(["example.editor", "example.catalog"]));
            True(File.Exists(reloaded.FilePath));
            var raw = File.ReadAllBytes(reloaded.FilePath);
            File.WriteAllBytes(reloaded.FilePath, [0xEF, 0xBB, 0xBF, .. raw]);
            True(new ModuleAppPreferences(data).GetEnabledApps("example.framework", "win-x64", "sample-20261223")!.SetEquals(["example.editor", "example.catalog"]));
            reloaded.SetEnabledApps("example.framework", "win-x64", "sample-20261223", []);
            var none = new ModuleAppPreferences(data).GetEnabledApps("example.framework", "win-x64", "sample-20261223");
            True(none is not null && none.Count == 0);
        });

        Run("ui preferences: language defaults to English and persists explicit choices", () =>
        {
            var data = Path.Combine(TestRoot, "ui-preferences");
            var preferences = new UiPreferences(data);
            Equal("en", preferences.Language);
            True(!File.Exists(preferences.FilePath));
            preferences.SetLanguage("zh-TW");
            Equal("zh-CN", preferences.Language);
            True(File.Exists(preferences.FilePath));
            Equal("zh-CN", new UiPreferences(data).Language);
            preferences.SetLanguage("en-US");
            Equal("en", preferences.Language);
            Equal("en", new UiPreferences(data).Language);
        });

        Run("data directory: defaults to the per-user LocalAppData Patchbay data folder", () =>
        {
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Patchbay", "data");
            Equal(expected, HostOptions.DefaultDataDirectory());
            True(Path.IsPathRooted(HostOptions.DefaultDataDirectory()));
        });

        Run("fixtures: canonical framework and module manifests validate", () =>
        {
            Equal(0, FrameworkManifestValidator.Validate(ValidFramework()).Count);
            Equal(0, ModuleManifestValidator.Validate(ValidModule()).Count);
        });

        Run("manifest: strict JSON parsing and roundtrip", () =>
        {
            var frameworkBytes = ManifestCodec.WriteToUtf8(ValidFramework());
            var framework = ManifestCodec.ReadFramework(frameworkBytes);
            True(framework.IsValid);
            Equal("example.framework", framework.Value!.Id);
            Equal(10, framework.Value.Scope.Apps.Count);

            var moduleBytes = ManifestCodec.WriteToUtf8(ValidModule());
            var module = ManifestCodec.ReadModule(moduleBytes);
            True(module.IsValid);
            Equal("sample-20261223", module.Value!.Id);
            Equal(PlanAssurance.Exact, module.Value.Evidence!.Plan);
            Equal("observed", module.Value.Evidence.Runtime);

            var json = Encoding.UTF8.GetString(moduleBytes);
            var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(moduleBytes).ToArray();
            True(HasIssue(ManifestCodec.ReadModule(bom).Issues, ProblemCodes.InvalidManifest, "BOM"), "BOM was accepted");
            True(HasIssue(ManifestCodec.ReadModule(Encoding.UTF8.GetBytes(InsertBeforeClosing(json, ",\"unexpected\":true"))).Issues, ProblemCodes.InvalidManifest), "unknown member was accepted");
            True(HasIssue(ManifestCodec.ReadModule(Encoding.UTF8.GetBytes(InsertAfterOpening(json, "/*comment*/"))).Issues, ProblemCodes.InvalidManifest), "comment was accepted");
            True(HasIssue(ManifestCodec.ReadModule(Encoding.UTF8.GetBytes(InsertBeforeClosing(json, ","))).Issues, ProblemCodes.InvalidManifest), "trailing comma was accepted");
            True(HasIssue(ManifestCodec.ReadModule([]).Issues, ProblemCodes.InvalidManifest, "empty"), "empty manifest was accepted");
            var invalidUtf8 = moduleBytes.Concat(new byte[] { 0xC3, 0x28 }).ToArray();
            True(HasIssue(ManifestCodec.ReadModule(invalidUtf8).Issues, ProblemCodes.InvalidManifest), "invalid UTF-8 was accepted");
        });

        Run("framework manifest: scope, notes language and field validation", () =>
        {
            var chineseSummary = ValidFramework() with { Scope = ValidFramework().Scope with { Summary = "示例应用修补" } };
            True(HasIssue(FrameworkManifestValidator.Validate(chineseSummary), ProblemCodes.NoteLanguageNotEnglish));

            var chineseNote = ValidFramework() with { Scope = ValidFramework().Scope with { Notes = ["仅允许英文备注。"] } };
            True(HasIssue(FrameworkManifestValidator.Validate(chineseNote), ProblemCodes.NoteLanguageNotEnglish));

            var displayNameChinese = ValidFramework() with { DisplayName = "创作者的补丁坞" };
            Equal(0, FrameworkManifestValidator.Validate(displayNameChinese).Count);

            var noApps = ValidFramework() with { Scope = ValidFramework().Scope with { Apps = [] } };
            True(HasIssue(FrameworkManifestValidator.Validate(noApps), ProblemCodes.EmptyAppScope));

            var duplicateApps = ValidFramework() with
            {
                Scope = ValidFramework().Scope with
                {
                    Apps = [new("example.editor", "Example Editor"), new("example.editor", "Example Editor again")],
                },
            };
            True(HasIssue(FrameworkManifestValidator.Validate(duplicateApps), ProblemCodes.DuplicateAppScope));

            var wildcardScope = ValidFramework() with
            {
                Scope = ValidFramework().Scope with { Apps = [new("*", "Everything")] },
            };
            True(HasIssue(FrameworkManifestValidator.Validate(wildcardScope), ProblemCodes.InvalidAppScope));

            var wrongEnvelope = ValidFramework() with { Envelope = "patchbay.framework/2" };
            True(HasIssue(FrameworkManifestValidator.Validate(wrongEnvelope), ProblemCodes.UnsupportedEnvelope));

            var badPlatform = ValidFramework() with { Platform = "linux-x64" };
            True(HasIssue(FrameworkManifestValidator.Validate(badPlatform), ProblemCodes.InvalidPlatform));

            var anyTargetPlatform = ValidFramework() with { SupportedTargetPlatforms = ["any"] };
            Equal(0, FrameworkManifestValidator.Validate(anyTargetPlatform).Count);

            var unsupportedAny = ValidFramework() with { SupportedTargetPlatforms = ["win-x64", "linux"] };
            True(HasIssue(FrameworkManifestValidator.Validate(unsupportedAny), ProblemCodes.InvalidTargetPlatform));

            var badRuntime = ValidFramework() with { Runtime = ValidFramework().Runtime with { Assembly = null } };
            True(HasIssue(FrameworkManifestValidator.Validate(badRuntime), ProblemCodes.InvalidRuntime));

            var assemblyNotListed = ValidFramework() with { Files = [new("bin/other.dll", ShaA, 1)] };
            True(HasIssue(FrameworkManifestValidator.Validate(assemblyNotListed), ProblemCodes.InvalidRuntime));

            var reservedFile = ValidFramework() with { Files = ValidFramework().Files.Append(new("META-INF/signatures/k.sig", ShaA, 10)).ToArray() };
            True(HasIssue(FrameworkManifestValidator.Validate(reservedFile), ProblemCodes.InvalidFileList));

            var uppercaseHash = ValidFramework() with { Files = [new("bin/Example.Framework.dll", ShaA.ToUpperInvariant(), 123)] };
            True(HasIssue(FrameworkManifestValidator.Validate(uppercaseHash), ProblemCodes.InvalidSha256));

            var badPermission = ValidFramework() with { Permissions = ["target.read", "root.everything"] };
            True(HasIssue(FrameworkManifestValidator.Validate(badPermission), ProblemCodes.InvalidPermission));

            var duplicatePermission = ValidFramework() with { Permissions = ["target.read", "target.read"] };
            True(HasIssue(FrameworkManifestValidator.Validate(duplicatePermission), ProblemCodes.InvalidPermission));

            var badRollback = ValidFramework() with { Capabilities = new(true, "maybe", false) };
            True(HasIssue(FrameworkManifestValidator.Validate(badRollback), ProblemCodes.InvalidCapabilities));

            var badHostApi = ValidFramework() with { HostApi = ">=1.0" };
            True(HasIssue(FrameworkManifestValidator.Validate(badHostApi), ProblemCodes.InvalidVersionRange));

            var descriptionNonEnglish = ValidFramework() with { Description = "文件补丁框架" };
            True(HasIssue(FrameworkManifestValidator.Validate(descriptionNonEnglish), ProblemCodes.NoteLanguageNotEnglish));
        });

        Run("module manifest: naming, apps, evidence and payload checks", () =>
        {
            var wrongId = ValidModule() with { Id = "sample-20261224" };
            True(HasIssue(ModuleManifestValidator.Validate(wrongId), ProblemCodes.InvalidModuleId));

            var oldStyleId = ValidModule() with { Id = "section.item" };
            True(HasIssue(ModuleManifestValidator.Validate(oldStyleId), ProblemCodes.InvalidModuleId));

            var uppercaseDisplayNameOk = ValidModule() with { DisplayName = "示例板块 · 2026-12-23" };
            Equal(0, ModuleManifestValidator.Validate(uppercaseDisplayNameOk).Count);

            var noApps = ValidModule() with { Apps = [] };
            True(HasIssue(ModuleManifestValidator.Validate(noApps), ProblemCodes.EmptyModuleApps));

            var duplicateApp = ValidModule() with
            {
                Apps =
                [
                    new("example.editor", "Example Editor", ["28.0.0.20"]),
                    new("example.editor", "Example Editor duplicate", ["28.0.1.8"]),
                ],
            };
            True(HasIssue(ModuleManifestValidator.Validate(duplicateApp), ProblemCodes.DuplicateModuleApp));

            var duplicateBuild = ValidModule() with { Apps = [new("example.editor", "Example Editor", ["28.0.0.20", "28.0.0.20"])] };
            True(HasIssue(ModuleManifestValidator.Validate(duplicateBuild), ProblemCodes.InvalidModuleApp));

            var badTargetPlatform = ValidModule() with { TargetPlatform = "win-ia64" };
            True(HasIssue(ModuleManifestValidator.Validate(badTargetPlatform), ProblemCodes.InvalidTargetPlatform));

            var anyTarget = ValidModule() with { TargetPlatform = "any" };
            Equal(0, ModuleManifestValidator.Validate(anyTarget).Count);

            var badRuntime = ValidModule() with { Evidence = new EvidenceClaim(PlanAssurance.Exact, "guaranteed") };
            True(HasIssue(ModuleManifestValidator.Validate(badRuntime), ProblemCodes.InvalidEvidence));

            var chineseObservation = ValidModule() with
            {
                Evidence = new EvidenceClaim(PlanAssurance.Exact, "observed", [new RuntimeObservation("28.0.1.8", "启动成功")]),
            };
            True(HasIssue(ModuleManifestValidator.Validate(chineseObservation), ProblemCodes.NoteLanguageNotEnglish));

            var englishObservation = ValidModule() with
            {
                Evidence = new EvidenceClaim(PlanAssurance.Exact, "observed", [new RuntimeObservation("28.0.1.8", "Launched and edited a fixture document.")]),
            };
            Equal(0, ModuleManifestValidator.Validate(englishObservation).Count);

            var payloadMissing = ValidModule() with { Payload = new ModulePayload("payload/missing.json") };
            True(HasIssue(ModuleManifestValidator.Validate(payloadMissing), ProblemCodes.InvalidPayloadEntry));

            var traversalPayload = ValidModule() with { Payload = new ModulePayload("../pack.json") };
            True(HasIssue(ModuleManifestValidator.Validate(traversalPayload), ProblemCodes.InvalidPayloadEntry));

            var wrongEnvelope = ValidModule() with { Envelope = "patchbay.module/2" };
            True(HasIssue(ModuleManifestValidator.Validate(wrongEnvelope), ProblemCodes.UnsupportedEnvelope));

            var badSchema = ValidModule() with { Requires = new ModuleRequirements(new("example.framework", ">=1.0.0 <2.0.0"), "profile pack") };
            True(HasIssue(ModuleManifestValidator.Validate(badSchema), ProblemCodes.InvalidPayloadSchema));

            var badRequirementRange = ValidModule() with { Requires = new ModuleRequirements(new("example.framework", "^1.0.0"), "example.framework.rule-pack/1") };
            True(HasIssue(ModuleManifestValidator.Validate(badRequirementRange), ProblemCodes.InvalidVersionRange));
        });

        Run("binding B2: valid module binds to framework", () =>
        {
            Equal(0, FrameworkModuleBinder.Check(ValidFramework(), ValidModule()).Count);
            var x86 = ValidModule() with { TargetPlatform = "win-x86" };
            Equal(0, FrameworkModuleBinder.Check(ValidFramework(), x86).Count);
        });

        Run("binding B2: out-of-scope apps are rejected", () =>
        {
            var module = ValidModule() with
            {
                Apps =
                [
                    new("example.editor", "Example Editor", ["28.0.0.20"]),
                    new("other.tool", "Blender", ["4.5.0"]),
                    new("example.library", "Example Library", ["16.0.1.1"]),
                    new("unknown.tool", "Not declared", ["1.0.0"]),
                ],
            };
            var issues = FrameworkModuleBinder.Check(ValidFramework(), module);
            Equal(2, issues.Count(i => i.Code == ProblemCodes.OutOfFrameworkScope));
            True(issues.Any(i => i.Code == ProblemCodes.OutOfFrameworkScope && i.Message.Contains("other.tool", StringComparison.Ordinal)));
            True(issues.Any(i => i.Code == ProblemCodes.OutOfFrameworkScope && i.Message.Contains("unknown.tool", StringComparison.Ordinal)));
        });

        Run("binding B2: framework, API, schema, platform and target-kind mismatches", () =>
        {
            var framework = ValidFramework();
            True(HasIssue(FrameworkModuleBinder.Check(framework, ValidModule() with { Requires = new(new("memory.inject", ">=1.0.0 <2.0.0"), "example.framework.rule-pack/1") }), ProblemCodes.IncompatibleFramework));

            True(HasIssue(FrameworkModuleBinder.Check(framework, ValidModule() with { Requires = new(new("example.framework", ">=2.0.0 <3.0.0"), "example.framework.rule-pack/1") }), ProblemCodes.IncompatibleFrameworkApi));

            True(HasIssue(FrameworkModuleBinder.Check(framework, ValidModule() with { Requires = new(new("example.framework", ">=1.0.0 <2.0.0"), "example.framework.rule-pack/2") }), ProblemCodes.UnknownPayloadSchema));

            True(HasIssue(FrameworkModuleBinder.Check(framework, ValidModule() with { TargetPlatform = "win-arm64" }), ProblemCodes.IncompatiblePlatform));

            True(HasIssue(FrameworkModuleBinder.Check(framework, ValidModule() with { TargetKinds = ["file.pe", "process"] }), ProblemCodes.IncompatibleTargetKind));

            True(HasIssue(FrameworkModuleBinder.Check(framework, null), ProblemCodes.InvalidManifest));
        });

        Run("binding B2: pre-release framework version satisfies its declared range", () =>
        {
            var framework = ValidFramework() with { Version = "1.1.0-beta.2", HostApi = ">=1.0.0 <2.0.0" };
            var module = ValidModule() with { Requires = new(new("example.framework", ">=1.1.0-beta.1 <2.0.0"), "example.framework.rule-pack/1") };
            Equal(0, FrameworkModuleBinder.Check(framework, module).Count);
        });

        Run("layout B1: framework directory must encode id, platform and version", () =>
        {
            var frameworksRoot = Path.Combine(TestRoot, "layout-frameworks");
            var manifest = ValidFramework();
            var good = Path.Combine(frameworksRoot, "example.framework", "win-x64", "1.0.0");
            Equal(0, PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, good, manifest).Count);

            var wrongPlatform = Path.Combine(frameworksRoot, "example.framework", "win-arm64", "1.0.0");
            True(HasIssue(PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, wrongPlatform, manifest), ProblemCodes.PathManifestMismatch));

            var wrongId = Path.Combine(frameworksRoot, "memory.inject", "win-x64", "1.0.0");
            True(HasIssue(PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, wrongId, manifest), ProblemCodes.PathManifestMismatch));

            var wrongVersion = Path.Combine(frameworksRoot, "example.framework", "win-x64", "1.0.1");
            True(HasIssue(PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, wrongVersion, manifest), ProblemCodes.PathManifestMismatch));

            var extraSegment = Path.Combine(good, "nested");
            True(HasIssue(PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, extraSegment, manifest), ProblemCodes.PathManifestMismatch));

            var outside = Path.Combine(TestRoot, "elsewhere", "example.framework", "win-x64", "1.0.0");
            True(HasIssue(PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, outside, manifest), ProblemCodes.PathManifestMismatch));
        });

        Run("layout B1: modules must sit in their framework namespace and architecture directory", () =>
        {
            var modulesRoot = Path.Combine(TestRoot, "layout-modules");
            var manifest = ValidModule();
            var good = Path.Combine(modulesRoot, "example.framework", "win-x64", "sample-20261223");
            Equal(0, PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, good, manifest).Count);

            var otherFramework = Path.Combine(modulesRoot, "memory.inject", "win-x64", "sample-20261223");
            True(HasIssue(PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, otherFramework, manifest), ProblemCodes.PathManifestMismatch));

            var wrongArch = Path.Combine(modulesRoot, "example.framework", "win-x86", "sample-20261223");
            True(HasIssue(PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, wrongArch, manifest), ProblemCodes.PathManifestMismatch));

            var wrongName = Path.Combine(modulesRoot, "example.framework", "win-x64", "sample-20261224");
            True(HasIssue(PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, wrongName, manifest), ProblemCodes.PathManifestMismatch));

            var legacyLayout = Path.Combine(modulesRoot, "example.framework", "win-x64", "sample-20261223", "28.1.0");
            True(HasIssue(PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, legacyLayout, manifest), ProblemCodes.PathManifestMismatch));

            var outside = Path.Combine(TestRoot, "elsewhere", "example.framework", "win-x64", "sample-20261223");
            True(HasIssue(PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, outside, manifest), ProblemCodes.PathManifestMismatch));
        });

        await RunAsync("trust store: root-signed policy, wrong role and tampered policy", async () =>
        {
            var data = Path.Combine(TestRoot, "trust-store");
            var root = PackageCrypto.GenerateKeyPair();
            var frameworkKey = PackageCrypto.GenerateKeyPair();
            var moduleKey = PackageCrypto.GenerateKeyPair();
            var policy = new TrustPolicy(1, [
                new TrustedSigner("fw-signer", "example-core", [TrustRoles.FrameworkSigner], frameworkKey.PublicPem),
                new TrustedSigner("mod-signer", "patchbay-community", [TrustRoles.ModuleSigner], moduleKey.PublicPem),
            ]);
            TrustStoreAdmin.InstallRootPublicKey(data, "test-root", root.PublicPem);
            TrustStoreAdmin.WriteSignedPolicy(data, policy, "test-root", root.PrivatePem);
            var trust = TrustStore.Load(data);
            True(trust.IsConfigured);
            True(trust.IsAuthorized("fw-signer", TrustRoles.FrameworkSigner));
            True(!trust.IsAuthorized("fw-signer", TrustRoles.ModuleSigner));
            True(trust.IsAuthorized("mod-signer", TrustRoles.ModuleSigner));

            var manifest = ValidFramework();
            var signed = PackageCrypto.Sign(ManifestCodec.WriteToUtf8(manifest), frameworkKey.PrivatePem);
            var wrong = PackageCrypto.Sign(ManifestCodec.WriteToUtf8(manifest), moduleKey.PrivatePem);
            True(PackageCrypto.Verify(ManifestCodec.WriteToUtf8(manifest), signed, frameworkKey.PublicPem));
            True(!PackageCrypto.Verify(ManifestCodec.WriteToUtf8(manifest), wrong, frameworkKey.PublicPem));
            await Task.CompletedTask;

            var policyPath = TrustStore.PolicyPath(data);
            var original = File.ReadAllBytes(policyPath);
            File.WriteAllBytes(policyPath, original.Concat(new byte[] { 0x20 }).ToArray());
            var caught = false;
            try
            {
                TrustStore.Load(data);
            }
            catch (TrustStoreException)
            {
                caught = true;
            }

            True(caught, "tampered trust policy must be rejected");
            File.WriteAllBytes(policyPath, original);
            True(TrustStore.Load(data).IsConfigured);
        });

        await RunAsync("file transactions: backup, atomic commit, rollback, refusal after target changed, recovery classification", async () =>
        {
            var dir = Path.Combine(TestRoot, "transactions");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "payload.bin");
            byte[] original = [0x10, 0x20, 0x30, 0x40, 0x50];
            byte[] patched = [0x10, 0x99, 0x30, 0x40, 0x50];
            File.WriteAllBytes(target, original);
            var stage = await FileTransactions.StageAsync(target);
            Equal(PackageCrypto.Sha256Hex(original), stage.OriginalSha256);
            using (var stream = stage.OpenStaged())
            {
                stream.Position = 1;
                stream.WriteByte(0x99);
                stream.Flush(true);
            }

            var receipt = await stage.CommitAsync(CancellationToken.None);
            await stage.DisposeAsync();
            True(File.ReadAllBytes(target).SequenceEqual(patched));
            True(File.ReadAllBytes(receipt.BackupPath).SequenceEqual(original));
            Equal("Committed", FileTransactions.ReadJournal(FileTransactions.JournalPath(target)).State);

            FileTransactions.Rollback(receipt);
            True(File.ReadAllBytes(target).SequenceEqual(original));
            var refused = Catch<IOException>(() => FileTransactions.Rollback(receipt));
            True(refused.Message.Contains("changed", StringComparison.OrdinalIgnoreCase));
            True(File.ReadAllBytes(target).SequenceEqual(original));

            // Recovery classifies a prepared journal from actual target bytes.
            var beforeHash = PackageCrypto.Sha256Hex(original);
            var afterHash = PackageCrypto.Sha256Hex(patched);
            var journalPath = FileTransactions.JournalPath(target);
            var prepared = new HostTransactionJournal(target, beforeHash, afterHash, receipt.BackupPath, "Prepared", DateTimeOffset.UtcNow);
            FileSafety.WriteAtomic(journalPath, JsonSerializer.SerializeToUtf8Bytes(prepared, PatchbayJson.IndentedOptions));
            Equal("Aborted", FileTransactions.Recover(target));
            File.WriteAllBytes(target, patched);
            var preparedAfter = prepared with { State = "Prepared", UpdatedUtc = DateTimeOffset.UtcNow };
            FileSafety.WriteAtomic(journalPath, JsonSerializer.SerializeToUtf8Bytes(preparedAfter, PatchbayJson.IndentedOptions));
            Equal("Committed", FileTransactions.Recover(target));
        });

        try
        {
            if (Directory.Exists(TestRoot))
            {
                Directory.Delete(TestRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover fixture directory under the user temp folder is harmless.
        }

        Console.WriteLine($"Passed={passed} Failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static async Task RunAsync(string name, Func<Task> body)
    {
        try
        {
            await body();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception exception)
        {
            failed++;
            Console.WriteLine("FAIL " + name + ": " + exception.Message);
        }
    }

    private static T Catch<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T exception)
        {
            return exception;
        }

        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Patchbay.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Patchbay.sln was not found above " + AppContext.BaseDirectory);
    }

    private static FrameworkManifest ValidFramework()
    {
        var files = new List<PackageFile>
        {
            new("bin/Example.Framework.dll", ShaA, 123),
            new("bin/Example.Framework.deps.json", ShaA, 45),
        };
        return new FrameworkManifest(
            Envelope: HostApi.FrameworkEnvelopeV1,
            Id: "example.framework",
            DisplayName: "Example Framework",
            Description: "Deterministic on-disk byte and text patching with original backups and full-output verification.",
            Version: "1.0.0",
            Publisher: new PublisherInfo("example-core", "Example Team"),
            HostApi: ">=1.0.0 <2.0.0",
            Scope: new FrameworkScope(
                "File patching for Generic fixture targets.",
                [
                    new AppScope("example.editor", "Example Editor"),
                    new AppScope("example.catalog", "Example Catalog"),
                    new AppScope("example.library", "Example Library"),
                    new AppScope("example.motion", "Example Motion"),
                    new AppScope("example.video-editor", "Example Video Editor"),
                    new AppScope("example.encoder", "Example Encoder"),
                    new AppScope("example.vector", "Example Vector Editor"),
                    new AppScope("example.layout", "Example Layout Editor"),
                    new AppScope("example.document", "Example Document Tool"),
                    new AppScope("example.cloud", "Example Cloud Components"),
                ],
                ["Only fixture builds covered by declared hashes/rules are handled."]),
            Runtime: new FrameworkRuntime(HostApi.DotNetRuntimeKind, "net10.0", "bin/Example.Framework.dll", "Example.Framework.EntryPoint"),
            Platform: "win-x64",
            SupportedTargetPlatforms: ["win-x64", "win-x86"],
            TargetKinds: ["file.pe", "file.text"],
            ModulePayloadSchemas: ["example.framework.rule-pack/1"],
            Permissions: ["target.read", "target.modify"],
            Capabilities: new FrameworkCapabilities(true, "host", false),
            Limits: new FrameworkLimits(2147483648, 67108864),
            Files: files);
    }

    private static ModuleManifest ValidModule() => new(
        Envelope: HostApi.ModuleEnvelopeV1,
        Id: "sample-20261223",
        Section: "sample",
        ReleaseDate: new DateOnly(2026, 12, 23),
        DisplayName: "Sample Section · 2026-12-23",
        Publisher: new PublisherInfo("sample-team", "Sample Module Team"),
        Requires: new ModuleRequirements(new FrameworkRequirement("example.framework", ">=1.0.0 <2.0.0"), "example.framework.rule-pack/1"),
        TargetKinds: ["file.pe", "file.text"],
        TargetPlatform: "win-x64",
        Apps:
        [
            new ModuleApp("example.editor", "Example Editor", ["27.11.0.26", "28.0.0.20", "28.0.1.8", "28.1.0.12"]),
            new ModuleApp("example.library", "Example Library", ["16.0.0.13", "16.0.1.1"]),
        ],
        Evidence: new EvidenceClaim(PlanAssurance.Exact, "observed", [new RuntimeObservation("28.0.1.8", "Launched and edited a fixture document.")]),
        Payload: new ModulePayload("payload/pack.json"),
        Files: [new PackageFile("payload/pack.json", ShaB, 45678)],
        CreatedUtc: new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero));

    private static string InsertBeforeClosing(string json, string insertion)
    {
        var index = json.LastIndexOf('}');
        return json[..index] + insertion + json[index..];
    }

    private static string InsertAfterOpening(string json, string insertion)
    {
        var index = json.IndexOf('{');
        return json[..(index + 1)] + insertion + json[(index + 1)..];
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception exception)
        {
            failed++;
            Console.WriteLine("FAIL " + name + ": " + exception.Message);
        }
    }

    private static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message ?? "Expected true.");
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
        }
    }

    private static bool HasIssue(IEnumerable<ValidationIssue> issues, string code, string? messagePart = null) =>
        issues.Any(issue => issue.Code == code && (messagePart is null || issue.Message.Contains(messagePart, StringComparison.OrdinalIgnoreCase)));
}
