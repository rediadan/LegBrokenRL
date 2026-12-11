# LegBrokenRL — Gold Spider 6족 로봇 다리 파손 적응 강화학습

Unity Native PhysX(`480 Hz`) 환경에서 6족 로봇(Gold Spider)이 **임의의 다리 1개가 파손되어도 남은 5개 다리로 균형을 유지하며 선회·대체 내려찍기 공격을 수행**하도록 학습한 단일 강화학습 정책(`DistilledPostureV3.onnx`) 프로젝트입니다.

- **GitHub 저장소 (코드 · Unity 프로젝트 · ONNX 즉시 재생)**: https://github.com/rediadan/LegBrokenRL
- **Google Drive 공유 폴더 (체크포인트 `.pt` · Git 없이 바로 받는 통합 ZIP)**: https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf

---

## 빠른 실행 1 — ONNX 결과 바로 재생 (Python 설치 불필요)

Unity Sentis(`InferenceOnly`)로 추론하므로 **Python · Conda · PyTorch 없이 Unity `6000.4.0f1`만 있으면** 바로 재생할 수 있습니다.  
자세한 안내는 [ONNX_PLAY_GUIDE.md](ONNX_PLAY_GUIDE.md)를 참고하세요.

1. 이 저장소를 클론하거나([Google Drive 공유 폴더](https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf)에서 `GoldSpider_Portable_NoGit_AllInOne.zip` 다운로드 후 압축 해제):
   ```powershell
   git clone https://github.com/rediadan/LegBrokenRL.git
   ```
2. **Unity Hub**(`6000.4.0f1`) → `Add project from disk` → `ml-agents-release-4.0.3\Project` 열기
3. Unity 프로젝트 창에서 아래 씬 더블클릭:
   ```text
   Assets/GoldSpider/Scenes/GoldSpiderOnnxShowcase.unity
   ```
4. 상단 **▶ Play** 클릭 → 즉시 자동 재생!

### 재생 중 키 조작 (직접 플레이 없음 · 관찰/파손 테스트 전용)
| 키 | 동작 |
| :---: | :--- |
| **`1` ~ `6`** | 다리 **`L0` ~ `L5`** 즉시 파손 → 5족 선회 및 대체 다리 내려찍기 공격 관찰 |
| **`Q`** | **6족 원상태 복구** (모든 다리 복원 및 중립 자세 리셋) |
| **`우클릭 드래그` / `휠`** | 카메라 시점 회전 및 줌 (선택) |

---

## 빠른 실행 2 — 새 PC에서 추가 학습 및 3-Teacher DAgger 재증류

체크포인트(`.pt`) 파일은 용량 문제로 [Google Drive 공유 폴더](https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf)의 `GoldSpider_Checkpoints_Results.zip`에 분리 보관되어 있습니다.

1. 위 저장소 클론 후, Drive의 `GoldSpider_Checkpoints_Results.zip`을 `ml-agents-release-4.0.3\Project\` 경로에 압축 해제 (`Project\results\...`가 생성됨)
2. 자세한 Conda / PyTorch / ML-Agents 환경 세팅 및 이어서 학습 명령어는 [README_NEW_PC_SETUP.md](README_NEW_PC_SETUP.md)를 참고하세요.

---

## 핵심 구성
- **정책 아키텍처**: `431`-dim 관측 → `256×2` Swish MLP → `24`-dim 연속 관절 행동 (`GoldSpiderStompPPO-DistilledPostureV3.onnx`, `717.5 KB`)
- **물리 / 제어 주기**: Unity Native PhysX `480 Hz` / 정책 의사결정 `30 Hz` (16 substeps/decision)
- **학습 방식**: 3-Teacher DAgger 정책 증류 (Teacher 0: 정상 외곽 `L0·2·3·5` / Teacher 1: 정상 중앙 `L1·L4` / Teacher 2: 파손 5족 자세교정)
