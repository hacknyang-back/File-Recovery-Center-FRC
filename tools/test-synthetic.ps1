# Run in a child PowerShell. The compiled providers and test list both exclude devices.
param([ValidateSet('Suite','Smoke','Soak','Probe')][string]$Mode='Suite')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location -LiteralPath $root
Get-ChildItem Env: | Where-Object { $_.Name -like 'FRC_*' -or $_.Name -eq 'GITHUB_ACTIONS' } |
    ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name,$null,'Process') }
$run = Join-Path $root ("out\synthetic-" + [guid]::NewGuid().ToString('N'))
Write-Host $run
$env:TEMP = $env:TMP = $env:FRC_TEST_ROOT = "$run\tmp"
$env:LOCALAPPDATA = "$run\local"
$env:APPDATA = "$run\roam"
$env:FRC_ENGINES = "$root\engines"
$env:FRC_SHOTS = "$run\shots"
$env:DOTNET_PROCESSOR_COUNT = '2'
New-Item -ItemType Directory -Path $env:TEMP,$env:LOCALAPPDATA,$env:APPDATA,$env:FRC_SHOTS | Out-Null
$classes = 'Rescue Trip Batch Checkpoint Interrupt' -split ' '
$extra = @()
if ($Mode -eq 'Suite') {
    $classes += 'Ui Check SafeName WriteGuard Audit AuditUi Job Path Shot EngineProcess Setup DeviceLost QuickProgress DeviceName Fragment Follow Chaos Search Carve ReviewUi Review' -split ' '
    $extra = @('엔진에_넘길_이름','실제_USB에서_확인한_패치','엔진이_끝부분을','보지_못한_끝부분','다른_장치의_결과는','마지막_확인이','엔진이_다른_장치를') |
        ForEach-Object { "FullyQualifiedName~.RealVolumeTests.$_" }
    $extra += @('장치가_','작업_폴더를','저장할_곳을') | ForEach-Object { "FullyQualifiedName~.SleepingDiskTests.$_" }
}
if ($Mode -in 'Soak','Probe') {
    $env:FRC_TIMINGS = "$run\timings.csv"
    $env:FRC_DURATION = if ($Mode -eq 'Soak') {'3605'} else {'0'}
    $classes = @('Soak')
}
$filter = (@($classes | ForEach-Object { "FullyQualifiedName~.$($_)Tests." }) + $extra) -join '|'
$lock = [Threading.Mutex]::new($false,'Local\HackNyang-Bench-Exclusive-v1')
$held = $false
try {
    try { $held = $lock.WaitOne(7200000) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw 'Busy' }
    Write-Host ("Starting " + $Mode + " " + (Get-Date -Format o))
    dotnet test tests/Frc.Tests -c Release --no-restore -p:SyntheticOnly=true -m:2 --filter $filter --logger 'trx;LogFileName=results.trx' --results-directory $run
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    [xml]$trx = Get-Content "$run\results.trx" -Raw -Encoding UTF8
    if (!$trx.TestRun.ResultSummary.Counters.passed -or [int]$trx.TestRun.ResultSummary.Counters.passed -lt 1) { throw 'No passing tests' }
} finally {
    if ($held) { $lock.ReleaseMutex(); Write-Host ("Finished " + $Mode + " " + (Get-Date -Format o)) }
    $lock.Dispose()
}
