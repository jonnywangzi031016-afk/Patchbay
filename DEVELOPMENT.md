# Patchbay Development Guide

This repository contains only the generic Patchbay host. Keep application-specific logic, rules and payloads out of this codebase: they belong in separately distributed framework/module packages.

## Requirements and build

- Windows x64
- .NET 10 SDK

```powershell
dotnet build Patchbay.sln -c Release
dotnet run --project tests\Patchbay.Host.Tests -c Release --no-build
```

`.\build.ps1 -Dotnet dotnet` runs both. `TreatWarningsAsErrors` is enabled in `Directory.Build.props`.

## Projects

- `src/Patchbay.Host.Abstractions` — host API contracts, manifests and exceptions.
- `src/Patchbay.Host.Core` — package layout/verification, trust store, module admission/preferences, worker client, managed file transactions, receipts and monitor service.
- `src/Patchbay.Host.Worker` — loads a framework in a separate process using `AssemblyLoadContext` and newline-delimited JSON-RPC over stdio.
- `src/Patchbay.Host.Cli` — command line front end.
- `src/Patchbay.Host.Desktop` — WinForms front end with scan/patch/receipts/management dialogs.
- `src/Patchbay.Localization` — app language selection (English default; Simplified Chinese selectable or via `--lang`).
- `tools/Patchbay.Launcher` — optional portable launcher.
- `tools/Patchbay.Installer` — installer/uninstaller with safety checks.

## Host safety invariants

- Do not add application-specific patching rules, profiles or payloads to this repository.
- Host code operates on opaque framework/module packages through contracts and manifests.
- File replacement goes through `IHostSession.Files` / `FileTransactions` with backup, staging, verification and receipts.
- Installer and uninstaller must never recursively delete an install directory. Installation only writes to a new/empty folder or an existing verified Patchbay host folder; uninstallation removes only verified entries and preserves unknown files.
- Run `tools/test-installer-safety.ps1 -SetupExe <setup.exe>` after any installer change.

## Packaging

```powershell
# Build, test and create a host-only release ZIP under artifacts/
.\publish.ps1 -Dotnet dotnet

# Build the self-contained setup EXE from the host-only release ZIP
.\package-installer.ps1 -Dotnet dotnet
```

Host releases contain the top-level `Patchbay.exe`, CLI, worker, docs and installer. They never include frameworks, modules, profiles or seed data.

The installer is self-contained single-file WinForms. It defaults to per-user install under `%LocalAppData%\Programs\Patchbay`; data lives under `%LocalAppData%\Patchbay\data`. Silent switches: `--silent`, `--uninstall`, `--install-dir`, `--data-dir`, `--no-shortcuts`, `--no-registry`, `--no-launch`, `--remove-data`.

## Trust model

The host supports root-signed trust policies and detached package signatures. Development mode (`--allow-unsigned-dev`) is available for locally supplied packages; the desktop checkbox defaults to checked so users can import their own local packages, and can be unchecked.

## Contribution rules

- Keep code and comments in English. User-facing UI text should use the localization helpers.
- Add a host test for behavioral changes; avoid adding any external target definitions or patch data.
- Do not commit build outputs, binaries, archives or signing private keys.
- See [CONTRIBUTING.md](CONTRIBUTING.md) and [DISCLAIMER.md](DISCLAIMER.md).
