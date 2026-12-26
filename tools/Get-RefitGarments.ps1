<#
.SYNOPSIS
Lists the garments the refit corpus gates take from a mods folder, each with the body it was made on.

.DESCRIPTION
Asks the gates themselves (RefitCorpus.Garments and ModOutfits.All in the Proteus fork's built tests), so the list never
drifts from what a run fits. It reads the mods and changes nothing.
One object per garment: Gate (Tops, Bottoms or Outfits), Body as Sorcha's listings name it, Mod (its folder), File (its
path inside it), Slot, Hint (the size word its mod names) and Hash (the model's SHA-256).

.PARAMETER ModDirectory
The mods folder, laid out as Penumbra's.

.PARAMETER Fork
The fork checkout whose tests are built into bin\refit-qa, as Invoke-RefitCorpus.ps1 builds them.

.PARAMETER Mod
Only these mods, by folder name.

.PARAMETER Text
Instead of listing garments, returns the bodies the outfits gate reads in these texts, those it takes nothing from
(RueXB+, TBSE) among them.

.EXAMPLE
.\tools\Get-RefitGarments.ps1 -ModDirectory .tmp\refit-sample\mods -Fork .tmp\proteus-fork-sample | Group-Object Body
#>
#Requires -Version 7.0
param(
    [string]$ModDirectory,
    [Parameter(Mandatory)]
    [string]$Fork,
    [string[]]$Mod,
    [string[]]$Text
)

$ErrorActionPreference = 'Stop'
$tests = Get-ChildItem -LiteralPath (Join-Path $Fork 'Proteus.Tests\bin\refit-qa') -Recurse -Filter 'Proteus.Tests.dll' -ErrorAction Ignore | Select-Object -First 1
if (-not $tests) {
    throw "The tests of $Fork are not built: dotnet build Proteus.Tests/Proteus.Tests.csproj -c Release '-p:BaseOutputPath=bin\refit-qa\'."
}
# The gates' body mod folders, by the label Sorcha's listings use.
$labels = @{
    'Eve' = 'Eve'; 'Tight&Firm-Gen3Body-Installer' = 'Gen3'; 'Tre' = 'Tre'; 'Rue+' = 'Rue+'
    '[HS] Bibo+ (Bibo+ Base Install)' = 'Bibo+'; 'The Basics _ Rue+ & YAB+' = 'YAB'
}
$assembly = [Reflection.Assembly]::LoadFrom($tests.FullName)
$static = [Reflection.BindingFlags]'Static, NonPublic, Public'
$pieces = $assembly.GetType('Proteus.Tests.RefitCorpus', $true).GetMethod('Garments', $static)
$outfits = $assembly.GetType('Proteus.Tests.ModOutfits', $true).GetMethod('All', $static)
if ($Text) {
    $named = $assembly.GetType('Proteus.Tests.ModOutfits', $true).GetMethod('Named', $static)
    return $Text | ForEach-Object { $named.Invoke($null, @([string]$_)) } | Select-Object -Unique
}
$mods = (Resolve-Path -LiteralPath $ModDirectory).Path
$saved = $env:PROTEUS_MODS, $env:PROTEUS_CORPUS_MODS
try {
    $env:PROTEUS_MODS = $mods
    # A part may match inside another mod's name; those are left out below.
    $env:PROTEUS_CORPUS_MODS = ($Mod | ForEach-Object { "$_/" }) -join '|'
    $found = @(
        foreach ($garment in $pieces.Invoke($null, @('_top'))) { [pscustomobject]@{ Gate = 'Tops'; Garment = $garment } }
        foreach ($garment in $pieces.Invoke($null, @('_dwn'))) { [pscustomobject]@{ Gate = 'Bottoms'; Garment = $garment } }
        foreach ($garment in $outfits.Invoke($null, @($mods, $false))) { [pscustomobject]@{ Gate = 'Outfits'; Garment = $garment } }
    )
}
finally {
    $env:PROTEUS_MODS, $env:PROTEUS_CORPUS_MODS = $saved
}
foreach ($item in $found) {
    $garment = $item.Garment
    if ($Mod -and $garment.Mod -notin $Mod) {
        continue
    }
    [pscustomobject]@{
        Gate = $item.Gate
        Body = if ($item.Gate -eq 'Outfits') { $labels[$garment.Outfit.Body] } else { 'Rue+' }
        Mod  = $garment.Mod
        File = $garment.Rel
        Slot = switch ($item.Gate) { 'Tops' { 'top' } 'Bottoms' { 'legs' } default { if ($garment.Outfit.Slot -eq '_top') { 'top' } else { 'legs' } } }
        Hint = "$($garment.Hint)"
        Hash = (Get-FileHash -LiteralPath $garment.Path -Algorithm SHA256).Hash
    }
}
