$ErrorActionPreference = 'Stop'

$offlineRoot = Split-Path $PSScriptRoot -Parent
$offlineSolution = Join-Path $offlineRoot 'Sorcha.slnx'
$offlineAssemblyPath = Join-Path $offlineRoot 'Sorcha\bin\x64\Debug\Sorcha.dll'

& dotnet build $offlineSolution --configuration Debug --no-restore
if ($LASTEXITCODE -ne 0) {
    throw 'Sorcha Debug build failed.'
}

# Sorcha.SelfChecks.RunAll is the single list of offline checks; add new checks there, not here.
$offlineAssembly = [System.Reflection.Assembly]::LoadFrom($offlineAssemblyPath)
$offlineRunAll = $offlineAssembly.GetType('Sorcha.SelfChecks', $true).GetMethod('RunAll')
try {
    [void]$offlineRunAll.Invoke($null, $null)
}
catch [System.Reflection.TargetInvocationException] {
    throw $_.Exception.InnerException
}

Write-Output 'Sorcha offline checks passed.'
