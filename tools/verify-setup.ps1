# 배포할 설치 파일을 진짜로 설치해 본다. 새로 설치, 지난 버전에서 올리기, 지난 버전의 작업 자료 열기, 제거, 빠진 파일 견주기.
# 진짜 Program Files와 레지스트리를 쓰므로 GitHub의 일회용 Windows에서만 돈다.
param([string]$Old = 'v0.1.4')
$ErrorActionPreference = 'Stop'; Set-StrictMode -Version 2
if ($env:GITHUB_ACTIONS -ne 'true') { Write-Host 'GitHub의 일회용 Windows에서만 돕니다.'; exit 2 }
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot; $tmp = Join-Path $env:RUNNER_TEMP 'verify'; New-Item -ItemType Directory -Force $tmp | Out-Null
$dir = Join-Path $env:ProgramFiles 'HackNyang\Bokgunyang'; $key = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\HackNyang.Bokgunyang'; $link = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) '복구냥.lnk'
$script:wrong = 0
function Must([bool]$ok, [string]$say) { if (-not $ok) { $script:wrong++ }; Write-Host ($(if ($ok) { '맞음  ' } else { '틀림  ' }) + $say) }
function Start-Wait([string]$exe, [string[]]$with, [int]$sec = 300) { $a = @{ FilePath = $exe; PassThru = $true }; if ($with) { $a.ArgumentList = $with }; $p = Start-Process @a; if (-not $p.WaitForExit($sec * 1000)) { $p.Kill(); return -1 }; $p.WaitForExit(); $p.ExitCode }
function Test-Installed([string]$version) {
    Must (Test-Path "$dir\files.txt") "$version 설치 폴더가 있음"
    $lines = [IO.File]::ReadAllLines("$dir\files.txt"); $bad = 0
    foreach ($l in $lines) { $h, $n, $p = $l -split ' ', 3; if ((Get-FileHash "$dir\$p" -Algorithm SHA256).Hash -ne $h) { $bad++ } }
    $extra = @(Get-ChildItem $dir -Recurse -File | Where-Object { $_.Name -ne 'files.txt' }).Count - $lines.Count
    Must ($bad -eq 0 -and $extra -eq 0) "$version 파일 $($lines.Count)개의 해시가 목록과 같고 남거나 모자란 파일이 없음"
    Must ((Get-ItemProperty $key).DisplayVersion -eq $version) "앱 목록에 $version 으로 등록됨"
    Must (Test-Path $link) '시작 메뉴 바로 가기가 있음'
    $check = Join-Path $tmp "self-$version"; $code = Start-Wait "$dir\Bokgunyang.exe" @('--self-test', "`"$check`"")
    Get-Content "$check\self-test.txt" -Encoding utf8 | ForEach-Object { "    $_" } | Out-Host
    Must ($code -eq 0) "$version 설치 점검"
    , @($lines | ForEach-Object { ($_ -split ' ', 3)[2] })
}
function Remove-App { $code = Start-Wait "$dir\uninstall.exe" @('/do'); for ($i = 0; $i -lt 60 -and (Test-Path $dir); $i++) { Start-Sleep 1 }; Must ($code -eq 0 -and -not (Test-Path $dir) -and -not (Test-Path $key) -and -not (Test-Path $link)) '제거하면 폴더, 앱 목록, 바로 가기가 모두 사라짐' }

# 관리자 권한 읽기 도구에 환경 변수로 남의 DLL을 끼워 넣어 본다. DLL은 실리는 순간 파일 하나를 만든다.
Set-Content "$tmp\plant.c" -Encoding ascii @'
#include <windows.h>
BOOL WINAPI DllMain(HINSTANCE h, DWORD r, LPVOID x) { char p[600]; if (r == 1 && GetEnvironmentVariableA("FRC_PLANT", p, 600)) { HANDLE f = CreateFileA(p, GENERIC_WRITE, 0, 0, CREATE_ALWAYS, 0, 0); CloseHandle(f); } return TRUE; }
'@
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$tmp`" && cl /nologo /LD plant.c && dumpbin /loadconfig `"$root\dist\app\frc-reader.exe`" > load.txt" | Out-Host
function Test-Plant([string]$exe) {
    $n = 0
    $all = @(@{ DOTNET_GCPath = "$tmp\plant.dll" }, @{ CORECLR_ENABLE_PROFILING = '1'; CORECLR_PROFILER = '{11111111-2222-3333-4444-555555555555}'; CORECLR_PROFILER_PATH = "$tmp\plant.dll" }, @{ DOTNET_ENABLE_PROFILING = '1'; DOTNET_PROFILER = '{11111111-2222-3333-4444-555555555555}'; DOTNET_PROFILER_PATH = "$tmp\plant.dll" })
    foreach ($set in $all) {
        $mark = "$tmp\planted.txt"; Remove-Item $mark -ErrorAction SilentlyContinue; $env:FRC_PLANT = $mark
        foreach ($k in $set.Keys) { Set-Item "env:$k" $set[$k] }
        $code = Start-Wait $exe @(); foreach ($k in $set.Keys) { Remove-Item "env:$k" }
        $in = Test-Path $mark; if ($in) { $n++ }; Write-Host "    $(@($set.Keys | Sort-Object)[0]) → 끝내는 값 $code, 심은 DLL이 $(if ($in) { '실림' } else { '실리지 않음' })"
    }
    $n
}

$new = [xml](Get-Content "$root\Directory.Build.props" -Encoding UTF8); $newV = [string]$new.Project.PropertyGroup.Version; $setup = "$root\dist\Bokgunyang-Setup-$newV.exe"; $oldV = $Old.TrimStart('v')
Write-Host "== 새로 설치 $newV"
Must ((Start-Wait $setup @('/do')) -eq 0) '설치'
$null = Test-Installed $newV
Remove-App

Write-Host "== $oldV 설치하고 작업 만들기"
gh release download $Old -p "Bokgunyang-Setup-$oldV.exe" -p SHA256SUMS.txt -D "$tmp\old"
Must ((Get-Content "$tmp\old\SHA256SUMS.txt" -Raw).Contains((Get-FileHash "$tmp\old\Bokgunyang-Setup-$oldV.exe" -Algorithm SHA256).Hash.ToLowerInvariant())) "$oldV 설치 파일의 해시"
Must ((Start-Wait "$tmp\old\Bokgunyang-Setup-$oldV.exe" @('/do')) -eq 0) "$oldV 설치"
$before = Test-Installed $oldV
Write-Host "  $oldV 의 읽기 도구에 끼워 넣기"
$planted = Test-Plant "$dir\frc-reader.exe"; Write-Host "  세 가지 가운데 $planted 가지가 실림(고치기 전)"
git -C $root worktree add "$tmp\src-old" $Old | Out-Host
foreach ($v in @(@('old', "$tmp\src-old"), @('new', $root))) {
    $p = New-Item -ItemType Directory -Force "$tmp\job-$($v[0])"
    Copy-Item "$root\tools\verify\Job.cs" $p
    Set-Content "$p\Job.csproj" "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0-windows</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include=`"$($v[1])\src\Frc.Core\Frc.Core.csproj`" /></ItemGroup></Project>"
    dotnet build "$p\Job.csproj" -c Release -v quiet --nologo -o "$p\out" | Out-Host
}
# 사진 넉 장을 스스로 그린다
Add-Type -AssemblyName System.Drawing; New-Item -ItemType Directory -Force "$tmp\photo" | Out-Null
foreach ($n in 1..4) { $b = New-Object Drawing.Bitmap 900, 700; $g = [Drawing.Graphics]::FromImage($b); foreach ($i in 0..80) { $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, ($i * 37 * $n) % 256, ($i * 91) % 256, ($i * 53 + $n * 40) % 256))), ($i * 97 * $n) % 800, ($i * 61) % 600, 120, 90) }; $b.Save("$tmp\photo\$n.jpg", [Drawing.Imaging.ImageFormat]::Jpeg); $g.Dispose(); $b.Dispose() }
New-Item -ItemType Directory -Force "$tmp\works" | Out-Null
& "$tmp\job-old\out\Job.exe" make "$dir\engines" "$tmp\works\job" "$tmp\old.img" "$tmp\list.txt" "$tmp\photo" | Out-Host; Must ($LASTEXITCODE -eq 0) "$oldV 의 코드와 엔진으로 작업을 만듦"

