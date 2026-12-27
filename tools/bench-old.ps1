# 지난 버전의 제품 코드를 지금의 채점 도구로, 같은 이미지와 같은 정답으로 채점한다. 결과: 지난 버전의 frc-lab.exe 경로
# 지난 버전의 Frc.Core를 그대로 두고, 채점에 필요한 것만 얹는다: 이미지 만드는 코드의 "자리 묻기", 엔진 메모리 재기, 도구에 속을 보여 주는 한 줄.
param([string]$Old = 'v0.1.4', [Parameter(Mandatory)][string]$To)
$ErrorActionPreference = 'Stop'; $root = Split-Path $PSScriptRoot; $utf8 = New-Object Text.UTF8Encoding $false
git -C $root rev-parse -q --verify "refs/tags/$Old" | Out-Null; if ($LASTEXITCODE) { git -C $root fetch -q --depth 1 origin "refs/tags/${Old}:refs/tags/$Old" }
git -C $root worktree add --detach $To $Old | Out-Host
foreach ($f in 'src/Frc.Core/AssemblyInfo.cs', 'src/Frc.Core/Learn/ImageForge.cs', 'src/Frc.Core/Engines/EngineProcess.cs') { Copy-Item "$root/$f" "$To/$f" -Force }
Remove-Item "$To/tools/Frc.Lab" -Recurse -Force; New-Item -ItemType Directory "$To/tools/Frc.Lab/Bench" | Out-Null
Copy-Item "$root/tools/Frc.Lab/Frc.Lab.csproj" "$To/tools/Frc.Lab/"
foreach ($f in 'Arena', 'Corpus', 'Making') { Copy-Item "$root/tools/Frc.Lab/Bench/$f.cs" "$To/tools/Frc.Lab/Bench/" }
[IO.File]::WriteAllText("$To/tools/Frc.Lab/Program.cs", "Console.OutputEncoding = System.Text.Encoding.UTF8; return await HackNyang.Frc.Lab.Bench.Arena.Run(args);", $utf8)
$a = "$To/tools/Frc.Lab/Bench/Arena.cs"; $t = [IO.File]::ReadAllText($a)
$cut = [regex]::Replace($t, 'job\.Follow = way switch \{[^}]*\};', '_ = way;'); if ($cut -eq $t) { throw '바꿀 곳을 찾지 못했습니다.' }
[IO.File]::WriteAllText($a, $cut, $utf8)
dotnet build "$To/tools/Frc.Lab" -c Release -v quiet --nologo | Out-Host; if ($LASTEXITCODE) { throw '빌드되지 않습니다.' }
"$To/tools/Frc.Lab/bin/Release/net10.0-windows/frc-lab.exe"
