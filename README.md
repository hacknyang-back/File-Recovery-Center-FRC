<div align="center">
  <img src="docs/readme/rescue.png" width="120" alt="HackNyang 복구냥의 마스코트 레스큐(Rescue). 고글을 쓰고 컴퓨터 앞에 앉은 고양이">
  <h1>HackNyang 복구냥</h1>
  <p><strong>File Recovery Center</strong></p>
  <p>USB, SD카드, 외장하드에서 지운 파일을 되찾고, 되찾은 내용이 정말 맞는지까지 확인하는 Windows 무료 복구 프로그램</p>
  <p>
    <img src="https://img.shields.io/badge/version-0.3.0_dev-1F9E8F" alt="개발 후보 0.3.0">
    <img src="https://img.shields.io/badge/Windows-10_%2F_11-0078D4" alt="Windows 10 / 11">
    <img src="https://img.shields.io/badge/UI-WPF_.NET_10-512BD4" alt="WPF .NET 10">
    <img src="https://img.shields.io/badge/engine-The_Sleuth_Kit_4.15-1F9E8F" alt="The Sleuth Kit 4.15">
    <img src="https://img.shields.io/badge/engine-PhotoRec_7.2-1F9E8F" alt="PhotoRec 7.2">
    <img src="https://img.shields.io/badge/license-MIT-lightgrey" alt="MIT 라이선스">
  </p>
  <p><a href="#설치하기-전에">설치하기 전에</a> · <a href="#무엇을-하나요">무엇을 하나요</a> · <a href="#시험-결과">시험 결과</a> · <a href="#어떻게-만들었나요">어떻게 만들었나요</a> · <a href="#직접-빌드하기">직접 빌드하기</a> · <a href="#문서">문서</a></p>
</div>

<br>

## Windows 0.3.0 개발 후보

**C 드라이브에서 지웠다면 이 PC의 사용을 멈추세요.** 내려받기와 설치, 실행만으로도 지운 자리에 다른 데이터가 쓰일 수 있습니다. 다른 PC에서 진행하세요. 유일한 자료이거나 장치가 자꾸 끊기면 거기서 멈추고 전문가에게 문의하세요.

이 브랜치는 합성 자료로 검증하는 개발판입니다. 아래 정식판 내려받기와 과거 시험 수치는 0.2.0까지의 기록입니다. [달라진 점](CHANGELOG.md) · [첫 사용과 확인 범위](docs/RESCUE-03.md) · [첫 후보 측정 기록](docs/RESULTS-03.md) · [오판 10건과 후속 검증](docs/INTEGRITY-03.md)

**사진만 판독**은 큰 사진을 끝까지 읽었지만 제조사 자료는 확인하지 못했다는 뜻입니다. PDF 두 개가 같은 자리에서 끝만 다르게 나왔다면 둘 다 남겨 두세요. 사본 확인은 선택한 내용을 그대로 저장했는지 대조합니다.

1. 첫 화면에서 **연습해 볼래요**를 고릅니다. 실제 장치를 고를 필요가 없습니다.
2. 여행 연습에서 두 개의 여행.jpg를 나란히 열어 바다와 산 중 찾던 장면을 고릅니다. 이름의 근거와 읽힌 범위를 따로 확인합니다.
3. 연습용 출력 폴더를 골라 저장한 뒤 **저장한 결과 다시 확인**을 누릅니다. 실사용에서는 원본과 다른 물리 디스크가 필요합니다.

![연습 파일 두 개의 내용과 원래 위치를 비교하는 화면](docs/images/v03/pair.png)

## 설치하기 전에

> [!CAUTION]
> **되찾을 파일이 C: 드라이브에 있었다면 이 PC에 설치하지 마세요.** 설치하면 C:에 약 290MB를 새로 쓰고, 지운 파일이 있던 자리에 쓰이면 그 파일은 되찾을 수 없습니다. 이 PC의 사용을 멈추고, 다른 PC에 복구냥을 설치한 다음 이 디스크를 연결해 찾으세요.
>
> USB나 SD카드에서 지운 파일을 찾는다면 그대로 설치해도 됩니다. 그 USB에는 더 이상 아무것도 저장하지 마세요.

