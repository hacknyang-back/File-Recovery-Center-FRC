using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("Frc.Tests")]
[assembly: InternalsVisibleTo("frc-lab")]
// Windows의 DLL은 System32에서만 찾는다. 프로그램 옆에 놓인 같은 이름의 가짜 DLL을 읽지 않는다.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
