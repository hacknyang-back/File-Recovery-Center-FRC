# Inspect embedded files without starting the installer. Run only our application self-test.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location -LiteralPath $root
Get-ChildItem Env: | Where-Object { $_.Name -like 'FRC_*' -or $_.Name -eq 'GITHUB_ACTIONS' } |
    ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name,$null,'Process') }
$run = Join-Path $root ("out\check-" + [guid]::NewGuid().ToString('N'))
$env:TEMP = $env:TMP = "$run\tmp"
$env:APPDATA = "$run\roam"
$env:LOCALAPPDATA = "$run\local"
New-Item -ItemType Directory -Path $env:TEMP,$env:LOCALAPPDATA,$env:APPDATA | Out-Null
[xml]$props = Get-Content Directory.Build.props -Raw -Encoding UTF8
$version = [string]$props.Project.PropertyGroup.Version
$name = "Bokgunyang-Setup-$version.exe"
$exe = "$root\dist\$name"
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
if ((Get-Content dist\SHA256SUMS.txt -Raw).Trim() -cne "$hash  $name") { throw 'installer digest' }
Write-Host "$name $hash"
# A compiler source annotation can embed the checkout path in an otherwise valid binary.
$previewBytes = [IO.File]::ReadAllBytes("$root\dist\app\frc-preview.exe")
foreach ($encoding in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode)) {
    if ($encoding.GetString($previewBytes).IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw 'Preview contains an absolute checkout path'
    }
}
Add-Type -AssemblyName System.IO.Compression
$assembly = [Reflection.Assembly]::ReflectionOnlyLoadFrom($exe)
$payload = $assembly.GetManifestResourceStream('payload.zip')
if ((Get-FileHash -InputStream $payload -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath dist\obj\payload.zip).Hash) { throw 'payload' }
$payload.Position = 0
$zip = [IO.Compression.ZipArchive]::new($payload,[IO.Compression.ZipArchiveMode]::Read)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry('files.txt').Open())
    try { $lines = $reader.ReadToEnd().Trim().Split([char]10) } finally { $reader.Dispose() }
    if ($zip.Entries.Count -ne $lines.Length + 1) { throw 'file count' }
    $seen = @{}
    foreach ($line in $lines) {
        $sha,$size,$rel = $line.Split([char[]]' ',3)
        if ($seen.ContainsKey($rel) -or $rel -match '(^\\|:|/|(^|\\)\.\.?(\\|$))') { throw 'invalid path' }
        $seen[$rel] = $true
        $entry = $zip.GetEntry($rel.Replace('\','/'))
        if (!$entry -or $entry.Length -ne [long]$size) { throw "size $rel" }
        $inputFile = $entry.Open()
        try {
            if ((Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash -ne $sha) { throw "hash $rel" }
        } finally { $inputFile.Dispose() }
        $file = if ($rel -eq 'uninstall.exe') { "$root\dist\obj\$rel" } else { "$root\dist\app\$rel" }
        if ((Get-FileHash -LiteralPath $file).Hash -ne $sha) { throw "disk $rel" }
    }
    foreach ($rel in 'Bokgunyang.exe','frc-reader.exe','frc-preview.exe','uninstall.exe','licenses\Bokgunyang-MIT.txt') {
        if (!$seen[$rel]) { throw "missing $rel" }
    }
    Write-Host "verified $($seen.Count) files"
} finally { $zip.Dispose() }
$target = "$run\self"
$p = Start-Process -FilePath "$root\dist\app\Bokgunyang.exe" -ArgumentList @('--self-test',('"' + $target + '"')) -WorkingDirectory $run -WindowStyle Hidden -PassThru
if (!$p.WaitForExit(240000)) { $p.Kill(); throw 'test timeout' }
Get-Content -LiteralPath "$target\self-test.txt" -Encoding UTF8
if ($p.ExitCode -ne 0) { throw "self test $($p.ExitCode)" }
Write-Host "passed $run"
