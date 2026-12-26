복구냥에 함께 든 공개 소프트웨어와 라이선스
============================================

복구냥은 아래 프로그램들을 자기 안에 묶지 않고 따로 실행합니다. 모두 공식 배포본에 든 파일을 고치지 않고 그대로 넣었고,
파일 하나하나의 SHA-256이 src/Frc.Core/Engines/engines.json 과 같을 때만 실행합니다.
복구냥 자체의 코드는 MIT 라이선스입니다. 저장소의 LICENSE, 설치한 폴더에서는 licenses/Bokgunyang-MIT.txt 에 있습니다.
고양이 그림(레스큐)과 HackNyang 이름은 MIT 라이선스에 들어 있지 않습니다. 그림의 출처는 저장소의 docs/brand/PROVENANCE.md 에 있습니다.

1. The Sleuth Kit 4.15.0 (빠른 검색)          engines/sleuthkit
   IBM Public License 1.0, Common Public License 1.0   -> engines/sleuthkit/IBM-LICENSE.txt, cpl1.0.txt
   소스: https://github.com/sleuthkit/sleuthkit/releases/tag/sleuthkit-4.15.0
   함께 온 파일
   - libewf.dll, libvhdi.dll, libvmdk.dll      LGPL v3 이상        -> LGPL-3.0.txt, GPL-3.0.txt
     소스: https://github.com/libyal/libewf  https://github.com/libyal/libvhdi  https://github.com/libyal/libvmdk
   - libcrypto-1_1.dll (OpenSSL 1.1.0e)        OpenSSL, SSLeay     -> OpenSSL-1.1.1.txt (두 판의 라이선스 글은 같은 종류)
     소스: https://github.com/openssl/openssl
   - zlib.dll 1.2.11                           zlib                -> zlib.txt
   - msvcp140.dll, vcruntime140.dll            Microsoft Visual C++ 재배포 파일

2. PhotoRec 7.2 (정밀 검색)                    engines/testdisk
   GNU GPL v2 이상                             -> engines/testdisk/COPYING.txt
   소스: https://www.cgsecurity.org/testdisk-7.2.tar.bz2
   함께 온 파일
   - cygwin1.dll 3.1.4                         LGPL v3 이상(링크 예외)  -> LGPL-3.0.txt, GPL-3.0.txt   https://cygwin.com/licensing.html
   - cygewf-2.dll (libewf)                     LGPL v3 이상        -> LGPL-3.0.txt
   - cygiconv-2.dll (GNU libiconv 1.16)        LGPL v2 이상        -> LGPL-2.1.txt    https://www.gnu.org/software/libiconv/
   - cygncursesw-10.dll (ncurses 6.1)          MIT 계열            -> ncurses.txt
   - cygjpeg-8.dll (libjpeg-turbo 1.5.3)       IJG, BSD 계열       -> libjpeg-turbo.txt
   - cygz.dll (zlib 1.2.11)                    zlib                -> zlib.txt
   - cyggcc_s-seh-1.dll (GCC 런타임)           GPL v3 + 런타임 예외 -> GPL-3.0.txt, GCC-Runtime-Exception-3.1.txt

3. FFmpeg n9.1-58-gdc3fa0e87b (미리보기, 영상 검사)   engines/ffmpeg
   GNU LGPL v3 (GPL 부품을 넣지 않은 빌드)     -> engines/ffmpeg/LICENSE.txt, GPL-3.0.txt
   소스: https://github.com/FFmpeg/FFmpeg/tree/dc3fa0e87b
   빌드 스크립트와 함께 묶인 부품: https://github.com/FFmpeg-Builds/FFmpeg-Builds

4. .NET 10 런타임과 WPF (Microsoft)            MIT -> dotnet.txt, dotnet-windowsdesktop.txt, dotnet-third-party.txt
   소스: https://github.com/dotnet/dotnet

5. SQLite                                      퍼블릭 도메인. Windows에 들어 있는 winsqlite3.dll을 씁니다.
