# Windows SDK C++/WinRT. Build with a private output and no global environment changes.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dir = (New-Item -ItemType Directory -Force "$root\out\preview").FullName
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio C++ x64 Build Tools required' }
$vc = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
Push-Location $dir
try {
    # The compiler embeds source locations. Build from out/preview using a stable relative name.
    & cmd.exe /d /c "call ""$vc"" >nul && cl.exe /nologo /O1 /MT /guard:cf /EHsc /std:c++20 /utf-8 /W4 /WX /Fe:frc-preview.exe ""..\..\src\Frc.Preview\Preview.cpp"" windowsapp.lib /link /Brepro /DYNAMICBASE /NXCOMPAT /GUARD:CF /DEPENDENTLOADFLAG:0x800"
    if ($LASTEXITCODE) { throw 'Preview build failed' }
    [IO.File]::WriteAllText("$dir\preview.sha256",(Get-FileHash -LiteralPath "$dir\frc-preview.exe" -Algorithm SHA256).Hash)
} finally { Pop-Location }
