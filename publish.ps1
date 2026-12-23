param(
    [string]$Dotnet = 'dotnet',
    [string]$Configuration = 'Release',
    [string]$Python = 'python',
    [string]$Version = '0.1.0',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not $SkipBuild) {
        & .\build.ps1 -Dotnet $Dotnet -Configuration $Configuration
        if ($LASTEXITCODE -ne 0) { throw "Build or tests failed with exit code $LASTEXITCODE." }
    }

    $artifacts = Join-Path $PSScriptRoot 'artifacts'
    $release = Join-Path $artifacts 'release'
    if (Test-Path -LiteralPath $release) { Remove-Item -LiteralPath $release -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $release | Out-Null

    function Publish-Project([string]$Project, [string]$Output) {
        & $Dotnet publish $Project -c $Configuration -r win-x64 --self-contained false -p:DebugType=None -p:DebugSymbols=false -o $Output --nologo
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $Project with exit code $LASTEXITCODE." }
    }

    Publish-Project 'src\Patchbay.Host.Worker\Patchbay.Host.Worker.csproj' (Join-Path $release 'worker')
    Write-Output 'worker published'
    Publish-Project 'src\Patchbay.Host.Cli\Patchbay.Host.Cli.csproj' (Join-Path $release 'cli')
    Write-Output 'cli published'
    Publish-Project 'src\Patchbay.Host.Desktop\Patchbay.Host.Desktop.csproj' $release
    Write-Output 'desktop published'
    $desktopHost = Join-Path $release 'Patchbay.Desktop.exe'
    if (-not (Test-Path -LiteralPath $desktopHost)) { throw 'Desktop publish did not produce Patchbay.Desktop.exe.' }
    Copy-Item -LiteralPath $desktopHost -Destination (Join-Path $release 'Patchbay.exe') -Force
    Remove-Item -LiteralPath $desktopHost -Force
    Write-Output 'top-level Patchbay.exe created'

    $cliWorker = Join-Path $release 'cli\worker'
    if (Test-Path -LiteralPath $cliWorker) { Remove-Item -LiteralPath $cliWorker -Recurse -Force }
    Copy-Item -LiteralPath (Join-Path $release 'worker') -Destination $cliWorker -Recurse -Force

    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs') -Destination (Join-Path $release 'docs') -Recurse -Force
    foreach ($file in @('LICENSE', 'NOTICE.md', 'CONTRIBUTING.md', 'DISCLAIMER.md', 'how to use.md')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $release $file) -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DEVELOPMENT.md') -Destination (Join-Path $release 'README.md') -Force
    Get-ChildItem -LiteralPath $release -Recurse -File -Filter '*.pdb' | Remove-Item -Force

    $files = @(Get-ChildItem -LiteralPath $release -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            file = $_.FullName.Substring($release.Length + 1).Replace('\', '/')
            bytes = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
    $manifest = [ordered]@{
        product = 'Patchbay'
        version = $Version
        builtUtc = [DateTimeOffset]::UtcNow.ToString('O')
        configuration = $Configuration
        selfContained = $false
        bundledPackages = $false
        files = $files
    }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $release 'release-manifest.json') -Encoding UTF8

    $zip = Join-Path $artifacts "Patchbay-v$Version-win-x64.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path (Join-Path $release '*') -DestinationPath $zip -Force
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $zip)" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII

    Write-Output "Release directory: $release"
    Write-Output "Release archive:   $zip ($((Get-Item -LiteralPath $zip).Length) bytes)"
    Write-Output "Release SHA-256:   $hash"
}
finally {
    Pop-Location
}
