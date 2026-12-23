# Patchbay Host Architecture

## Purpose

Patchbay is a generic file-patching host. It defines the lifecycle, trust boundaries and managed file operations; it contains no application-specific rules or payload data. Capabilities are supplied by separately distributed frameworks and data by separately distributed modules.

```text
Desktop / CLI
      │
      ▼
Patchbay Host Core ── manifests, verification, admission, plans, transactions, receipts, preferences
      │
      ▼ stdio JSON-RPC
Patchbay Worker (isolated process)
      │
      ▼ I*Framework contracts
External framework package (.pbfw/.pbmd archives are user-supplied and not shipped here)
```

## Components

- **Host.Abstractions** — hostApi contracts, DTOs, framework interfaces and manifest models.
- **Host.Core** — package layout and hash verification, trust store, module admission, preferences, worker client, plan/apply orchestration, managed transactions, receipts, rollback and monitoring.
- **Host.Worker** — loads a framework in an isolated process and handles validate/discover/plan/apply requests over newline-delimited JSON-RPC on stdio.
- **Host.Cli / Host.Desktop** — front ends over the same host API; neither embeds framework or module data.
- **Localization** — explicit language selection. English is the default; Chinese is selected through the saved preference or an explicit override.

## Trust and admission

The host validates package layout and file hashes, and can enforce root-signed trust policies and detached signatures. Development mode permits unsigned local packages. A module is usable only after an installed framework validates and admits it; admission is tied to content and framework identity.

## Execution lifecycle

1. Resolve an admitted module for the selected framework/platform.
2. Ask the framework to discover targets and classify each one's state.
3. For eligible targets, ask the framework to produce a plan.
4. Review/confirm the plan.
5. Execute through host-managed file transactions: preserve original backup, create staged copy, ask the framework to edit the staged file and verify output, then atomically replace the target.
6. Persist a receipt describing targets, hashes and backups.
7. Rollback restores verified backups and refuses targets modified after the recorded patch.

Optional monitoring repeats discovery and applies only targets whose content fingerprint is unchanged on two consecutive scans.

## Installer model

The host installer contains only the generic application. It creates missing target paths, recognizes verified existing host installs for in-place updates, and refuses unrelated non-empty directories without deleting them. It never carries frameworks, modules or seed data. User data is kept separately under `%LocalAppData%\Patchbay\data`.
