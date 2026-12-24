# 엔진(The Sleuth Kit, PhotoRec, FFmpeg)을 공식 주소에서 받아 engines 폴더를 만든다.
# 파일 하나하나의 해시가 src\Frc.Core\Engines\engines.json과 같아야만 넣는다.
# FFmpeg의 날짜 붙은 빌드는 두 주쯤 지나면 그 주소에서 지워진다. 그때는 복구냥 릴리스에 올려 둔 같은 파일을 받아 -Ffmpeg 로 넘긴다.
param([string]$Ffmpeg)
$ErrorActionPreference = 'Stop'; [Net.ServicePointManager]::SecurityProtocol = 'Tls12'; $ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot; $out = Join-Path $root 'engines'; $tmp = Join-Path $root 'out\engines-dl'; New-Item -ItemType Directory -Force $tmp | Out-Null
$manifest = Get-Content (Join-Path $root 'src\Frc.Core\Engines\engines.json') -Raw -Encoding UTF8 | ConvertFrom-Json; Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
foreach ($pkg in $manifest.Packages) {
    $zip = Join-Path $tmp "$($pkg.Id).zip"
    if ($pkg.Id -eq 'ffmpeg' -and $Ffmpeg) { $zip = $Ffmpeg }
    elseif (-not (Test-Path $zip)) { Write-Host "$($pkg.Name) 받는 중: $($pkg.DownloadUrl)"; try { Invoke-WebRequest $pkg.DownloadUrl -OutFile $zip -UseBasicParsing } catch { throw "$($pkg.Name)을(를) 받지 못했습니다: $($_.Exception.Message) 필요한 SHA-256: $($pkg.PackageSha256)" } }
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $pkg.PackageSha256) { throw "$($pkg.Name) 배포본의 해시가 다릅니다. 넣지 않았습니다: $zip" }
    $a = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($f in $pkg.Files) {
            $want = $f.Path -replace '\.txt$', ''; $leaf = '/' + $f.Path; $e = $a.Entries | Where-Object { ('/' + $_.FullName).EndsWith($leaf) -or ('/' + $_.FullName).EndsWith('/' + $want) } | Select-Object -First 1
            if (-not $e) { throw "$($pkg.Name) 안에 $($f.Path)가 없습니다." }
            $to = Join-Path $out (Join-Path $pkg.Id ($f.Path -replace '/', '\')); New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null; [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $to, $true)
            if ((Get-FileHash $to -Algorithm SHA256).Hash -ne $f.Sha256) { Remove-Item $to -Confirm:$false; throw "$($f.Path)의 해시가 다릅니다." }
        }
    } finally { $a.Dispose() }
    Write-Host "$($pkg.Name) $($pkg.Version): 파일 $($pkg.Files.Count)개, 해시가 모두 같음"
}
