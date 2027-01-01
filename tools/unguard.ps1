# 안전장치를 하나씩 빼 보고, 시험이 정말 알아채는지 본다. 시험이 그대로 통과하면 그 안전장치를 지키는 시험이 없다는 뜻이다.
# GitHub의 일회용 Windows에서만 돈다. 코드를 바꿨다가 되돌리고, 시험은 진짜 장치 정보를 조회하기 때문이다.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { Write-Host 'GitHub의 일회용 Windows에서만 돕니다.'; exit 2 }
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot; $utf8 = New-Object Text.UTF8Encoding $false
$guards = (Import-PowerShellDataFile (Join-Path $PSScriptRoot 'guard-cases.psd1')).guards
$missed = @(); $n = 0
foreach ($g in $guards) {
    $f = Join-Path $root $g.File; $before = [IO.File]::ReadAllText($f)
    $text = $before.Replace("`r`n", "`n")
    if (([regex]::Matches($text, [regex]::Escape($g.Old))).Count -ne 1) { throw "바꿀 곳이 하나가 아닙니다: $($g.Name)" }
    [IO.File]::WriteAllText($f, $text.Replace($g.Old, $g.New), $utf8); $n++
    try {
        $filter = ($g.Test -split '\|' | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
        dotnet build (Join-Path $root 'tests/Frc.Tests') -c Release -v quiet --nologo -p:TreatWarningsAsErrors=false | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "빌드되지 않습니다: $($g.Name)" }
        $out = dotnet test (Join-Path $root 'tests/Frc.Tests') -c Release --no-build --filter $filter 2>&1; $code = $LASTEXITCODE
        $failed = @($out | Select-String '\[FAIL\]' | ForEach-Object { ($_.Line -replace '.*\]\s+', '' -replace '\s*\[FAIL\].*', '').Trim() } | Sort-Object -Unique)
        if ($code -eq 0) { $missed += $g.Name; Write-Host "못 알아챔: $($g.Name)" } else { Write-Host "알아챔: $($g.Name) → 실패한 시험 $($failed.Count)개: $($failed -join ', ')" }
    }
    finally { [IO.File]::WriteAllText($f, $before, $utf8) }
}
Write-Host "안전장치 $($n)개 가운데 $($missed.Count)개를 시험이 알아채지 못했습니다."
exit [int]($missed.Count -gt 0)
