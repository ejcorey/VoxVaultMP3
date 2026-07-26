param(
    [string]$Output = ".\artifacts"
)

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "VoxVaultMP3.csproj"
$nugetConfig = Join-Path $PSScriptRoot "NuGet.Config"
$standalone = Join-Path $Output "standalone"
$lite = Join-Path $Output "lite"

New-Item -ItemType Directory -Force -Path $standalone, $lite | Out-Null

dotnet publish $project --configfile $nugetConfig -c Release -r win-x64 --self-contained true `
    -p:AssemblyName=VoxVaultMedia-Standalone `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $standalone
if ($LASTEXITCODE -ne 0) { throw "Standalone publish failed with exit code $LASTEXITCODE." }

dotnet publish $project --configfile $nugetConfig -c Release -r win-x64 --self-contained false `
    -p:AssemblyName=VoxVaultMedia-Lite `
    -p:PublishSingleFile=true `
    -o $lite
if ($LASTEXITCODE -ne 0) { throw "Lite publish failed with exit code $LASTEXITCODE." }

Copy-Item (Join-Path $PSScriptRoot "README.md") $standalone -Force
Copy-Item (Join-Path $PSScriptRoot "README.md") $lite -Force
Copy-Item (Join-Path $PSScriptRoot "THIRD-PARTY-NOTICES.md") $standalone -Force
Copy-Item (Join-Path $PSScriptRoot "THIRD-PARTY-NOTICES.md") $lite -Force
