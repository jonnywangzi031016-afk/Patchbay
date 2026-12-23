param(
    [Parameter(Mandatory = $true)]
    [string]$SetupExe
)

$ErrorActionPreference = 'Stop'
$setup = (Resolve-Path -LiteralPath $SetupExe).Path
$root = Join-Path $env:TEMP ("PatchbayInstallerSafety-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERT FAILED: $Message" }
    Write-Output "PASS: $Message"
}

function Get-TreeFingerprint([string]$Directory) {
    if (-not (Test-Path -LiteralPath $Directory)) { return '<absent>' }
    $items = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($Directory.Length + 1)
        if ($_.PSIsContainer) { "D:$relative" }
        else { "F:$relative=$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" }
    })
    return ($items -join '|')
}

function Invoke-Setup([string[]]$Arguments) {
    $quoted = @($Arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    })
    $process = Start-Process -FilePath $setup -ArgumentList $quoted -PassThru -Wait -WindowStyle Hidden
    return $process.ExitCode
}

try {
    $victim = Join-Path $root 'UnrelatedExistingFolder'
    $nested = Join-Path $victim 'Nested'
    New-Item -ItemType Directory -Force -Path $nested | Out-Null
    Set-Content -LiteralPath (Join-Path $victim 'important.txt') -Value 'do not delete' -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $nested 'data.json') -Value '{"keep":true}' -Encoding UTF8
    $victimBefore = Get-TreeFingerprint $victim

    $blockedData = Join-Path $root 'BlockedData'
    $exit = Invoke-Setup @('--silent', '--install-dir', $victim, '--data-dir', $blockedData, '--no-shortcuts', '--no-registry', '--no-launch')
    Assert-True ($exit -ne 0) 'installer refuses a non-empty unrelated folder with a non-zero exit code'
    Assert-True ((Get-TreeFingerprint $victim) -eq $victimBefore) 'sentinel folder contents are byte-for-byte unchanged after refused install'
    Assert-True (-not (Test-Path -LiteralPath $blockedData)) 'refused install does not create/modify the data folder'

    $exit = Invoke-Setup @('--uninstall', '--silent', '--install-dir', $victim, '--data-dir', $blockedData, '--no-registry')
    Assert-True ($exit -ne 0) 'uninstaller refuses a non-verified folder with a non-zero exit code'
    Assert-True ((Get-TreeFingerprint $victim) -eq $victimBefore) 'sentinel folder contents are unchanged after refused uninstall'

    # Deliberately use a not-yet-existing folder whose parent does not exist and whose name contains a space.
    $app = Join-Path $root 'test software'
    $data = Join-Path $root 'PatchbayData'
    $startMenu = Join-Path $root 'StartMenu'
    $desktop = Join-Path $root 'Desktop'
    $exit = Invoke-Setup @('--silent', '--install-dir', $app, '--data-dir', $data, '--start-menu-dir', $startMenu, '--desktop-dir', $desktop, '--no-registry', '--no-launch')
    Assert-True ($exit -eq 0) 'fresh install automatically creates a missing nested folder with spaces in its name'
    Assert-True (Test-Path -LiteralPath (Join-Path $app 'Patchbay.exe')) 'top-level Patchbay.exe exists in the install folder'
    Assert-True (Test-Path -LiteralPath (Join-Path $app 'Patchbay.Desktop.dll')) 'desktop runtime assembly exists beside Patchbay.exe'
    Assert-True (Test-Path -LiteralPath (Join-Path $app 'Uninstall.exe')) 'installed uninstaller exists'
    Assert-True (Test-Path -LiteralPath (Join-Path $app 'release-manifest.json')) 'installed host release manifest exists'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $app 'frameworks')) -and -not (Test-Path -LiteralPath (Join-Path $app 'modules'))) 'host install contains no frameworks or modules'
    $installInfo = Get-Content -Raw -Encoding UTF8 (Join-Path $app '.install.json') | ConvertFrom-Json
    Assert-True ($installInfo.product -eq 'Patchbay') 'install marker identifies the directory as Patchbay'
    Assert-True ((Test-Path -LiteralPath (Join-Path $data '.patchbay-data')) -and -not (Test-Path -LiteralPath (Join-Path $data 'frameworks')) -and -not (Test-Path -LiteralPath (Join-Path $data 'modules'))) 'data folder only has ownership marker, no packages or seed data'
    $desktopLink = Join-Path $desktop 'Patchbay.lnk'
    $startLink = Join-Path $startMenu 'Patchbay.lnk'
    Assert-True ((Test-Path -LiteralPath $desktopLink) -and (Test-Path -LiteralPath $startLink)) 'desktop and Start Menu shortcuts are created'
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($desktopLink)
    Assert-True ($shortcut.TargetPath -eq (Join-Path $app 'Patchbay.exe')) 'desktop shortcut targets top-level Patchbay.exe'

    $userNote = Join-Path $app 'user-note.txt'
    Set-Content -LiteralPath $userNote -Value 'keep across update' -Encoding UTF8
    $exit = Invoke-Setup @('--silent', '--install-dir', $app, '--data-dir', $data, '--start-menu-dir', $startMenu, '--desktop-dir', $desktop, '--no-registry', '--no-launch')
    Assert-True ($exit -eq 0) 'update over a verified Patchbay installation succeeds'
    Assert-True ((Get-Content -Raw -LiteralPath $userNote).Trim() -eq 'keep across update') 'verified update does not delete unrelated files inside the install folder'
    Assert-True ((Get-TreeFingerprint $victim) -eq $victimBefore) 'unrelated sentinel folder remains unchanged throughout'

    # Older/copied Patchbay host folders may lack .install.json; host manifest + executables still identify them for update.
    Remove-Item -LiteralPath (Join-Path $app '.install.json') -Force
    $exit = Invoke-Setup @('--silent', '--install-dir', $app, '--data-dir', $data, '--start-menu-dir', $startMenu, '--desktop-dir', $desktop, '--no-registry', '--no-launch')
    Assert-True ($exit -eq 0) 'existing Patchbay program folder is recognized for update even without .install.json'
    Assert-True (Test-Path -LiteralPath (Join-Path $app '.install.json')) 'update recreates the installation marker'
    Assert-True ((Get-Content -Raw -LiteralPath $userNote).Trim() -eq 'keep across update') 'marker-less verified update preserves unrelated files'

    $exit = Invoke-Setup @('--uninstall', '--silent', '--remove-data', '--install-dir', $app, '--data-dir', $data, '--start-menu-dir', $startMenu, '--desktop-dir', $desktop, '--no-registry')
    Assert-True ($exit -eq 0) 'uninstall of a verified installation succeeds'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $app 'Patchbay.exe')) -and -not (Test-Path -LiteralPath (Join-Path $app 'cli')) -and -not (Test-Path -LiteralPath (Join-Path $app 'Uninstall.exe'))) 'uninstaller removes known application entries'
    Assert-True (Test-Path -LiteralPath $userNote) 'uninstaller leaves unrelated files inside the install folder untouched'
    Assert-True (-not (Test-Path -LiteralPath $data)) 'remove-data deletes a marked Patchbay data folder'
    Assert-True (-not (Test-Path -LiteralPath $desktopLink) -and -not (Test-Path -LiteralPath $startLink)) 'uninstaller removes desktop and Start Menu shortcuts'

    $foreignData = Join-Path $root 'ForeignData'
    New-Item -ItemType Directory -Force -Path $foreignData | Out-Null
    Set-Content -LiteralPath (Join-Path $foreignData 'important.txt') -Value 'preserve me' -Encoding UTF8
    $foreignBefore = Get-TreeFingerprint $foreignData
    $app2 = Join-Path $root 'PatchbayApp2'
    $exit = Invoke-Setup @('--silent', '--install-dir', $app2, '--data-dir', $data, '--no-shortcuts', '--no-registry', '--no-launch')
    $exit2 = Invoke-Setup @('--uninstall', '--silent', '--remove-data', '--install-dir', $app2, '--data-dir', $foreignData, '--no-registry')
    Assert-True ((Get-TreeFingerprint $foreignData) -eq $foreignBefore) 'remove-data refuses to delete an unmarked foreign data folder'
    Write-Output 'ALL INSTALLER SAFETY CHECKS PASSED'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
