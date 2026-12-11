"""Train the stomp policy on varied targets near each foot in eight native Unity arenas by default."""

import argparse
from datetime import datetime
import hashlib
import importlib.util
import json
import math
from pathlib import Path
import sys
import tempfile
from uuid import uuid4


HERE = Path(__file__).resolve().parent
TOOLS = HERE.parent
PROJECT = TOOLS.parents[1]
PORT = 5004
SCENE = "Assets/GoldSpider/Scenes/GoldSpiderStomp16.unity"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Check the config and CUDA without opening a trainer.")
    initial = parser.add_mutually_exclusive_group()
    initial.add_argument("--initialize-from", metavar="RUN_ID", help="Start this new run with weights from a previous run.")
    initial.add_argument("--checkpoint", type=Path, metavar="FILE.pt", help="Initialize from this exact ML-Agents checkpoint. Relative paths start at the Unity project.")
    parser.add_argument("--support-stability", choices=("off", "on"), help="Override the native stomp support bonus cap (0 or 0.1). Default: use RewardObject.")
    parser.add_argument("--seed", type=int, help="ML-Agents training seed for matched comparisons.")
    parser.add_argument("--arenas", type=int, choices=(8, 16), help="Native arena count (default: 8). The legacy scene has 16.")
    parser.add_argument("--damaged-stomp", action="store_true", help="Use the eight-arena PhysX task with one broken leg and a moving target.")
    parser.add_argument("--damage-curriculum", action="store_true", help="Start with a nearby target and advance on actual alternate-foot hits.")
    parser.add_argument("--damage-fixed-lesson", type=int, choices=range(4), help="Keep one damage curriculum lesson fixed for a comparison.")
    parser.add_argument("--damage-yaw-align", action="store_true", help="Keep the broken-leg target stationary and reward torso yaw alignment + alternate-foot strike.")
    parser.add_argument("--dense-stomp", action="store_true", help="Enable 3-stage dense stomp shaping (lift -> airborne aim -> committed descent) on top of damaged stomp.")
    parser.add_argument("--turn-only", action="store_true", help="Train a dedicated TurnBrain: no attack rewards, probabilistic mid-episode leg break, and procedural-animation imitation.")
    parser.add_argument("--break-probability", type=float, default=None, help="Per-episode leg break probability (default: 0.45 for --turn-only, 1.0 for --damaged-stomp; e.g. 0.70 mixes 70%% damaged + 30%% intact).")
    parser.add_argument("--turn-imitation-weight", type=float, default=0.5, help="Turn-gated procedural imitation reward weight per second for --turn-only (default: 0.5).")
    parser.add_argument("--max-steps", type=int, help="Override PPO max_steps from training.yaml.")
    parser.add_argument("--beta", type=float, help="Override PPO entropy regularization beta from training.yaml.")
    parser.add_argument("--reset-action-std", type=float, metavar="LOG_SIGMA", help="Clone --checkpoint to a temp init file with Policy log_sigma reset to LOG_SIGMA (e.g. -0.15) without modifying the source checkpoint.")
    parser.add_argument("--focus-leg", type=int, choices=range(6), help="Oversample one weak spawn/broken leg (0..5) during training.")
    parser.add_argument("--focus-leg-prob", type=float, default=0.35, help="Exact sampling probability for --focus-leg (default: 0.35; other 5 legs share 1-p equally).")
    parser.add_argument("--arena-legs", type=str, metavar="L0,L1,...", help="Comma-separated fixed spawn leg (0..5) per arena, e.g. 1,4,1,4,1,4,1,4.")
    parser.add_argument("--target-speed", type=float, metavar="MPS", help="Override moving target speed in m/s (e.g. 0.06 or 0.12) for --damaged-stomp (works with --damage-yaw-align --dense-stomp).")
    parser.add_argument("--posture-polish", action="store_true", help="Enable posture & gait polish shaping (5-leg pentapod turn prior, 4-foot stance support, excess-lift cap, smoothness, post-hit neutral recovery).")
    physics = parser.add_mutually_exclusive_group()
    physics.add_argument("--unity-physics", dest="unity_physics", action="store_true", help="Use the native Unity PhysX scene (default).")
    physics.add_argument("--legacy-physics", dest="unity_physics", action="store_false", help="Use the previous external-physics comparison scene.")
    parser.set_defaults(unity_physics=True)
    args = parser.parse_args()
    arena_count = args.arenas or (8 if args.unity_physics else 16)
    if args.damaged_stomp and (not args.unity_physics or arena_count != 8):
        parser.error("--damaged-stomp requires the eight-arena native physics scene.")
    if (args.damage_curriculum or args.damage_fixed_lesson is not None or args.damage_yaw_align or args.turn_only) and not args.damaged_stomp:
        parser.error("Damage curriculum, yaw-align, and --turn-only options require --damaged-stomp.")
    if sum(bool(flag) for flag in (args.damage_curriculum, args.damage_fixed_lesson is not None, args.damage_yaw_align, args.turn_only)) > 1:
        parser.error("Choose only one of --damage-curriculum, --damage-fixed-lesson, --damage-yaw-align, or --turn-only.")
    if args.dense_stomp and (not args.damaged_stomp or args.turn_only):
        parser.error("--dense-stomp requires --damaged-stomp and cannot be combined with --turn-only.")
    break_prob = (0.45 if args.turn_only else 1.0) if args.break_probability is None else args.break_probability
    if not (0.0 <= break_prob <= 1.0):
        parser.error("--break-probability must be between 0.0 and 1.0.")
    if args.turn_imitation_weight < 0.0:
        parser.error("--turn-imitation-weight must be non-negative.")
    if args.max_steps is not None and args.max_steps <= 0:
        parser.error("--max-steps must be positive.")
    if args.beta is not None and args.beta < 0:
        parser.error("--beta must be non-negative.")
    if args.reset_action_std is not None and args.checkpoint is None:
        parser.error("--reset-action-std requires --checkpoint.")
    if not (0.0 <= args.focus_leg_prob <= 1.0):
        parser.error("--focus-leg-prob must be between 0.0 and 1.0.")
    arena_legs = None
    if args.arena_legs is not None:
        arena_legs = [int(tok.strip()) for tok in args.arena_legs.split(",") if tok.strip() != ""]
        if len(arena_legs) != arena_count or any(l < 0 or l > 5 for l in arena_legs):
            parser.error(f"--arena-legs must list {arena_count} leg indices in 0..5.")
    if args.target_speed is not None:
        if args.target_speed < 0.0:
            parser.error("--target-speed must be non-negative.")
        if not args.damaged_stomp or args.turn_only:
            parser.error("--target-speed requires --damaged-stomp and cannot be combined with --turn-only.")
    if not args.unity_physics and arena_count != 16:
        parser.error("The legacy physics scene contains 16 arenas.")
    if args.support_stability is not None and not args.unity_physics:
        parser.error("--support-stability requires the native Unity physics scene.")
    checkpoint = None
    if args.checkpoint is not None:
        checkpoint = (PROJECT / args.checkpoint).resolve()
        if checkpoint.suffix.lower() != ".pt" or not checkpoint.is_file():
            parser.error(f"Expected an existing ML-Agents .pt checkpoint: {checkpoint}")
    runtime = json.loads((TOOLS / "runtime.json").read_text(encoding="utf-8"))
    if runtime.get("torchVendor"):
        sys.path.insert(0, runtime["torchVendor"])
    if importlib.util.find_spec("pkg_resources") is None:
        bundled = Path(sys.prefix) / "Lib/ensurepip/_bundled"
        wheel = next(iter(sorted(bundled.glob("setuptools-*.whl"), reverse=True)), None)
        if wheel:
            sys.path.insert(0, str(wheel))

    from mlagents.trainers.learn import parse_command_line, run_cli
    from mlagents.trainers.settings import EngineSettings, EnvironmentParameterSettings
    from mlagents.torch_utils import torch

    config = HERE / "training.yaml"
    results = PROJECT / "results"
    prefix = f"GoldSpiderStomp{arena_count}_PhysX_" if args.unity_physics else "GoldSpiderStomp16_NearFoot_"
    if args.damaged_stomp:
        if args.turn_only:
            prefix += f"TurnOnly_Break{int(round(break_prob * 100))}_"
        else:
            prefix += "Damage_"
            if args.damage_yaw_align:
                prefix += "YawAlign_"
            elif args.damage_curriculum:
                prefix += "Curriculum_"
            elif args.damage_fixed_lesson is not None:
                prefix += f"Lesson{args.damage_fixed_lesson}_"
            if args.dense_stomp:
                prefix += "DenseStomp_"
            if args.target_speed is not None and args.target_speed > 0.0:
                prefix += f"Move{int(round(args.target_speed * 100)):02d}_"
            if break_prob < 1.0:
                prefix += f"Mix{int(round(break_prob * 100))}_"
            if arena_legs is not None:
                uniq = "".join(str(x) for x in sorted(set(arena_legs)))
                prefix += f"Legs{uniq}_"
            if args.posture_polish:
                prefix += "Posture_"
    if args.support_stability is not None:
        prefix += "Support" + args.support_stability.title() + "_"
    scene = f"Assets/GoldSpider/Scenes/GoldSpiderStomp{arena_count}Native.unity" if args.unity_physics else SCENE
    if args.damaged_stomp:
        scene = "Assets/GoldSpider/Scenes/GoldSpiderStomp8DamageNative.unity"
    if args.unity_physics and not (PROJECT / scene).is_file():
        raise FileNotFoundError(scene)
    run = prefix + datetime.now().strftime("%Y%m%d_%H%M%S") + "_" + uuid4().hex[:8]
    arguments = [
        str(config), "--run-id", run, "--results-dir", str(results),
        "--base-port", str(PORT), "--torch-device", "cuda", "--timeout-wait", "180",
    ]
    if args.initialize_from:
        arguments.extend(["--initialize-from", args.initialize_from])
    if args.seed is not None:
        arguments.extend(["--seed", str(args.seed)])
    options = parse_command_line(arguments)
    if args.unity_physics:
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            {"gold_native_stomp_damage": float(args.damaged_stomp)}, EnvironmentParameterSettings))
    if args.damaged_stomp:
        damage_params = {
            "gold_damage_curriculum": float(args.damage_curriculum),
            "gold_damage_fixed_lesson": float(-1 if args.damage_fixed_lesson is None else args.damage_fixed_lesson),
            "gold_damage_yaw_align": float(args.damage_yaw_align),
            "gold_damage_dense_stomp": float(args.dense_stomp),
            "gold_posture_polish": float(args.posture_polish),
            "gold_turn_only": float(args.turn_only),
            "gold_damage_break_probability": float(break_prob),
        }
        if args.target_speed is not None:
            damage_params["gold_damage_target_speed"] = float(args.target_speed)
        if args.damage_yaw_align:
            damage_params.update({
                "gold_damage_yaw_reward_per_rad": 1.2,
                "gold_damage_yaw_aligned_bonus": 0.6,
                "gold_damage_idle_cost_per_sec": 0.08,
                "gold_damage_approach_cap": 1.5,
            })
        elif args.turn_only:
            damage_params.update({
                "gold_turn_imitation_weight": float(args.turn_imitation_weight),
                "gold_turn_max_yaw_rate_deg": 35.0,
                "gold_imitation_weight": 0.0,
                "gold_support_stability_bonus": 0.0,
                "gold_max_decisions": 300.0,
            })
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            damage_params, EnvironmentParameterSettings))
    if arena_count == 16:
        # Keep the original sixteen-arena training configuration available for comparisons.
        options.engine_settings.time_scale = EngineSettings().time_scale
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            {"gold_expected_arenas": float(arena_count)}, EnvironmentParameterSettings))
    behavior = options.behaviors["GoldSpiderStompPPO"]
    if args.max_steps is not None:
        behavior.max_steps = args.max_steps
        if behavior.checkpoint_interval > 0:
            behavior.keep_checkpoints = max(
                behavior.keep_checkpoints,
                math.ceil(behavior.max_steps / behavior.checkpoint_interval) + 1,
            )
    if args.beta is not None:
        behavior.hyperparameters.beta = args.beta
    if checkpoint is not None:
        if args.reset_action_std is not None:
            ckpt_data = torch.load(checkpoint, map_location="cpu", weights_only=False)
            log_sigma_key = "action_model._continuous_distribution.log_sigma"
            if "Policy" not in ckpt_data or log_sigma_key not in ckpt_data["Policy"]:
                raise KeyError(f"Expected {log_sigma_key} in checkpoint Policy state.")
            old_mean = float(ckpt_data["Policy"][log_sigma_key].float().mean().item())
            if not args.check:
                ckpt_data["Policy"][log_sigma_key].fill_(float(args.reset_action_std))
                derived = Path(tempfile.gettempdir()) / f"goldspider_init_{run}.pt"
                torch.save(ckpt_data, derived)
                behavior.init_path = str(derived)
            else:
                behavior.init_path = str(checkpoint)
            print(f"Reset action log_sigma: {old_mean:.3f} -> {args.reset_action_std:.3f} (source checkpoint untouched)", flush=True)
        else:
            behavior.init_path = str(checkpoint)
    cap = None
    if args.support_stability is not None:
        cap = .1 if args.support_stability == "on" else 0.
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            {"gold_support_stability_bonus": cap}, EnvironmentParameterSettings))
    if args.focus_leg is not None:
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            {"gold_focus_leg": float(args.focus_leg), "gold_focus_leg_prob": float(args.focus_leg_prob)},
            EnvironmentParameterSettings))
    if arena_legs is not None:
        options.environment_parameters.update(EnvironmentParameterSettings.structure(
            {f"gold_player_spawn_leg_{idx}": float(leg) for idx, leg in enumerate(arena_legs)},
            EnvironmentParameterSettings))
    ref = PROJECT / "Assets/GoldSpider/Resources/GoldSpider/StompMotionImitation.json"
    if json.loads(ref.read_text(encoding="utf-8"))["kind"] != "intact_stationary_stomp":
        raise ValueError("Expected the stationary stomp reference in " + str(ref))
    if (torch.ones((2, 2), device="cuda") @ torch.ones((2, 2), device="cuda"))[0, 0].item() != 2:
        raise RuntimeError("CUDA matrix check failed.")
    starting_policy = checkpoint or args.initialize_from or "new random policy"
    print(f"Near-foot stomp PPO | initial policy: {starting_policy} | {arena_count} arenas | time scale: {options.engine_settings.time_scale} | {torch.cuda.get_device_name(0)} | port {PORT}", flush=True)
    if checkpoint is not None:
        print(f"Checkpoint SHA-256: {hashlib.sha256(checkpoint.read_bytes()).hexdigest()}", flush=True)
    if args.unity_physics:
        print(f"Support bonus cap: {cap if cap is not None else 'RewardObject'} | seed: {options.env_settings.seed} | training steps: {behavior.max_steps}", flush=True)
    if args.turn_only:
        print(f"TurnBrain mode: no attack rewards | break probability: {break_prob:.0%} | procedural imitation weight: {args.turn_imitation_weight}/s | 300 decisions (10s) multi-turn episodes.", flush=True)
    elif args.damage_yaw_align:
        stomp_note = " + 3-stage dense stomp shaping (+1.20 cap)" if args.dense_stomp else ""
        move_note = f" | moving target {args.target_speed:.2f} m/s" if args.target_speed is not None and args.target_speed > 0.0 else ""
        polish_note = " | posture-polish ON" if args.posture_polish else ""
        mix_note = f" | mixed {break_prob:.0%} damaged + {1.0 - break_prob:.0%} intact" if break_prob < 1.0 else ""
        focus_note = f" | focus leg L{args.focus_leg} ({args.focus_leg_prob:.0%})" if args.focus_leg is not None else ""
        print(f"Damage yaw-align: broken-leg target, body yaw alignment + alternate-foot strike enabled{stomp_note}{move_note}{polish_note}{mix_note}{focus_note}.", flush=True)
    elif args.damage_curriculum:
        print("Damage curriculum: four lessons, advanced only on alternate-foot hit rate.", flush=True)
    elif args.damage_fixed_lesson is not None:
        print(f"Fixed damage lesson: {args.damage_fixed_lesson}", flush=True)
    print(f"Open {scene} in {PROJECT}. Press Play when the trainer says Listening.", flush=True)
    print(f"Results: {results / run}", flush=True)
    if not args.check:
        run_cli(options)


if __name__ == "__main__":
    main()

