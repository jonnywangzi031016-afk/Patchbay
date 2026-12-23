namespace Patchbay.Host.Core;

/// <summary>Stable issue codes shared by host validators, CLI output and tests.</summary>
public static class ProblemCodes
{
    public const string InvalidManifest = "INVALID_MANIFEST";
    public const string UnsupportedEnvelope = "UNSUPPORTED_ENVELOPE";
    public const string MissingField = "MISSING_FIELD";
    public const string InvalidFrameworkId = "INVALID_FRAMEWORK_ID";
    public const string InvalidVersion = "INVALID_VERSION";
    public const string InvalidVersionRange = "INVALID_VERSION_RANGE";
    public const string InvalidPlatform = "INVALID_PLATFORM";
    public const string InvalidTargetPlatform = "INVALID_TARGET_PLATFORM";
    public const string InvalidSection = "INVALID_SECTION";
    public const string InvalidReleaseDate = "INVALID_RELEASE_DATE";
    public const string InvalidModuleId = "INVALID_MODULE_ID";
    public const string InvalidRuntime = "INVALID_RUNTIME";
    public const string InvalidCapabilities = "INVALID_CAPABILITIES";
    public const string InvalidPermission = "INVALID_PERMISSION";
    public const string InvalidTargetKind = "INVALID_TARGET_KIND";
    public const string InvalidPayloadSchema = "INVALID_PAYLOAD_SCHEMA";
    public const string InvalidPackagePath = "INVALID_PACKAGE_PATH";
    public const string InvalidSha256 = "INVALID_SHA256";
    public const string InvalidSize = "INVALID_SIZE";
    public const string InvalidFileList = "INVALID_FILE_LIST";
    public const string InvalidPayloadEntry = "INVALID_PAYLOAD_ENTRY";
    public const string InvalidEvidence = "INVALID_EVIDENCE";
    public const string InvalidLimits = "INVALID_LIMITS";
    public const string EmptyAppScope = "EMPTY_APP_SCOPE";
    public const string InvalidAppScope = "INVALID_APP_SCOPE";
    public const string DuplicateAppScope = "DUPLICATE_APP_SCOPE";
    public const string EmptyModuleApps = "EMPTY_MODULE_APPS";
    public const string InvalidModuleApp = "INVALID_MODULE_APP";
    public const string DuplicateModuleApp = "DUPLICATE_MODULE_APP";
    public const string NoteLanguageNotEnglish = "NOTE_LANGUAGE_NOT_ENGLISH";

    public const string PathManifestMismatch = "PATH_MANIFEST_MISMATCH";
    public const string OutOfFrameworkScope = "OUT_OF_FRAMEWORK_SCOPE";
    public const string IncompatibleFramework = "INCOMPATIBLE_FRAMEWORK";
    public const string InvalidFrameworkVersion = "INVALID_FRAMEWORK_VERSION";
    public const string IncompatibleFrameworkApi = "INCOMPATIBLE_FRAMEWORK_API";
    public const string UnknownPayloadSchema = "UNKNOWN_PAYLOAD_SCHEMA";
    public const string IncompatiblePlatform = "INCOMPATIBLE_PLATFORM";
    public const string IncompatibleTargetKind = "INCOMPATIBLE_TARGET_KIND";
}
