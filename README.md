# Patchbay

Patchbay is an open-source, modular file-patching **host** for Windows. It provides a generic engine and user interface for managing separately distributed frameworks and software modules; it does not contain any application-specific rules, profiles or patching payloads.

This repository contains **only the generic host application**: package management, trust and admission, worker isolation, discovery orchestration, plan review, managed file transactions, receipts, rollback, monitoring, localization, desktop UI, CLI and installer tooling. Framework implementations and module data are not part of this repository or its release assets.

> **Important:** Patchbay is intended strictly for educational, research, interoperability testing and archival purposes. See [DISCLAIMER.md](DISCLAIMER.md) before use.

## Community

Questions, ideas, or just want to hang out? Join the chat:

**[Join the Patchbay Stoat chat](https://stoat.chat/server/01MAGMHJX6D2GN3SXC94XBBATB/channel/01MAGMHJX6SJKBX4XD4JW8YH43)**

## Concepts

- **Host (this software)** — installs and verifies packages, asks a framework to discover/plan/apply changes, and enforces managed transactions, receipts and rollback.
- **Framework** — a separately supplied plugin that implements a capability by talking to the host through the Worker process. No framework is bundled here.
- **Software module** — separately supplied dated data validated and admitted by a framework and classified by software name. No software module is bundled here.

Only import frameworks and software modules from sources you trust. The host's package import dialogs are for user-supplied `.pbfw` / `.pbmd` archives (or legacy manifest folders); this repository neither creates nor distributes those packages.

## Highlights

- Windows x64 desktop shell (`Patchbay.exe`) and CLI (`cli\patchbay.exe`)
- Separate worker process for framework execution
- Strict manifest validation, package hashing and trust policy support
- Multi-select software-module import: choose several `.pbmd` files in one dialog, with independent per-package results and a failure summary without rolling back successful imports
- Per-module application selection preferences
- Managed file transactions with backups, receipts and rollback
- Optional automatic monitoring that requires two identical consecutive scans
- English/Simplified Chinese UI, with persisted language preference
- Safety-conscious installer: creates missing install paths, recognizes verified existing installations for in-place updates, and refuses unrelated non-empty directories without deleting them

## Repository layout

```text
src/Patchbay.Host.Abstractions   host API contracts and DTOs
src/Patchbay.Host.Core           package management, trust, plans, transactions, preferences
src/Patchbay.Host.Worker         isolated framework worker process
src/Patchbay.Host.Cli            command-line interface
src/Patchbay.Host.Desktop        WinForms desktop shell
src/Patchbay.Localization        language selection and bilingual helpers
tests/Patchbay.Host.Tests        host unit and worker end-to-end tests
tools/Patchbay.Installer         per-user installer/uninstaller
tools/Patchbay.Launcher          optional self-extracting launcher
tools/make_icon.py               application icon generator
tools/test-installer-safety.ps1  installer safety regression suite
docs/architecture.md             host architecture overview
```

## Build

Requirements: Windows x64 and the .NET 10 SDK.

```powershell
dotnet build Patchbay.sln -c Release
dotnet run --project tests\Patchbay.Host.Tests -c Release --no-build
```

Or run `.\build.ps1 -Dotnet dotnet`.

See [DEVELOPMENT.md](DEVELOPMENT.md) for release/installer packaging and [how to use.md](<how to use.md>) for end-user instructions.

## License

Original Patchbay host code is licensed under the MIT License in [LICENSE](LICENSE). See [NOTICE.md](NOTICE.md) for attribution notes. No third-party framework, module, profile or payload is distributed in this repository.