> [!IMPORTANT]
> **실제 장치는 오래된 8GB USB 하나로만 확인했습니다.** v0.2.0은 그 USB에서 지우거나 빠른 포맷한 시험 파일 44개를 모두 똑같이 되찾았고(NTFS를 빠른 포맷했을 때만 40개), 검색하는 동안 USB에 아무것도 쓰지 않았습니다([결과](docs/VERIFICATION.md#실제-usb에서-확인한-것과-아직인-것)). 다만 막 지운 파일이라 되찾기 쉬운 조건이었습니다. SD카드, 외장 하드, 4GB가 넘는 파일, Windows 10에서는 해 보지 못했습니다. 하나뿐인 중요한 자료라면 전문 복구 업체에 먼저 물어보세요. 확인하지 못한 것은 [여기](docs/TO_VERIFY.md)에 모두 적었습니다.

- SSD에서 지운 파일은 되살리기 어렵습니다. Windows가 지운 자리를 바로 비우라고 SSD에 알려 주기 때문입니다(TRIM).
- 덮어써진 내용은 어떤 프로그램도 되돌릴 수 없습니다.
- 설치 파일에 회사 서명이 없어서 Windows가 "PC를 보호했습니다"라는 파란 창을 띄웁니다. 릴리스에 적힌 SHA-256과 받은 파일의 값이 같은지 먼저 확인하세요.

## 무엇을 하나요

<table>
  <tr>
    <td width="50%"><img src="docs/images/home.png" alt="복구냥 첫 화면. 어떤 문제가 생겼는지 고른다"></td>
    <td width="50%"><img src="docs/images/result.png" alt="결과 화면. 파일마다 검사 통과, 손상 의심, 확인 못 함이 붙는다"></td>
  </tr>
  <tr>
    <td>어떤 일이 있었는지 고르면 알맞은 방법을 권합니다.</td>
    <td>파일마다 내용을 검사한 결과가 붙습니다.</td>
  </tr>
</table>

| 기능 | 하는 일 |
| --- | --- |
| 빠른 검색 | 디스크에 남은 파일 목록을 읽어 원래 이름과 폴더 그대로 찾습니다(NTFS, FAT32, exFAT). |
| 정밀 검색 | 파일 목록이 사라졌을 때 내용의 모양으로 사진, 영상, 문서를 찾습니다. PhotoRec이 훑은 뒤, 사진과 PDF, ZIP 계열은 구조를 끝까지 따라가 한 번 더 찾습니다. 이름과 폴더는 알 수 없습니다. |
| 내용 검사 | JPEG, PNG, GIF, PDF, ZIP, Office 문서, MP4, MOV를 끝까지 풀어 봅니다. 이름이 맞아도 내용이 다르면 "손상 의심"으로 알려 줍니다. |
| 원본 보존 복구 | 디스크를 이미지 파일로 먼저 복사하고 그 복사본에서 찾습니다. 중요한 자료에는 이 방법을 권합니다. |
| 저장 위치 보호 | 되찾은 파일을 잃어버린 디스크에 다시 저장하지 못하게 막습니다. 끌 수 없습니다. |
| 작업 목록과 보고서 | 지난 결과를 다시 열고, 저장한 파일의 SHA-256이 적힌 보고서를 남깁니다. |
| 배움터 | 지운 파일이 왜 남아 있는지, SSD는 왜 어려운지, 이름이 맞아도 왜 내용이 틀릴 수 있는지 그림으로 배웁니다. 가짜 USB로 처음부터 끝까지 연습할 수 있습니다. |

인터넷에 연결하지 않고, 가입도 사용 기록 수집도 없습니다.

### 상태는 세 가지입니다

| 표시 | 뜻 |
| --- | --- |
| **검사 통과** | 파일을 끝까지 풀어 봤고 어긋난 곳을 찾지 못했습니다. |
| **손상 의심** | 열리지 않거나 중간에 내용이 어긋납니다. |
| **확인 못 함** | 검사할 방법이 없는 형식이거나 아직 검사하지 않았습니다. 틀렸다는 뜻은 아닙니다. |

"검사 통과"도 원본과 똑같다는 보증은 아닙니다. 특히 JPEG 사진에는 내용을 확인하는 숫자가 없어서, 비슷한 사진의 조각이 섞이면 드물게 통과합니다. 중요한 사진은 눈으로 한 번 확인하세요.

## 시험 결과

### 무작위로 만든 이미지 600개 (v0.2.0, 2026-12-27)

파일을 어디에 넣었는지 적은 목록만 정답으로 삼고, 정밀 검색이 **바이트까지 똑같이** 되살린 수를 셌습니다. 찾을 수 있는 파일은 8,730개입니다.

| | 똑같이 되살림 | 잘리거나 섞임 | 놓침 | 틀린 내용에 "검사 통과" |
| --- | --- | --- | --- | --- |
| v0.1.4 | 7,319 | 689 | 722 | 307 |
| v0.2.0 | **8,037** | 168 | 525 | **14** |

- 놓친 525개는 모두 정밀 검색이 찾지 않는 글과 무작위 자료, 또는 아주 작은 파일입니다. TIFF는 찾지만 끝을 몰라 잘립니다.
- 끝을 찾기 어려운 파일을 일부러 많이 넣은 이미지입니다. **일반적인 복구율로 읽으면 안 되고**, 다른 프로그램보다 좋다는 뜻도 아닙니다.
- 남은 14개는 숨기지 않고 [검증 결과](docs/VERIFICATION.md)에 까닭을 적었습니다.

### 가상 디스크 10개 (2026-12-25)

시험 파일 44개를 저장했다가 지운 256MB 이미지 10개에서 찾았습니다. 되찾은 파일의 SHA-256이 원본과 **완전히 같은 것만** 성공으로 셌습니다(2026-12-25).

| 상황 | 파일시스템 | 완전히 같음 | 틀린 내용 | 못 찾음 | 틀린 내용에 "검사 통과"가 붙음 |
| --- | --- | --- | --- | --- | --- |
| 지우기 | FAT32 | **44** / 44 | 0 | 0 | 0 |
| 지우기 ¹ | exFAT | **44** / 44 | 0 | 0 | 0 |
| 지우기 | NTFS | **44** / 44 | 0 | 0 | 0 |
| 조각난 파일 지우기 | FAT32 | **27** / 44 | 17 | 0 | 0 |
| 조각난 파일 지우기 | exFAT | **43** / 44 | 1 | 0 | 0 |
| 조각난 파일 지우기 | NTFS | **44** / 44 | 0 | 0 | 0 |
| 지운 뒤 덮어쓰기 | FAT32 | **19** / 44 | 25 | 0 | 0 |
| 지운 뒤 덮어쓰기 | exFAT | **19** / 44 | 25 | 0 | 0 |
| 빠른 포맷 | FAT32 | **44** / 44 | 0 | 0 | 0 |
| 빠른 포맷 | exFAT | **44** / 44 | 0 | 0 | 0 |

¹ 지난 시험 도중 파일 목록 일부가 깨진 이미지입니다. 빠른 검색으로 38개, 정밀 검색으로 나머지 6개를 찾았습니다.

- "완전히 같음"은 빠른 검색과 정밀 검색을 합친 수입니다. "틀린 내용"은 이름은 찾았지만 어느 방법으로도 같은 내용을 얻지 못한 파일입니다.
- 덮어쓴 이미지에서는 44개 가운데 25개가 실제로 덮어써져서 되찾을 수 없습니다. 남은 19개는 모두 찾았습니다.
- FAT32는 파일을 지우면 조각이 어디로 이어지는지 적은 정보까지 지워집니다. 그래서 조각난 파일은 앞부분만 맞습니다.
- 찾기 전과 뒤의 이미지 해시는 10개 모두 같았습니다.

시험 파일과 상황이 정해져 있으므로 이 숫자를 일반적인 복구율로 읽으면 안 됩니다. 재는 방법과 나머지 결과는 [검증 결과](docs/VERIFICATION.md)에 있습니다.

## 어떻게 만들었나요

```mermaid
flowchart LR
    UI["복구냥 화면<br/>일반 권한"] --> JOB["작업<br/>후보 목록과 기록 (SQLite)"]
    JOB --> ENG["엔진 (가장 낮은 권한, 따로 실행)<br/>The Sleuth Kit · PhotoRec · FFmpeg"]
    USB[("USB, SD카드")] -->|"읽기 전용"| ENG
    DISK[("다른 디스크")] -->|"읽기 전용"| READ["장치 읽기 도구<br/>관리자 권한 · 읽기만"]
    READ -->|"원본 보존 복구"| IMG[("복사본 이미지 파일")]
    IMG -->|"읽기 전용"| ENG
    ENG --> CHECK["내용 검사<br/>검사 통과 · 손상 의심 · 확인 못 함"]
    CHECK --> GUARD["저장 위치 보호<br/>원본과 같은 디스크면 거절"]
    GUARD --> OUT[("다른 디스크에 저장")]
```

| 폴더 | 내용 |
| --- | --- |
| [src/Frc.Core](src/Frc.Core) | 안전 계층, 엔진 실행, 내용 검사, 작업과 저장 |
| [src/Frc.App](src/Frc.App) | WPF 화면과 배움터 |
| [src/Frc.Reader](src/Frc.Reader) | 관리자 권한으로 도는 유일한 부품. 장치를 읽어 보내기만 합니다. |
| [src/Frc.Setup](src/Frc.Setup) | 설치와 제거 |
| [tests](tests) | 전체 목록에는 장치 조회, 볼륨 생성과 USB를 지우는 시험도 있습니다. 개발 PC에서는 아래 합성 전용 실행기를 사용하세요. |
| [tools](tools) | 엔진 받기, 빌드, 채점 도구 |

처음 읽는다면 [WriteGuard.cs](src/Frc.Core/Safety/WriteGuard.cs)(저장 위치 보호)와 [JpegCheck.cs](src/Frc.Core/Check/JpegCheck.cs)(사진 검사)를 권합니다. 이 프로그램의 가장 중요한 두 생각이 들어 있습니다.

## 직접 빌드하기

Windows와 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)가 필요합니다. 마지막 줄의 설치 파일 만들기에는 Visual Studio(또는 Build Tools)의 **C++를 사용한 데스크톱 개발** 도구도 있어야 합니다. 관리자 권한으로 도는 읽기 도구를 기계어로 미리 만들기 때문입니다.

```powershell
powershell -ExecutionPolicy Bypass -File tools\get-engines.ps1
```

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-preview.ps1
dotnet restore tests\Frc.Tests -p:SyntheticOnly=true -m:2
powershell -NoProfile -ExecutionPolicy Bypass -File tools\test-synthetic.ps1 -Mode Suite
```

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

첫 줄은 엔진을 공식 주소에서 받아 해시를 확인합니다. FFmpeg의 날짜 붙은 빌드는 두 주쯤 지나면 그 주소에서 지워지므로, 그때는 이 저장소의 릴리스에 올려 둔 같은 파일을 받아 `-Ffmpeg 파일경로`를 붙이세요. 마지막 줄은 `dist` 폴더에 설치 후보를 만듭니다. 미리보기와 패키지 빌드에는 C++ 빌드 도구와 Windows SDK가 필요합니다.

## 문서

| 문서 | 내용 |
| --- | --- |
| [로드맵](docs/ROADMAP.md) | 끝난 것과 다음에 할 것 |
| [개발 기록](docs/DEVLOG.md) | 무엇을 왜 했고, 어디서 틀렸고, 무엇을 배웠는지 |
| [검증 결과](docs/VERIFICATION.md) | 언제 무엇을 어떻게 재서 얼마가 나왔는지 |
| [확인하지 못한 것](docs/TO_VERIFY.md) | 실제 장치가 있어야 확인할 수 있는 것 |
| [결정 기록](docs/DECISIONS.md) | 설계와 다르게 한 것과 까닭 |
| [지키는 규칙](docs/RULES.md) | 어떤 일이 있어도 지키는 여섯 가지와, 그것을 무작위로 깨 보는 방법 |
| [보안 기록](docs/SECURITY.md) | 찾은 약점과 고친 방법 |
| [통합 설계서](docs/design/01-통합설계서.md) · [화면 설계서](docs/design/02-화면설계서.md) | 개발 전에 쓴 설계 |
| [함께 든 공개 소프트웨어](licenses/README.txt) | 엔진과 부품의 라이선스 |

## 라이선스

복구냥의 코드는 [MIT 라이선스](LICENSE)입니다. 저작권 표시를 남기면 누구나 쓰고, 고치고, 나눌 수 있습니다.
함께 든 엔진과 부품은 저마다의 라이선스를 따르고, 전문은 [licenses](licenses/README.txt)에 있습니다.
고양이 그림(레스큐)과 HackNyang 이름은 MIT 라이선스에 들어 있지 않습니다. 그림이 어디서 왔는지는 [그림의 출처](docs/brand/PROVENANCE.md)에 적었습니다.
저장소의 `memory/`는 [HackNyang Dev Kit](https://github.com/hacknyang-back/HackNyang-Dev-Kit)에서 가져온 개발 도구이고 [Apache License 2.0](memory/LICENSE)을 따릅니다. 설치 파일에는 들어가지 않습니다.

<div align="center">
  <img src="docs/readme/rescue-face.png" width="40" alt=""><br><sub>복구냥이 찾아 주는 HackNyang File Recovery Center · Product design by HackNyang</sub>
</div>
