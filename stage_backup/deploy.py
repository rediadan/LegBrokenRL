"""Install the staged native environment into the already-open project."""
import hashlib
import json
import shutil
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROJECT = HERE.parent / "ml-agents-release-4.0.3/Project"
STAGE = HERE / "stage"
RECEIPT = HERE / "installed.json"
ORIGINAL = {
    "Assets/GoldSpider/Runtime/GoldSpiderStrikeReward.cs":"b79924d013b2abe433a9ef0a45c4b16333c92b48eaf9adb73ab6a23032ff9a3a",
    "Assets/GoldSpider/Runtime/GoldSpiderVisuals.cs":"3011d18ee558aafba788cf483cc1a0a745a2c836974544171041e9364c56e07b",
    "Tools/GoldSpider/Stomp/train.py":"b1bb8dbf74be897a7e5ec96ae98a0ff2d6940bbae5b9fed7b12721cd4728a2e0",
    "Tools/GoldSpider/Stomp/training.yaml":"f4faf357b8ee1dd4c03a11d67b1a21c60b6134997602a51cb67b434a227bbfb9",
}

def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()

def install():
    known = json.loads(RECEIPT.read_bytes()) if RECEIPT.exists() else {}
    assert (PROJECT / "Assets/GoldSpider/Scenes/GoldSpiderStomp16.unity").is_file()
    updates = []
    for source in sorted(STAGE.rglob("*")):
        if not source.is_file() or source.suffix == ".meta" or "__pycache__" in source.parts:
            continue
        relative = source.relative_to(STAGE).as_posix()
        assert relative in ORIGINAL or relative.startswith("Assets/GoldSpider/NativePhysics/")
        dest = PROJECT / relative
        latest = digest(source)
        if dest.exists():
            previous = digest(dest)
            if previous == latest:
                continue
            if previous not in (known.get(relative), ORIGINAL.get(relative)):
                raise RuntimeError(f"Live file has a change outside this installation: {relative}")
        updates.append((source, dest, relative, latest))
    for source, dest, relative, latest in updates:
        if relative in ORIGINAL:
            backup = HERE / "before" / relative
            if not backup.exists():
                backup.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(dest, backup)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, dest)
        assert digest(dest) == latest
        known[relative] = latest
        RECEIPT.write_text(json.dumps(known, indent=2), encoding="utf-8")
        print(relative)

if __name__ == "__main__":
    install()
