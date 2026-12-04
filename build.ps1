<#
.SYNOPSIS
    Publishes CornerActions.exe into dist/.

.DESCRIPTION
    The default build is framework dependent: about 500 KB and it needs the
    .NET 11 Desktop Runtime on the target machine. Use -SelfContained for a
    portable single file that bundles the runtime (about 50 MB after
    compression, extracted to %TEMP%\.net on first launch).

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SelfContained
#>
param(
    [switch]$SelfContained,
    [string]$Output = "dist"
)

$ErrorActionPreference = "Stop"

$project = Join-Path $PSScriptRoot "src/CornerActions/CornerActions.csproj"
$target = Join-Path $PSScriptRoot $Output

$publishArgs = @("publish", $project, "-c", "Release", "-o", $target)
if ($SelfContained) {
    $publishArgs += @(
        "--self-contained", "true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true"
    )
}

dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "published to $target"
