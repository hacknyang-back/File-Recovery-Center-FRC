# Both dist folders must already have passed check-candidate.ps1. Never run an installer.
param([Parameter(Mandatory)][string]$OtherDist)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$a = (Resolve-Path -LiteralPath "$root\dist").Path
$b = (Resolve-Path -LiteralPath $OtherDist).Path
if ($a -eq $b) { throw 'Select an independent build' }
[xml]$props = Get-Content "$root\Directory.Build.props" -Raw -Encoding UTF8
$name = "Bokgunyang-Setup-$($props.Project.PropertyGroup.Version).exe"
function Get-PayloadNames([string]$folder) {
    Get-ChildItem -LiteralPath "$folder\app" -Recurse -File | ForEach-Object { $_.FullName.Substring($folder.Length + 1) }
    'obj\uninstall.exe'
}
$names = @(Get-PayloadNames $a)
if (Compare-Object $names @(Get-PayloadNames $b) -CaseSensitive) { throw 'Payload file lists differ' }
$diff = @(
    foreach ($file in $names + @($name)) {
        $left = (Get-FileHash -LiteralPath (Join-Path $a $file) -Algorithm SHA256).Hash
        $right = (Get-FileHash -LiteralPath (Join-Path $b $file) -Algorithm SHA256).Hash
        if ($left -cne $right) { $file }
    }
)
if ($diff.Count) { throw ("Different SHA-256 for " + ($diff -join ', ')) }
Write-Host "Identical SHA-256 for $($names.Count) files and $name"
Write-Host (Get-FileHash -LiteralPath (Join-Path $a $name) -Algorithm SHA256).Hash.ToLowerInvariant()
