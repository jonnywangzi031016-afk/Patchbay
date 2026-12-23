# Tools

This directory contains generic host development and packaging utilities only. It contains no framework implementation, module data, profile or payload.

## `make_icon.py`

Deterministically generates the multi-resolution Patchbay application icon (`.ico`/`.png`) using Pillow. The icon is embedded in the installer, desktop shell and CLI.

## `test-installer-safety.ps1`

Regression suite for the host installer:

```powershell
.\tools\test-installer-safety.ps1 -SetupExe .\artifacts\Patchbay-Setup-v0.1.0-win-x64.exe
```

It checks that an unrelated non-empty directory is refused byte-for-byte unchanged for both install and uninstall, that missing nested paths with spaces are created, that verified updates preserve unrelated files, and that `--remove-data` deletes only marked host data folders.

## `Patchbay.Installer`

Self-contained single-file WinForms installer/uninstaller with the host release ZIP embedded. `package-installer.ps1` builds it. Installation is allowed only into a new/empty directory or a verified prior Patchbay host folder; updates overwrite only bundled host files; uninstallation removes only manifest-listed host files and never recursively removes arbitrary directories.

## `Patchbay.Launcher` / `package-exe.ps1`

Optional developer self-extracting portable launcher for the host-only release. It embeds no frameworks, modules or default rules.

## Release contents

`publish.ps1` creates a host-only release. It never includes frameworks, modules, profiles, payloads or seed data. Framework and module packages, if any, are separate user-supplied materials and are outside this repository.
