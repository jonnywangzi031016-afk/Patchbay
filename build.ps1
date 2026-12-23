param(
    [string]$Dotnet = 'dotnet',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    & $Dotnet build Patchbay.sln -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }

    & $Dotnet run --project tests\Patchbay.Host.Tests -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw "Host tests failed with exit code $LASTEXITCODE." }
}
finally {
    Pop-Location
}
