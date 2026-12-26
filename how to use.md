# How to Use Patchbay

Patchbay is a generic Windows host for separately distributed frameworks and software modules. Software modules are classified by software name. This repository and its installer contain **no frameworks, software modules, rules or payloads**. Import only packages from sources you trust.

See [README.md](README.md) for concepts and [DISCLAIMER.md](DISCLAIMER.md) for legal terms.

## 1. Install or update Patchbay

1. Run `Patchbay-Setup-v0.2.0-win-x64.exe` and approve the Windows UAC prompt.
2. Choose the install folder. The default is `%LocalAppData%\Programs\Patchbay`; you may enter a new path such as `D:\test software\patchbay` and missing folders will be created.
3. If a previous Patchbay installation is registered, the wizard selects it and shows that it will be updated in place. Unrelated non-empty folders are refused without deleting anything.
4. User data is kept separately at `%LocalAppData%\Patchbay\data` and is preserved across updates.
5. Leave **Create a desktop shortcut** checked if desired, click **Install**, then finish or launch Patchbay.

The installed application root contains the main `Patchbay.exe`, its runtime files, `cli\patchbay.exe`, `worker\`, docs and `Uninstall.exe`. It contains no framework or module folders.

Launching Patchbay may show a UAC prompt because replacing protected application files may require administrator rights.

## 2. First run

- English is the default UI language. Change it in **Manage... → Language** (`English` / `简体中文`); the choice persists in `%LocalAppData%\Patchbay\data\preferences\ui.json`.
- **Allow unsigned dev packages** is checked by default so locally supplied development packages can be imported. Uncheck it if you only want packages satisfying your trust policy.
- A fresh data folder has no frameworks or software modules until you import them.

## 3. Import packages

Obtain framework/module packages from a trusted source. Standard packages are single files:

- framework package: `.pbfw`
- module package: `.pbmd`

Legacy `framework.json` / `module.json` folders are also accepted, generic `.zip` archives may be selected, and packages must be valid for the installed host API/platform.

### Framework

1. Open **Manage... → Frameworks → Add Framework...**.
2. Select a `.pbfw` file (or legacy framework manifest).
3. The framework list shows trust status, version, platform and installed location.

### Software Modules

1. Open **Manage... → Software Modules** and select the installed framework in the **Framework:** dropdown.
2. Click **Add Software Modules...** and select one or more `.pbmd` files in the same file dialog (use Ctrl/Shift-click or Ctrl+A). Each dated software module is classified by software name (for example `photoshop-20261223` or `after-effects-20261223`).
3. The selected packages are imported independently. If one package is invalid, the remaining valid selections are still installed and the failed file is listed in a summary; earlier successes are not rolled back.
4. A framework-validated software module is shown as **admitted**. Software modules are not supplied by the framework package; any that appear immediately were already installed in `%LocalAppData%\Patchbay\data\modules`.
5. For a selected module, tick the applications that should be affected. Unchecked applications are ignored by scanning, patching and monitoring. Preferences are saved in `...\preferences\module-apps.json`.
6. Close the dialog and click **Refresh** if needed.

Remove old packages in the same dialog with **Remove Selected Software Module** / **Remove Selected Framework**.

The main window is reserved for scan results. Installed modules, platforms, supported software and versions are shown in **Manage... → Software Modules**.

## 4. Scan and review

1. In **Folder path**, type or choose the target application folder to scan. Multiple roots can be separated with `;`.
2. Click **Scan**. Discovery runs across all admitted software modules of all installed frameworks; no selection is needed.
3. **Scan results** shows status, software/target name, version, owning module and path.
   - Eligible targets are checked and shown in green.
   - Already-patched targets are normally grey.
   - Targets needing review/opt-in are shown in orange.

Optional scan settings:

- **Allow experimental profiles** — include profiles explicitly marked experimental.
- **Allow structural anchor relocation** — allow a framework's guarded structural relocation path for unknown builds; runtime compatibility is not guaranteed by the host.

## 5. Apply changes

1. Uncheck any result you do not want changed.
2. Click **Patch Checked**. Patchbay plans checked targets grouped by module and shows a confirmation summary (assurance, risk, steps).
3. Choose **Yes** to apply or **No** to cancel without changes.
4. The host stages changes, verifies output, atomically replaces files and saves a receipt. Progress and receipt ID appear in the log.

Close target applications before patching; open programs may lock files.

## 6. Monitoring

Check **Monitor & auto-patch (2 stable scans)** to scan every 15 seconds across all admitted software modules. A target is applied automatically only after its content fingerprint is unchanged on two consecutive scans. Each auto-patch creates a receipt and triggers a rescan. Failed/cancelled applies reset stability tracking. Uncheck to stop.

## 7. Receipts and rollback

Open **Receipts & Rollback...**, select a run and click **Rollback Selected**. Original files are restored from host-managed backups. Rollback refuses targets changed after the recorded patch. Receipts live in `%LocalAppData%\Patchbay\data\receipts`; backups are kept in host-managed `.host-backups` folders.

## 8. Command line

The installed CLI is `<Install folder>\cli\patchbay.exe`. Data defaults to `%LocalAppData%\Patchbay\data`; use `--data <dir>` consistently for a different data folder. Language defaults to English; `--lang zh-CN` selects Chinese.

```powershell
$cli = "$env:LocalAppData\Programs\Patchbay\cli\patchbay.exe"
& $cli --help

