# Run only on an exported snapshot. Never edit the checked-out application.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location -LiteralPath $root
Get-ChildItem Env: | Where-Object { $_.Name -like 'FRC_*' -or $_.Name -eq 'GITHUB_ACTIONS' } |
    ForEach-Object { [Environment]::SetEnvironmentVariable($_.Name,$null,'Process') }
$base = Join-Path $root ("out\guard-" + [Guid]::NewGuid().ToString("N"))
$run = "$base\snapshot"
$env:TEMP = $env:TMP = $env:FRC_TEST_ROOT = "$base\tmp"
$env:LOCALAPPDATA = "$base\local"
$env:APPDATA = "$base\roam"
$env:FRC_ENGINES = "$root\engines"
$env:DOTNET_PROCESSOR_COUNT = '2'
New-Item -ItemType Directory -Path $env:TEMP,$env:LOCALAPPDATA,$env:APPDATA,$run | Out-Null
Write-Host $base
git archive --format=zip -o "$base\tree.zip" HEAD
if ($LASTEXITCODE) { throw 'archive failed' }
Expand-Archive -LiteralPath "$base\tree.zip" -DestinationPath $run
Set-Location -LiteralPath $run
$guards = (Import-PowerShellDataFile "$run\tools\guard-cases.psd1").guards
if ($guards.Count -ne 19) { throw 'case count' }
$lock = [Threading.Mutex]::new($false,'Local\HackNyang-Bench-Exclusive-v1')
$held = $false
try {
    try { $held = $lock.WaitOne(7200000) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw 'Busy' }
    Write-Host ("Starting guards " + (Get-Date -Format o))
    dotnet restore tests/Frc.Tests -p:SyntheticOnly=true -m:2
    if ($LASTEXITCODE) { throw 'restore' }
    $missed = 0
    for ($i=0; $i -lt $guards.Count; $i++) {
        $g = $guards[$i]
        $file = [IO.Path]::GetFullPath((Join-Path $run $g.File))
        if (!$file.StartsWith("$run\src\Frc.Core\")) { throw 'outside snapshot' }
        $original = [IO.File]::ReadAllText($file)
        $source = $original.Replace("$([char]13)$([char]10)",[string][char]10)
        if ([regex]::Matches($source,[regex]::Escape($g.Old)).Count -ne 1) { throw $g.Name }
        $targets = $g.Test -split '\|'
        if ($i -eq 15) { $targets = @('RealVolumeTests.엔진이_끝부분을_','RealVolumeTests.엔진이_다른_장치를') }
        if ($i -eq 16) { $targets = @('RealVolumeTests.엔진이_끝부분을_','RealVolumeTests.보지_못한_끝부분을_') }
        $filter = ($targets | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
        if ($filter -match '진짜|RealUsb|PlaceTests|한_디스크에만') { throw 'unsafe filter' }
        try {
            [IO.File]::WriteAllText($file,$source.Replace($g.Old,$g.New))
            # Expected test failures also write to stderr in Windows PowerShell.
            # Still require a completed TRX with a failed test and exit code 1.
            try {
                $ErrorActionPreference = 'Continue'
                dotnet test tests/Frc.Tests -c Release --no-restore -p:SyntheticOnly=true -p:TreatWarningsAsErrors=false -m:2 --filter $filter --logger "trx;LogFileName=$i.trx" --results-directory $base *> "$base\$i.log"
                $code = $LASTEXITCODE
            } finally { $ErrorActionPreference = 'Stop' }
            if (!(Test-Path "$base\$i.trx")) { throw "missing test evidence $i" }
            [xml]$trx = Get-Content "$base\$i.trx" -Raw -Encoding UTF8
            $failed = [int]$trx.TestRun.ResultSummary.Counters.failed
            Write-Host "$($i+1) $($g.Name) failed=$failed code=$code $(Get-Date -Format o)"
            if ($failed -lt 1 -or $code -ne 1) { $missed++ }
        } finally { [IO.File]::WriteAllText($file,$original) }
    }
    if ($missed) { throw "undetected=$missed" }
} finally {
    if ($held) { $lock.ReleaseMutex(); Write-Host ("Finished guards " + (Get-Date -Format o)) }
    $lock.Dispose()
}
