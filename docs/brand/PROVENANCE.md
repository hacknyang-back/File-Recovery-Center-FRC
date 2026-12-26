# 레스큐 (Rescue): 복구냥의 고양이 그림의 출처

| | |
|---|---|
| 원본 | HackNyang 홈페이지(https://hacknyang-back.github.io/)에서 레스큐의 카드에 쓰는 그림 파일 `img/face/rescue.webp`를 2026-12-26에 바꾸지 않고 그대로 받은 것: `docs/brand/rescue-card.webp`. 홈페이지의 냥이 사무실 그림에서 잘라 낸 것이다 |
| 모습 | 주황 무늬가 있는 하얀 만화 고양이가 고글을 쓰고 줄무늬 목도리를 두르고 컴퓨터 앞에 앉아 있다 |
| 만든 방법 | `python tools/brand_crop.py` (Pillow 필요). 카드 그림에는 홈페이지와 같은 굵기와 색의 테두리(라임색 `#c6f000`, 바깥 선 `#3b2519`)를 두른다. 얼굴 그림은 작게 보이므로 바깥 선 없이 라임색 테두리만 조금 굵게(지름의 6%) 두른다. 둘 다 바깥은 투명하다. 고양이를 다시 그리거나 색을 바꾸지 않았다 |
| 크기별 | 64px부터는 카드 그림 전체. 48px까지는 원본의 `(53, 6)-(257, 210)` 네모, 곧 귀와 고글까지 머리 전체가 가운데 오게 얼굴을 가까이 잡은 그림 |
| 0.1.2 이전 | 돋보기를 든 청록색 고양이를 코드(`src/Frc.App/Mascot.cs`)와 `docs/readme/bokgunyang.svg`로 그렸다. 홈페이지와 제품의 고양이를 같게 하려고 그림 파일로 바꿨다 |

## 파일

| 파일 | 크기 | SHA-256 | 쓰는 곳 |
|---|---|---|---|
| `docs/brand/rescue-card.webp` | 300×300 | `1ffb0a5410acc7bae773c221609c45099990abe3b1264a43a88cbe14a91e6366` | 아래 모든 그림의 원본 |
| `src/Frc.App/rescue.png` | 512×512, 카드 | `4bd30c44d72b0d7faaab655e1952dce3a38943ae83dd3e06004fd0ea35750716` | 첫 화면, 저장, 빈 결과, 설정, 배움터의 연습 사진, 설치 창 |
| `src/Frc.App/rescue-face.png` | 192×192, 얼굴 | `33dd917a78751ec3fa3188f7ad94b9a1f1c26a14eb62fde00039f2b568c64b2b` | 창 위쪽의 복구냥 로고 (48px 이하) |
| `src/Frc.App/app.ico` | 16~48 얼굴, 64~256 카드 | `547a78b90348387fb948b33cce26d36f654e427cb1ac75dd6a7c63fa77950c76` | 실행 파일, 설치 파일, 창, 작업 표시줄 |
| `docs/readme/rescue.png` | 240×240, 카드 | `44fe1dd0808a2a0a4560e921783e002979d7bc76c518c9f6dc779aedce1e4f8b` | README 머리 |
| `docs/readme/rescue-face.png` | 80×80, 얼굴 | `116e6e40e862c36d7a2768d52eff3ea34c43bd549b425836e2e2a934d65535f1` | README 끝 |

## 알아 둘 것

- 그림이 스스로 둥글고 테두리가 있다. 화면에서 바탕, 테두리, 그림자를 따로 두르지 않는다.
- 원본이 300×300px이라 512px 그림은 늘린 것이다.
- 배움터의 연습 USB에 든 `고양이.jpg`에도 이 그림이 들어간다.
- 이 그림과 HackNyang 이름은 코드의 라이선스(MIT)에 들어 있지 않다.