# Install a trusted framework or module package (unsigned development packages need the flag)
& $cli framework install "C:\path\to\package.pbfw" --allow-unsigned-dev
& $cli module install "C:\path\to\package.pbmd" --allow-unsigned-dev

# Inspect installed packages
& $cli framework list --allow-unsigned-dev
& $cli module list --framework <framework-id> --allow-unsigned-dev

# Discover / plan / apply / receipts
& $cli discover --framework <framework-id> --module <module-id> --root "C:\TargetFolder" --allow-unsigned-dev
& $cli plan --framework <framework-id> --module <module-id> --target "C:\TargetFolder\file.bin" --allow-unsigned-dev
& $cli run --framework <framework-id> --module <module-id> --target "C:\TargetFolder\file.bin" --yes --allow-unsigned-dev
& $cli receipts list --allow-unsigned-dev
& $cli receipts rollback <run-id> --allow-unsigned-dev
```

## 9. Data locations

| Purpose | Location |
|---|---|
| Installed host | `%LocalAppData%\Programs\Patchbay` by default, or chosen install folder |
| Installed frameworks/modules | `%LocalAppData%\Patchbay\data\frameworks`, `...\modules` |
| Admissions | `...\data\admissions` |
| Receipts | `...\data\receipts` |
| Preferences | `...\data\preferences\module-apps.json`, `ui.json` |
| Trust configuration | `...\data\trust` (when signed packages are used) |

The installer never seeds framework/module data. Do not place user data inside the installation folder.

## 10. Uninstall

Use **Settings → Apps** or `<Install folder>\Uninstall.exe`. The uninstaller removes only known host entries, preserves unrelated files in the install folder, and removes shortcuts. User data at `%LocalAppData%\Patchbay\data` is preserved unless you explicitly use `--remove-data` on a folder carrying the `.patchbay-data` ownership marker:

```powershell
& "$env:LocalAppData\Programs\Patchbay\Uninstall.exe" --uninstall --remove-data
```

## 11. Troubleshooting

- **Installer refuses a folder:** it only accepts a new/empty folder or a verified prior Patchbay installation. Unrelated folders are left untouched.
- **Update reports a file in use:** the installer requests elevation and closes Patchbay processes running from the target install folder before copying. Close any remaining target applications/workers and retry.
- **Import filters look outdated:** launch the top-level `Patchbay.exe` from the current installation, not an old copy.
- **Module not admitted:** verify the framework is installed, the package matches the framework/platform/API, and enable unsigned development packages only for packages you trust.
- **A module appears without importing:** it was already present in `%LocalAppData%\Patchbay\data\modules`; remove it and reimport only what you need.
- **Rollback refused:** the target changed since patching; review the receipt and target state instead of bypassing verification.

Back up important files before any patching. Use only on software and devices you own or are authorized to modify.
