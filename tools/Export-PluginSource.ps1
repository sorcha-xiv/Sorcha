<#
.SYNOPSIS
Decompiles an installed Dalamud plugin into .tmp\decompiled\<Plugin>-<version> for reading its behavior.

.DESCRIPTION
Sorcha only calls public IPC, but several behaviors (for example when Brio applies an imported pose, or what
Penumbra redraws) are only visible in the implementation. Use the output to understand a contract; never
copy code from it or call private internals. Reuses an existing export of the same version.
Requires the ilspycmd global tool: dotnet tool install -g ilspycmd

.EXAMPLE
.\tools\Export-PluginSource.ps1 -Plugin Brio
Get-ChildItem .tmp\decompiled\Brio-* -Recurse -Filter *.cs | Select-String 'LoadPoseFromJson'
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('Brio', 'Penumbra', 'Glamourer', 'ChatTwo', 'CustomizePlus', 'LightlessSync')]
    [string]$Plugin
)

$ErrorActionPreference = 'Stop'
$installed = @(Get-ChildItem -Directory (Join-Path $env:APPDATA "XIVLauncher\installedPlugins\$Plugin"))
if ($installed.Count -ne 1) {
    throw "Expected exactly one installed $Plugin version; found $($installed.Count)."
}
$assembly = Join-Path $installed[0].FullName "$Plugin.dll"
$output = Join-Path (Split-Path $PSScriptRoot -Parent) ".tmp\decompiled\$Plugin-$($installed[0].Name)"
if (-not (Test-Path $output)) {
    New-Item -ItemType Directory -Force $output | Out-Null
    & ilspycmd -p -o $output $assembly
    if ($LASTEXITCODE -ne 0) {
        throw "ilspycmd could not decompile $assembly."
    }
}
Write-Output $output
