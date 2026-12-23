# Contributing to Patchbay

Patchbay is a generic patching **host**. Contributions must preserve that boundary: do not add application-specific rules, profiles, payloads, target definitions or patch data to this repository. Those belong in separately supplied framework or module packages.

## Ground rules

- Host code knows nothing about specific applications. Frameworks implement capabilities; modules supply data; both are external packages.
- Keep code, comments and documentation in English. User-facing strings use the localization helpers.
- Preserve exact hash checks, package verification, admission boundaries and managed transaction semantics.
- Installer/uninstaller code must never recursively delete an install folder. Installation accepts only new/empty folders or verified prior Patchbay installations; uninstallation removes only verified entries.
- Never commit private keys, binaries, archives, build outputs or user data.

## Development

Requirements: Windows x64 and .NET 10 SDK.

```powershell
dotnet build Patchbay.sln -c Release
dotnet run --project tests\Patchbay.Host.Tests -c Release --no-build
```

Or `.\build.ps1 -Dotnet dotnet`.

## Pull requests

- Explain the host behavior changed and add/update tests in `tests/Patchbay.Host.Tests`.
- Run `tools/test-installer-safety.ps1 -SetupExe <setup.exe>` for installer changes.
- Confirm release artifacts contain no framework, module, profile or payload data.
- Follow the [DISCLAIMER.md](DISCLAIMER.md) and [DEVELOPMENT.md](DEVELOPMENT.md) guidance.
