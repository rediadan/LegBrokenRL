# Gold Spider 강화학습 프로젝트 — 새 PC 이식 및 추가 학습 가이드

- **그냥 ONNX 결과만 재생해서 보고 싶다면** → [ONNX_PLAY_GUIDE.md](ONNX_PLAY_GUIDE.md)만 보시면 됩니다 (Python 불필요).
- **새 PC에서 PPO 추가 학습이나 3-Teacher DAgger 재증류까지 이어서 하려면** 아래 순서를 따라 세팅하세요.

---

## 1. 파일 받기 (GitHub + Google Drive)
- **GitHub 저장소 (코드 · Unity 프로젝트 · ONNX 모델)**: https://github.com/rediadan/LegBrokenRL
- **Google Drive 공유 폴더 (체크포인트 `.pt` · 통합 ZIP)**: https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf

```powershell
# 1) GitHub에서 프로젝트 클론
git clone https://github.com/rediadan/LegBrokenRL.git
cd LegBrokenRL
```

> **체크포인트(`.pt`) 배치**:  
> [Google Drive 공유 폴더](https://drive.google.com/drive/folders/1QRywXL0g6jOvV-mFigPqtQF8CEm2WiYf)에서 **`GoldSpider_Checkpoints_Results.zip`**을 내려받아  
> `ml-agents-release-4.0.3\Project\` 폴더 안에 압축 해제하면 `Project\results\` 4개 핵심 체크포인트가 배치됩니다.  
> *(또는 Drive의 `GoldSpider_Portable_NoGit_AllInOne.zip`을 받으면 코드+체크포인트가 한 번에 포함되어 있습니다.)*

---

## 2. 새 PC 학습 환경 설치 (Windows 기준)

### Step 1. Unity `6000.4.0f1` 설치
Unity Hub에서 `6000.4.0f1` 설치 후 `ml-agents-release-4.0.3\Project`를 열어 컴파일을 완료합니다.

### Step 2. Miniconda + `mlagents` 환경 생성
PowerShell 또는 Anaconda Prompt에서 아래 명령을 실행합니다:

```powershell
conda create -n mlagents python=3.10.12 -y
conda activate mlagents

# 1) 새 PC GPU에 맞는 PyTorch 설치 (예: CUDA 12.8 또는 CUDA 12.4)
pip install torch --index-url https://download.pytorch.org/whl/cu128

# 2) 이 폴더의 로컬 ML-Agents 패키지 설치
cd ml-agents-release-4.0.3
pip install -e ./ml-agents-envs
pip install -e ./ml-agents
```

### Step 3. 자동 경로 설정 및 연결 점검
저장소 최상위 폴더에서 아래 스크립트를 실행하면 `runtime.json`을 자동 갱신하고 CUDA/ML-Agents를 점검합니다:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup_new_pc.ps1
```

---

## 3. 이어서 학습 / 재증류 명령어 예시

### ① 파손 5족 Teacher 추가 학습 (예: 500만 스텝, `L4` 집중 보강)
```powershell
conda activate mlagents
python ml-agents-release-4.0.3\Project\Tools\GoldSpider\Stomp\train.py `
  --damaged-stomp --damage-yaw-align --dense-stomp --posture-polish `
  --target-speed 0.12 --focus-leg 4 --focus-leg-prob 0.35 --max-steps 5000000 `
  --checkpoint results/GoldSpiderStomp8_PhysX_Damage_YawAlign_DenseStomp_Move12_Posture_SupportOn_20261207_142414_f1545e5f/GoldSpiderStompPPO/GoldSpiderStompPPO-2000022.pt
```
*(명령 실행 후 Unity에서 `Assets/GoldSpider/Scenes/GoldSpiderStomp16.unity`를 열고 ▶ Play 클릭)*

### ② 3-Teacher DAgger 단일 정책 재증류
```powershell
conda activate mlagents
python scripts\distill_posture_v3.py
```
*(실행 후 Unity에서 `GoldSpiderStomp16.unity` ▶ Play 클릭)*

---

## 4. 포함된 핵심 체크포인트 (`GoldSpider_Checkpoints_Results.zip`)
1. **Teacher 0 (정상 외곽 L0·2·3·5)**: `GoldSpiderStomp8_PhysX_SupportOn_20261127_093506_64da9d70`
2. **Teacher 1 (정상 중앙 L1·L4)**: `GoldSpiderStomp8_PhysX_Damage_YawAlign_DenseStomp_Mix0_Legs14_Posture_SupportOn_20261207_211126_751c818a`
3. **Teacher 2 (파손 5족 자세교정)**: `GoldSpiderStomp8_PhysX_Damage_YawAlign_DenseStomp_Move12_Posture_SupportOn_20261207_142414_f1545e5f`
4. **최종 단일 정책 + 평가 리포트/GIF 보존 번들**: `GoldSpiderStomp8_PhysX_DistilledSinglePolicy_PostureV3_20261207`
