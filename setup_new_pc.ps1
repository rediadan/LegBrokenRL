$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$RuntimeJson = Join-Path $Root "ml-agents-release-4.0.3\Project\Tools\GoldSpider\runtime.json"
$TrainPy = Join-Path $Root "ml-agents-release-4.0.3\Project\Tools\GoldSpider\Stomp\train.py"

$candidates = @(
    (Join-Path $env:USERPROFILE "miniconda3\envs\mlagents\python.exe"),
    (Join-Path $env:USERPROFILE "anaconda3\envs\mlagents\python.exe"),
    "C:\ProgramData\miniconda3\envs\mlagents\python.exe",
    "C:\ProgramData\anaconda3\envs\mlagents\python.exe"
)
$trainerPy = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $trainerPy) {
    $cmd = Get-Command python -ErrorAction SilentlyContinue
    if ($cmd) { $trainerPy = $cmd.Source }
}

if (-not $trainerPy) {
    Write-Error "mlagents Python을 찾지 못했습니다. README_NEW_PC_SETUP.md의 Conda 환경 생성 단계를 먼저 실행해 주세요."
    exit 1
}

Write-Host "감지된 Trainer Python: $trainerPy" -ForegroundColor Green

$cfg = [ordered]@{
    python        = $trainerPy
    trainerPython = $trainerPy
    torchVendor   = ""
}
$cfg | ConvertTo-Json -Depth 3 | Set-Content -Path $RuntimeJson -Encoding UTF8
Write-Host "runtime.json 업데이트 완료: $RuntimeJson" -ForegroundColor Cyan

Write-Host "CUDA 및 ML-Agents 연결 점검 실행 중..." -ForegroundColor Yellow
& $trainerPy -B $TrainPy --check
if ($LASTEXITCODE -eq 0) {
    Write-Host "`n[성공] 새 PC 학습 환경 점검이 완료되었습니다!" -ForegroundColor Green
} else {
    Write-Warning "점검 중 오류가 발생했습니다. mlagents 환경에 PyTorch 및 ml-agents 패키지가 설치되었는지 확인해 주세요."
}