Write-Host "== $newV 으로 올리기"
Must ((Start-Wait $setup @('/do')) -eq 0) '위에 설치'
$after = Test-Installed $newV
Must (@(Get-ChildItem (Split-Path $dir) -Directory | Where-Object Name -ne 'Bokgunyang').Count -eq 0) '예전 판의 폴더가 남지 않음'
& "$tmp\job-new\out\Job.exe" open "$dir\engines" "$tmp\works\job" "$tmp\old.img" "$tmp\list.txt" | Out-Host; Must ($LASTEXITCODE -eq 0) "$oldV 의 작업을 $newV 으로 엶"
Write-Host "  $newV 의 읽기 도구에 끼워 넣기"
Must ((Test-Plant "$dir\frc-reader.exe") -eq 0) '환경 변수로 남의 DLL이 실리지 않음'
$flag = Select-String -Path "$tmp\load.txt" -Pattern 'Dependent Load Flag|DependentLoadFlag'; Must ("$flag" -match '0*800\b') "읽기 도구는 Windows DLL을 System32에서만 찾음 ($("$flag".Trim() -replace '.*?:\d+:\s*', ''))"

Write-Host '== 읽기 도구로 가상 디스크 읽기'
Set-Content "$tmp\dp.txt" -Encoding ascii "create vdisk file=`"$tmp\r.vhd`" maximum=64 type=fixed`r`nselect vdisk file=`"$tmp\r.vhd`"`r`nattach vdisk`r`ncreate partition primary`r`nformat fs=exfat quick`r`nassign letter=R"
diskpart /s "$tmp\dp.txt" | Out-Null; Must ($LASTEXITCODE -eq 0) '가상 디스크를 붙임'
Copy-Item "$tmp\photo\*.jpg" 'R:\'; Start-Sleep 3
& "$tmp\job-new\out\Job.exe" reader "$dir\frc-reader.exe" | Out-Host; if ($LASTEXITCODE -eq 3) { Write-Host 'NOT RUN  네이티브 읽기 도구로 진짜 디스크 읽기' } else { Must ($LASTEXITCODE -eq 0) '네이티브 읽기 도구 확인' }
Set-Content "$tmp\dp.txt" -Encoding ascii "select vdisk file=`"$tmp\r.vhd`"`r`ndetach vdisk"; diskpart /s "$tmp\dp.txt" | Out-Null

Write-Host '== 설치되는 파일 견주기'
$gone = @($before | Where-Object { $_ -notin $after }); $more = @($after | Where-Object { $_ -notin $before })
Write-Host "  $oldV $($before.Count)개, $newV $($after.Count)개"; $gone | ForEach-Object { "  빠짐 $_" } | Out-Host; $more | ForEach-Object { "  더함 $_" } | Out-Host
Must (@($gone | Where-Object { $_ -match '^(engines|licenses)\\' }).Count -eq 0) '빠진 엔진이나 라이선스 글이 없음'
Must (@($gone | Where-Object { $_ -notmatch '^frc-reader\.' }).Count -eq 0) '읽기 도구의 딸린 파일 말고는 빠진 것이 없음'
Remove-App
Must (Test-Path "$tmp\works\job\job.db") '제거해도 작업 폴더는 그대로임'
Write-Host "틀림 $script:wrong 개"; exit [Math]::Min($script:wrong, 1)
