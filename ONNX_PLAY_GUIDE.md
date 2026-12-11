# Gold Spider ONNX 바로 재생 가이드 (Python 설치 불필요)

학습 완료된 단일 강화학습 정책(`GoldSpiderStompPPO-DistilledPostureV3.onnx`)을 **Unity에서 씬만 열고 바로 재생**해 볼 수 있는 가이드입니다.  
**Unity Sentis(`InferenceOnly`)로 내장 추론하므로 Python · Conda · PyTorch를 전혀 설치하지 않아도 됩니다.**

---

## 1. 다운로드 방법 (둘 중 편한 방식 1개 선택)
- **방법 A (Git 없이 바로 받기 — 추천)**:  
  [Google Drive 공유 폴더](https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf)에서 **`GoldSpider_Portable_NoGit_AllInOne.zip`** 다운로드 후 압축 해제
- **방법 B (GitHub 클론)**:
  ```powershell
  git clone https://github.com/rediadan/LegBrokenRL.git
  ```

---

## 2. 사전 준비 (1가지만 설치)
- **Unity Hub** 설치 후 Unity **`6000.4.0f1`** 설치

---

## 3. 30초 실행 방법
1. **Unity Hub** → `Add` → `Add project from disk` 클릭
2. 다운로드한 폴더 안의 아래 경로 선택:
   ```text
   ml-agents-release-4.0.3\Project
   ```
   *(최초 1회 열 때 `Library` 폴더 및 패키지 임포트에 1~2분 정도 소요될 수 있습니다.)*
3. Unity 프로젝트 창에서 아래 씬 파일 더블클릭:
   ```text
   Assets/GoldSpider/Scenes/GoldSpiderOnnxShowcase.unity
   ```
   *(또는 상단 메뉴 `Tools → Gold Spider → Open ONNX Showcase (DistilledPostureV3)` 클릭)*
4. 상단 **▶ Play** 버튼을 누르면 **즉시 자동 재생**됩니다!

---

## 4. 조작법 (직접 조작 없음 · 순수 관찰 및 파손 테스트)

| 키 / 입력 | 기능 |
| :---: | :--- |
| **`1` ~ `6`** | 다리 **`L0` ~ `L5`** 즉시 파손 → 단일 ONNX 정책이 남은 5발로 선회·대체 공격하는 모습 관찰 |
| **`Q`** | **6족 원상태 복구** (모든 다리 복원 및 중립 직립 자세 리셋) |
| **`우클릭 드래그`** | 카메라 시점 회전 (선택) |
| **`마우스 휠`** | 카메라 줌 인/아웃 (선택) |

---

## 5. 참고 사항
- 적용된 모델: `Assets/GoldSpider/NativePhysics/Models/GoldSpiderStompPPO-DistilledPostureV3.onnx` (`717.5 KB`, `256×2` Swish MLP, `DeterministicInference = On`)
- 물리 시뮬레이션: `480 Hz` Unity Native PhysX / 정책 의사결정 `30 Hz` (학습·평가 환경과 동일)
- 한 번에 1개 다리 파손(6족 → 5족 적응) 모델이므로, 다른 다리 파손을 테스트하려면 **`Q` 키로 원상태 복구 후** 원하는 `1~6` 번호를 눌러 주세요.
