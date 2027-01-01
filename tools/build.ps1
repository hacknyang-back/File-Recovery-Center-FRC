# 설치 파일을 만든다. 결과: dist\Bokgunyang-Setup-<버전>.exe 와 SHA256SUMS.txt
# 쓰는 법: powershell -ExecutionPolicy Bypass -File tools\build.ps1
#   -Test 를 붙이면 진짜 설치 대신 FRC_SETUP_TEST 폴더에 설치하는 시험용 파일을 따로 만든다.
param([switch]$Test, [switch]$SkipPublish)
$ErrorActionPreference = 'Stop'; Set-StrictMode -Version 2
$root = Split-Path $PSScriptRoot; $dist = Join-Path $root 'dist'; $app = Join-Path $dist 'app'; $obj = Join-Path $dist 'obj'
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8; $version = [string]$props.Project.PropertyGroup.Version
function Invoke-Tool([string]$exe, [string[]]$with) { & $exe @with; if ($LASTEXITCODE -ne 0) { throw "$exe 실패(코드 $LASTEXITCODE)" } }

if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot 'build-preview.ps1')
    if (Test-Path $app) { Remove-Item $app -Recurse -Force -Confirm:$false }
    Invoke-Tool 'dotnet' @('publish', (Join-Path $root 'src\Frc.App'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishReadyToRun=true', '-p:DebugType=none', '-m:2', '-v', 'q', '--nologo', '-o', $app)
    if ((Get-FileHash (Join-Path $app 'frc-preview.exe')).Hash -ne [IO.File]::ReadAllText((Join-Path $root 'out\preview\preview.sha256'))) { throw 'Preview hash mismatch' }
    # 관리자 권한으로 도는 읽기 도구는 .NET 런타임 없이 네이티브 실행 파일 하나로 낸다. 따로 낸 다음 그 파일만 옮긴다.
    $native = Join-Path $dist 'reader'; if (Test-Path $native) { Remove-Item $native -Recurse -Force -Confirm:$false }
    Invoke-Tool 'dotnet' @('publish', (Join-Path $root 'src\Frc.Reader'), '-c', 'Release', '-r', 'win-x64', '-m:2', '-p:DebugType=none', '-v', 'q', '--nologo', '-o', $native)
    if (Test-Path (Join-Path $native 'frc-reader.dll')) { throw '읽기 도구가 네이티브로 만들어지지 않았습니다.' }
    Copy-Item (Join-Path $native 'frc-reader.exe') $app
    Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force -Confirm:$false

    # 엔진은 engines.json에 적힌 파일만, 해시가 맞을 때만 넣는다.
    $manifest = Get-Content (Join-Path $root 'src\Frc.Core\Engines\engines.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($pkg in $manifest.Packages) { foreach ($f in $pkg.Files) {
        $rel = Join-Path $pkg.Id ($f.Path -replace '/', '\'); $from = Join-Path $root "engines\$rel"
        if (-not (Test-Path $from)) { throw "엔진 파일이 없습니다: $rel (tools\get-engines.ps1 을 먼저 실행하세요)" }
        if ((Get-FileHash $from -Algorithm SHA256).Hash -ne $f.Sha256) { throw "엔진 파일의 해시가 다릅니다: $rel" }
        $to = Join-Path $app "engines\$rel"; New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null; Copy-Item $from $to
    } }
    Copy-Item (Join-Path $root 'licenses') (Join-Path $app 'licenses') -Recurse
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $app 'licenses\Bokgunyang-MIT.txt')
}

# 설치와 제거 프로그램은 Windows에 이미 있는 .NET Framework 4.8로 돈다. 그래서 설치 파일이 .NET을 풀기 전에도 열린다.
New-Item -ItemType Directory -Force $obj | Out-Null
$sdk = (& dotnet --version).Trim(); $csc = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'mscorlib', 'System', 'System.Core', 'System.IO.Compression', 'System.Xaml' | ForEach-Object { "-r:$fx\$_.dll" }
$refs += 'WPF\WindowsBase', 'WPF\PresentationCore', 'WPF\PresentationFramework' | ForEach-Object { "-r:$fx\$_.dll" }
$src = @(Get-ChildItem (Join-Path $root 'src\Frc.Setup') -Filter *.cs | ForEach-Object { $_.FullName }) + (Join-Path $root 'src\Frc.App\Mascot.cs')
$info = Join-Path $obj 'version.cs'; "[assembly: System.Reflection.AssemblyVersion(`"$version.0`")] [assembly: System.Reflection.AssemblyFileVersion(`"$version.0`")]" | Out-File $info -Encoding utf8
$common = @('exec', $csc, '-nologo', '-noconfig', '-nostdlib', '-target:winexe', '-platform:anycpu', '-optimize+', '-deterministic', '-debug-', '-langversion:latest', '-nullable:enable', '-warnaserror', '-codepage:65001', "-pathmap:$root=/_/", "-win32icon:$root\src\Frc.App\app.ico", "-win32manifest:$root\src\Frc.Setup\app.manifest", "-resource:$root\src\Frc.App\rescue.png,rescue.png", "-resource:$root\src\Frc.App\rescue-face.png,rescue-face.png") + $refs + $src + $info
if ($Test) { $common += '-define:TEST_LAYOUT' }
$uninstall = Join-Path $obj 'uninstall.exe'; Invoke-Tool 'dotnet' ($common + "-out:$uninstall")

# files.txt에 적힌 해시를 설치할 때 다시 견준다. 제거할 때는 여기 적힌 파일만 지운다.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zipPath = Join-Path $obj 'payload.zip'; if (Test-Path $zipPath) { Remove-Item $zipPath -Confirm:$false }
$items = @(Get-ChildItem $app -Recurse -File | ForEach-Object { [pscustomobject]@{ Rel = $_.FullName.Substring($app.Length + 1); Full = $_.FullName } } | Where-Object { $_.Rel -ne 'uninstall.exe' }) + [pscustomobject]@{ Rel = 'uninstall.exe'; Full = $uninstall }
$items = $items | Sort-Object Rel; $list = New-Object Text.StringBuilder; $stamp = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    foreach ($i in $items) {
        [void]$list.Append((Get-FileHash $i.Full -Algorithm SHA256).Hash.ToLowerInvariant()).Append(' ').Append((Get-Item $i.Full).Length).Append(' ').Append($i.Rel).Append("`n")
        $e = $zip.CreateEntry($i.Rel.Replace('\', '/'), 'Optimal'); $e.LastWriteTime = $stamp; $o = $e.Open(); $f = [IO.File]::OpenRead($i.Full); try { $f.CopyTo($o) } finally { $f.Dispose(); $o.Dispose() }
    }
    $e = $zip.CreateEntry('files.txt'); $e.LastWriteTime = $stamp; $o = $e.Open(); $b = [Text.UTF8Encoding]::new($false).GetBytes($list.ToString()); $o.Write($b, 0, $b.Length); $o.Dispose()
} finally { $zip.Dispose() }

$name = if ($Test) { 'test-setup.exe' } else { "Bokgunyang-Setup-$version.exe" }; $setup = Join-Path $dist $name
Invoke-Tool 'dotnet' ($common + "-out:$setup" + "-resource:$zipPath,payload.zip")
if (-not $Test) { "$((Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant())  $name`n" | ForEach-Object { [IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), $_) } }
"{0}  {1:N1}MB, 파일 {2}개, 풀면 {3:N0}MB" -f $name, ((Get-Item $setup).Length / 1MB), $items.Count, (($items | ForEach-Object { (Get-Item $_.Full).Length } | Measure-Object -Sum).Sum / 1MB)
