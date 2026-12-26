param(
    [string]$Dotnet = 'dotnet',
    [string]$Configuration = 'Release',
    [string]$Python = 'python',
    [string]$Version = '0.2.0',
    [switch]$SkipRelease
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not $SkipRelease) {
        & .\publish.ps1 -Dotnet $Dotnet -Configuration $Configuration -Python $Python -Version $Version
        if ($LASTEXITCODE -ne 0) { throw "Release packaging failed with exit code $LASTEXITCODE." }
    }

    $artifacts = Join-Path $PSScriptRoot 'artifacts'
    $bundle = Join-Path $artifacts "Patchbay-v$Version-win-x64.zip"
    if (-not (Test-Path -LiteralPath $bundle)) {
        throw "Release bundle not found: $bundle. Run publish.ps1 first or omit -SkipRelease."
    }

    $publishOutput = Join-Path $artifacts 'setup-installer'
    if (Test-Path -LiteralPath $publishOutput) { Remove-Item -LiteralPath $publishOutput -Recurse -Force }

    & $Dotnet publish 'tools\Patchbay.Installer\Patchbay.Installer.csproj' `
        -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none -p:DebugSymbols=false `
        -p:BundleZip="$bundle" `
        -o $publishOutput --nologo
    if ($LASTEXITCODE -ne 0) { throw "Installer publish failed with exit code $LASTEXITCODE." }

    $exe = Join-Path $publishOutput 'PatchbaySetup.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Published PatchbaySetup.exe was not produced." }
    $singleFiles = @(Get-ChildItem -LiteralPath $publishOutput -File | Where-Object { $_.Extension -in '.exe', '.dll', '.json' })
    if ($singleFiles.Count -ne 1 -or $singleFiles[0].Name -ne 'PatchbaySetup.exe') {
        Write-Output 'Publish directory contents:'
        Get-ChildItem -LiteralPath $publishOutput -File | ForEach-Object { Write-Output ("  " + $_.Name) }
        throw 'Single-file publish produced unexpected companion files.'
    }

    $final = Join-Path $artifacts "Patchbay-Setup-v$Version-win-x64.exe"
    Copy-Item -LiteralPath $exe -Destination $final -Force
    $hash = (Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $final)" | Set-Content -LiteralPath ($final + '.sha256') -Encoding ASCII

    Write-Output "Packaged installer: $final ($((Get-Item -LiteralPath $final).Length) bytes)"
    Write-Output "SHA-256:            $hash"
}
finally {
    Pop-Location
}
