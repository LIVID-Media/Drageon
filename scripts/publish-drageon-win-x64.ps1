[CmdletBinding()]
param(
    [string] $Output,
    [switch] $Compact,
    [switch] $Uncompressed
)

$ErrorActionPreference = "Stop"
$projectRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
# -Compact remains valid for existing callers.
if ($Compact -and $Uncompressed) {
    throw "Bitte nur eine Build-Variante angeben."
}
if ([string]::IsNullOrWhiteSpace($Output)) {
    [xml] $props = Get-Content -LiteralPath (Join-Path $projectRoot "Directory.Build.props") -Raw -Encoding UTF8
    $release = [string] $props.Project.PropertyGroup.Version
    $revision = [string] $props.Project.PropertyGroup.PublishRevision
    if ($release -notmatch '^\d+\.\d+\.\d+$' -or ($revision -and $revision -notmatch '^\d+$')) {
        throw "Version oder PublishRevision in Directory.Build.props ist ungueltig."
    }
    if ($revision) { $release += "-r$revision" }
    $variant = if ($Uncompressed) { "win-x64-uncompressed" } else { "win-x64" }
    $Output = Join-Path $projectRoot "publish\$release\$variant"
}
$project = Join-Path $projectRoot "src\Drageon.App\Drageon.App.csproj"
$localDotnet = Join-Path $projectRoot "work\.dotnet\dotnet.exe"
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue

if (Test-Path -LiteralPath $localDotnet -PathType Leaf) {
    $dotnet = $localDotnet
}
elseif ($dotnetCommand) {
    $dotnet = $dotnetCommand.Source
}
else {
    throw ".NET 10 SDK wurde nicht gefunden. Installiere das SDK von https://dotnet.microsoft.com/download/dotnet/10.0 und starte das Terminal neu."
}

$dotnetHome = Join-Path $projectRoot "work\.dotnet-home"
[System.IO.Directory]::CreateDirectory($dotnetHome) | Out-Null
$env:DOTNET_CLI_HOME = $dotnetHome
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = "0"
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = "0"
$env:NUGET_PACKAGES = Join-Path $projectRoot "work\.nuget\packages"
[System.IO.Directory]::CreateDirectory($env:NUGET_PACKAGES) | Out-Null

$outputPath = [System.IO.Path]::GetFullPath($Output)
& $dotnet restore $project `
    -m:1 `
    --runtime win-x64 `
    --configfile (Join-Path $projectRoot "NuGet.Config") `
    --ignore-failed-sources `
    -p:TreatWarningsAsErrors=false `
    -p:NuGetAudit=false

if ($LASTEXITCODE -ne 0) {
    throw "Die Abhängigkeiten für den Release-Build konnten nicht wiederhergestellt werden."
}

& $dotnet publish $project `
    -m:1 `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    "-p:EnableCompressionInSingleFile=$(-not $Uncompressed.IsPresent)" `
    --output $outputPath `
    --no-restore `
    -p:NuGetAudit=false

if ($LASTEXITCODE -ne 0) {
    throw "Der Release-Build ist fehlgeschlagen."
}

Write-Host "Portable Ausgabe: $outputPath"
