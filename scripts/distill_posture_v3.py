import copy
import hashlib
import json
import logging
import re
import sys
import time
from pathlib import Path

PROJECT_DIR = Path(__file__).resolve().parents[1] / "ml-agents-release-4.0.3/Project"
runtime = json.loads((PROJECT_DIR / "Tools/GoldSpider/runtime.json").read_text(encoding="utf-8"))
if runtime.get("torchVendor"):
    sys.path.insert(0, runtime["torchVendor"])

logging.getLogger("mlagents_envs").setLevel(logging.ERROR)

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F
from mlagents_envs.environment import UnityEnvironment
from mlagents_envs.base_env import ActionTuple
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
from mlagents_envs.side_channel.environment_parameters_channel import EnvironmentParametersChannel
from mlagents_envs.side_channel.stats_side_channel import StatsSideChannel

RESULTS = PROJECT_DIR / "results"
INTACT_OUTER_CKPT = RESULTS / "GoldSpiderStomp8_PhysX_SupportOn_20261127_093506_64da9d70/GoldSpiderStompPPO/GoldSpiderStompPPO-2000011.pt"
L14_RUN_DIR = RESULTS / "GoldSpiderStomp8_PhysX_Damage_YawAlign_DenseStomp_Mix0_Legs14_Posture_SupportOn_20261207_211126_751c818a/GoldSpiderStompPPO"
POSTURE_DMG_CKPT = RESULTS / "GoldSpiderStomp8_PhysX_Damage_YawAlign_DenseStomp_Move12_Posture_SupportOn_20261207_142414_f1545e5f/GoldSpiderStompPPO/GoldSpiderStompPPO-2000022.pt"

# Brand-new directory; never touches existing preserved_bundle or PostureV2!
OUT_DIR = RESULTS / "GoldSpiderStomp8_PhysX_DistilledSinglePolicy_PostureV3_20261207/GoldSpiderStompPPO"
OUT_CKPT = OUT_DIR / "GoldSpiderStompPPO-DistilledPostureV3.pt"
OUT_LOG = OUT_DIR / "distill_posture_v3_log.json"

LEG_GROUPS_ALL = [
    [0, 1, 0, 1, 0, 1, 0, 1],
    [2, 3, 2, 3, 2, 3, 2, 3],
    [4, 5, 4, 5, 4, 5, 4, 5],
]
LEG_GROUPS_OUTER = [
    [0, 2, 3, 5, 0, 2, 3, 5],
    [5, 3, 2, 0, 5, 3, 2, 0],
]
LEG_GROUPS_L14 = [
    [1, 4, 1, 4, 1, 4, 1, 4],
    [4, 1, 4, 1, 4, 1, 4, 1],
]


def find_latest_ckpt(run_dir: Path) -> Path:
    best_step = -1
    best_path = None
    for p in run_dir.glob("GoldSpiderStompPPO-*.pt"):
        m = re.search(r"-(\d+)\.pt$", p.name)
        if m:
            step = int(m.group(1))
            if step > best_step:
                best_step = step
                best_path = p
    if best_path is None:
        raise FileNotFoundError(f"No checkpoint found in {run_dir}")
    return best_path


class StudentMLP(nn.Module):
    """Exact 256x2 Swish MLP matching ML-Agents GoldSpiderStompPPO architecture (431->256->256->24)."""

    def __init__(self):
        super().__init__()
        self.l0 = nn.Linear(431, 256)
        self.l2 = nn.Linear(256, 256)
        self.mu = nn.Linear(256, 24)

    def forward(self, x: torch.Tensor) -> torch.Tensor:
        x = F.silu(self.l0(x))
        x = F.silu(self.l2(x))
        return self.mu(x)

    @torch.no_grad()
    def act_np(self, obs_np: np.ndarray, device: torch.device, noise_std: float = 0.0) -> np.ndarray:
        x = torch.from_numpy(obs_np).float().to(device)
        mu = self.forward(x)
        act = torch.clamp(mu, -3.0, 3.0) / 3.0
        if noise_std > 0.0:
            act = torch.clamp(act + torch.randn_like(act) * noise_std, -1.0, 1.0)
        return act.cpu().numpy()


def load_teacher(path: Path, device: torch.device) -> StudentMLP:
    p = torch.load(path, map_location="cpu", weights_only=False)["Policy"]
    m = StudentMLP().to(device)
    with torch.no_grad():
        m.l0.weight.copy_(p["network_body._body_endoder.seq_layers.0.weight"].float())
        m.l0.bias.copy_(p["network_body._body_endoder.seq_layers.0.bias"].float())
        m.l2.weight.copy_(p["network_body._body_endoder.seq_layers.2.weight"].float())
        m.l2.bias.copy_(p["network_body._body_endoder.seq_layers.2.bias"].float())
        m.mu.weight.copy_(p["action_model._continuous_distribution.mu.weight"].float())
        m.mu.bias.copy_(p["action_model._continuous_distribution.mu.bias"].float())
    m.eval()
    return m


def save_student_checkpoint(student: StudentMLP, template_path: Path, out_path: Path):
    ckpt = torch.load(template_path, map_location="cpu", weights_only=False)
    p = ckpt["Policy"]
    p["network_body._body_endoder.seq_layers.0.weight"] = student.l0.weight.detach().cpu().clone()
    p["network_body._body_endoder.seq_layers.0.bias"] = student.l0.bias.detach().cpu().clone()
    p["network_body._body_endoder.seq_layers.2.weight"] = student.l2.weight.detach().cpu().clone()
    p["network_body._body_endoder.seq_layers.2.bias"] = student.l2.bias.detach().cpu().clone()
    p["action_model._continuous_distribution.mu.weight"] = student.mu.weight.detach().cpu().clone()
    p["action_model._continuous_distribution.mu.bias"] = student.mu.bias.detach().cpu().clone()
    out_path.parent.mkdir(parents=True, exist_ok=True)
    torch.save(ckpt, out_path)
    return hashlib.sha256(out_path.read_bytes()).hexdigest()


@torch.no_grad()
def label_obs_with_3_teachers(
    obs_np: np.ndarray,
    teacher_outer: StudentMLP,
    teacher_l14: StudentMLP,
    teacher_dmg: StudentMLP,
    device: torch.device,
):
    x = torch.from_numpy(obs_np).float().to(device)
    has_leg_sum = x[:, 414:420].sum(dim=1)
    is_intact = has_leg_sum > 5.5

    # Exact target relative horizontal XY at [393:395] and feet [396+3k : 398+3k]
    target_xy = x[:, 393:395].unsqueeze(1)  # [N, 1, 2]
    feet_xy = torch.stack([x[:, 396 + 3 * k : 398 + 3 * k] for k in range(6)], dim=1)  # [N, 6, 2]
    nearest_leg = ((feet_xy - target_xy) ** 2).sum(dim=2).argmin(dim=1)  # [N]

    is_l14 = is_intact & ((nearest_leg == 1) | (nearest_leg == 4))
    is_outer = is_intact & (~is_l14)

    mu_outer = teacher_outer(x)
    mu_l14 = teacher_l14(x)
    mu_dmg = teacher_dmg(x)

    mu = torch.where(is_outer.unsqueeze(1), mu_outer, torch.where(is_l14.unsqueeze(1), mu_l14, mu_dmg))
    # regime: 0 = intact_outer (L0,2,3,5), 1 = intact_l14 (L1,4), 2 = damaged (L0..5)
    regime = torch.where(is_outer, torch.zeros_like(nearest_leg), torch.where(is_l14, torch.ones_like(nearest_leg), torch.full_like(nearest_leg, 2)))
    return mu.cpu().numpy(), regime.cpu().numpy().astype(np.int64)


def train_student(
    obs_list: list,
    mu_list: list,
    regime_list: list,
    weight_list: list,
    device: torch.device,
    init_model: StudentMLP = None,
    epochs: int = 240,
    lr: float = 2.5e-3,
    batch_size: int = 512,
):
    X = torch.from_numpy(np.concatenate(obs_list, axis=0)).float().to(device)
    Y_mu = torch.from_numpy(np.concatenate(mu_list, axis=0)).float().to(device)
    Y_act = torch.clamp(Y_mu, -3.0, 3.0) / 3.0
    R = torch.from_numpy(np.concatenate(regime_list, axis=0)).long().to(device)
    W = torch.from_numpy(np.concatenate(weight_list, axis=0)).float().to(device)

    n = X.shape[0]
    m0 = R == 0  # intact outer (L0,2,3,5)
    m1 = R == 1  # intact L1, L4
    m2 = R == 2  # damaged 5-leg (L0..5)
    n0, n1, n2 = int(m0.sum().item()), int(m1.sum().item()), int(m2.sum().item())

    # Balanced 3-regime gradient mass: 25% intact_outer, 20% intact_l14, 55% damaged
    bal = torch.ones(n, device=device)
    if n0 > 0:
        bal[m0] = 0.25 * n / n0
    if n1 > 0:
        bal[m1] = 0.20 * n / n1
    if n2 > 0:
        bal[m2] = 0.55 * n / n2
    W = W * bal

    perm = torch.randperm(n, device=device)
    n_val = max(1, int(0.1 * n))
    val_idx, tr_idx = perm[:n_val], perm[n_val:]

    model = StudentMLP().to(device)
    if init_model is not None:
        model.load_state_dict(copy.deepcopy(init_model.state_dict()))
    model.train()

    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-5)
    sched = torch.optim.lr_scheduler.CosineAnnealingLR(opt, T_max=epochs, eta_min=1e-5)

    n_tr = tr_idx.shape[0]
    for _ in range(epochs):
        shuf = tr_idx[torch.randperm(n_tr, device=device)]
        for start in range(0, n_tr, batch_size):
            idx = shuf[start : start + batch_size]
            pred_mu = model(X[idx])
            pred_act = torch.clamp(pred_mu, -3.0, 3.0) / 3.0
            loss_act = ((pred_act - Y_act[idx]) ** 2).mean(dim=1)
            loss_mu = ((pred_mu - Y_mu[idx]) ** 2).mean(dim=1)
            loss = ((loss_act + 0.15 * loss_mu) * W[idx]).mean()
            opt.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 2.0)
            opt.step()
        sched.step()

    model.eval()
    with torch.no_grad():
        val_pred_mu = model(X[val_idx])
        val_pred_act = torch.clamp(val_pred_mu, -3.0, 3.0) / 3.0
        val_err = (val_pred_act - Y_act[val_idx]).abs()
        vr = R[val_idx]
        mae_all = float(val_err.mean().item())
        mae_0 = float(val_err[vr == 0].mean().item()) if (vr == 0).any() else -1.0
        mae_1 = float(val_err[vr == 1].mean().item()) if (vr == 1).any() else -1.0
        mae_2 = float(val_err[vr == 2].mean().item()) if (vr == 2).any() else -1.0
    print(
        f"  [CUDA Train] N={n} (outer={n0}, l14={n1}, dmg={n2}) | "
        f"val MAE: all={mae_all:.4f} (outer={mae_0:.4f}, l14={mae_1:.4f}, dmg={mae_2:.4f})",
        flush=True,
    )
    return model, {
        "n": n,
        "n_outer": n0,
        "n_l14": n1,
        "n_dmg": n2,
        "val_mae_all": mae_all,
        "val_mae_outer": mae_0,
        "val_mae_l14": mae_1,
        "val_mae_dmg": mae_2,
    }


def main():
    t0 = time.time()
    torch.manual_seed(42)
    np.random.seed(42)
    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")

    l14_ckpt = find_latest_ckpt(L14_RUN_DIR)
    print(f"Device: {device}", flush=True)
    print(f"  Teacher 0 (Intact Outer L0/2/3/5): {INTACT_OUTER_CKPT.name}", flush=True)
    print(f"  Teacher 1 (Intact Middle L1/4):    {l14_ckpt.name}", flush=True)
    print(f"  Teacher 2 (Damaged 5-Leg L0..5):   {POSTURE_DMG_CKPT.name}", flush=True)

    teacher_outer = load_teacher(INTACT_OUTER_CKPT, device)
    teacher_l14 = load_teacher(l14_ckpt, device)
    teacher_dmg = load_teacher(POSTURE_DMG_CKPT, device)

    engine = EngineConfigurationChannel()
    params = EnvironmentParametersChannel()
    stats = StatsSideChannel()
    engine.set_configuration_parameters(time_scale=15.0, capture_frame_rate=0)

    def set_params(break_prob: float, speed: float, legs: list, seed_base: int):
        is_dmg = break_prob > 0.5
        params.set_float_parameter("gold_expected_arenas", 8.0)
        params.set_float_parameter("gold_native_stomp_damage", 1.0)
        params.set_float_parameter("gold_damage_curriculum", 0.0)
        params.set_float_parameter("gold_damage_fixed_lesson", -1.0)
        params.set_float_parameter("gold_damage_yaw_align", 1.0 if is_dmg else 0.0)
        params.set_float_parameter("gold_damage_dense_stomp", 1.0 if is_dmg else 0.0)
        params.set_float_parameter("gold_posture_polish", 1.0 if is_dmg else 0.0)
        params.set_float_parameter("gold_damage_break_probability", float(break_prob))
        params.set_float_parameter("gold_damage_target_speed", float(speed))
        params.set_float_parameter("gold_turn_only", 0.0)
        params.set_float_parameter("gold_damage_yaw_reward_per_rad", 1.2)
        params.set_float_parameter("gold_damage_yaw_aligned_bonus", 0.6)
        params.set_float_parameter("gold_damage_idle_cost_per_sec", 0.08 if is_dmg else 0.0)
        params.set_float_parameter("gold_damage_approach_cap", 1.5 if is_dmg else 0.5)
        params.set_float_parameter("gold_imitation_weight", 0.5)
        params.set_float_parameter("gold_support_stability_bonus", 0.1)
        params.set_float_parameter("gold_focus_leg", -1.0)
        params.set_float_parameter("gold_focus_leg_prob", 0.0)
        params.set_float_parameter("gold_max_decisions", 360.0)
        for lane in range(8):
            params.set_float_parameter(f"gold_strike_seed_{lane}", float(seed_base + lane * 997))
            params.set_float_parameter(f"gold_player_spawn_leg_{lane}", float(legs[lane]))

    set_params(0.0, 0.0, LEG_GROUPS_OUTER[0], 100001)
    print("LISTENING_ON_5004", flush=True)
    env = UnityEnvironment(file_name=None, base_port=5004, side_channels=[engine, params, stats], timeout_wait=180)

    obs_buf, mu_buf, regime_buf, weight_buf = [], [], [], []
    log_info = {
        "teacher_outer": str(INTACT_OUTER_CKPT),
        "teacher_l14": str(l14_ckpt),
        "teacher_dmg": str(POSTURE_DMG_CKPT),
        "rounds": [],
    }
    first_reset = True

    def collect_batch(
        policy: StudentMLP,
        break_prob: float,
        speed: float,
        leg_groups: list,
        seed_sets: list,
        noise_std: float,
        sample_weight: float,
        keep_prebreak: bool,
        tag: str,
    ):
        nonlocal first_reset
        bname = list(env.behavior_specs.keys())[0]
        collected = 0
        hits_sum = 0.0
        eps_cnt = 0
        for seed_base in seed_sets:
            for g_idx, legs in enumerate(leg_groups):
                if not first_reset:
                    set_params(break_prob, speed, legs, seed_base + g_idx * 10007)
                    env.reset()
                    stats.get_and_reset_stats()
                first_reset = False

                done_agents = set()
                batch_obs = []
                for _ in range(420):
                    dec, term = env.get_steps(bname)
                    if len(term) > 0:
                        for aid in term.agent_id:
                            done_agents.add(int(aid))
                    if len(done_agents) >= 8:
                        break
                    if len(dec) > 0:
                        obs_now = dec.obs[0]
                        active_mask = np.array([int(aid) not in done_agents for aid in dec.agent_id], dtype=bool)
                        if active_mask.any():
                            batch_obs.append(obs_now[active_mask].copy())
                        actions = policy.act_np(obs_now, device, noise_std=noise_std)
                        env.set_actions(bname, ActionTuple(continuous=actions))
                    env.step()

                raw_stats = stats.get_and_reset_stats()
                h_key = "GoldSpiderDamage/AlternateFootHit" if break_prob > 0.5 else "GoldSpiderIntact/HitRate"
                hv = [float(v[0]) for v in raw_stats.get(h_key, [])[:8]]
                hits_sum += sum(hv)
                eps_cnt += len(hv) if hv else 8

                if batch_obs:
                    arr = np.concatenate(batch_obs, axis=0)
                    mu_lbl, reg_lbl = label_obs_with_3_teachers(arr, teacher_outer, teacher_l14, teacher_dmg, device)
                    if not keep_prebreak and break_prob > 0.5:
                        mask = reg_lbl == 2
                        arr, mu_lbl, reg_lbl = arr[mask], mu_lbl[mask], reg_lbl[mask]
                    if len(arr) > 0:
                        obs_buf.append(arr)
                        mu_buf.append(mu_lbl)
                        regime_buf.append(reg_lbl)
                        weight_buf.append(np.full(len(arr), sample_weight, dtype=np.float32))
                        collected += len(arr)
        print(f"  [Collect {tag}] samples={collected} | hit={hits_sum:.0f}/{eps_cnt} ({100*hits_sum/max(1,eps_cnt):.1f}%)", flush=True)
        return {"tag": tag, "samples": collected, "hits": hits_sum, "eps": eps_cnt}

    try:
        env.reset()
        stats.get_and_reset_stats()
        bname = list(env.behavior_specs.keys())[0]
        print("CONNECTED:", bname, flush=True)

        # ROUND 1: 3-Teacher rollouts on disjoint train seeds
        print("\n=== ROUND 1: 3-Teacher Rollouts (Intact Outer + Intact L1/L4 + Damaged Move12_Posture) ===", flush=True)
        r1_a = collect_batch(teacher_outer, 0.0, 0.00, LEG_GROUPS_OUTER, [100001, 130001], noise_std=0.0, sample_weight=1.0, keep_prebreak=True, tag="T_outer_det")
        r1_b = collect_batch(teacher_outer, 0.0, 0.00, LEG_GROUPS_OUTER, [160001], noise_std=0.035, sample_weight=0.8, keep_prebreak=True, tag="T_outer_noisy")
        r1_c = collect_batch(teacher_l14, 0.0, 0.00, LEG_GROUPS_L14, [110001, 140001], noise_std=0.0, sample_weight=1.1, keep_prebreak=True, tag="T_l14_det")
        r1_d = collect_batch(teacher_l14, 0.0, 0.00, LEG_GROUPS_L14, [170001], noise_std=0.035, sample_weight=0.85, keep_prebreak=True, tag="T_l14_noisy")
        r1_e = collect_batch(teacher_dmg, 1.0, 0.12, LEG_GROUPS_ALL, [200001, 230001], noise_std=0.0, sample_weight=1.1, keep_prebreak=False, tag="T_posture012_det")
        r1_f = collect_batch(teacher_dmg, 1.0, 0.12, LEG_GROUPS_ALL, [260001], noise_std=0.035, sample_weight=0.85, keep_prebreak=False, tag="T_posture012_noisy")
        r1_g = collect_batch(teacher_dmg, 1.0, 0.00, LEG_GROUPS_ALL, [290001], noise_std=0.0, sample_weight=1.0, keep_prebreak=False, tag="T_posture000_det")

        student_v1, m1 = train_student(obs_buf, mu_buf, regime_buf, weight_buf, device, epochs=240, lr=2.5e-3)
        log_info["rounds"].append({"round": 1, "collect": [r1_a, r1_b, r1_c, r1_d, r1_e, r1_f, r1_g], "train": m1})

        # ROUND 2: DAgger Round 1 (Student v1 on-policy across all 6 intact + all 6 broken legs)
        print("\n=== ROUND 2: DAgger On-Policy Rollouts (Student v1) ===", flush=True)
        r2_a = collect_batch(student_v1, 0.0, 0.00, LEG_GROUPS_ALL, [310001, 340001], noise_std=0.0, sample_weight=1.8, keep_prebreak=True, tag="D1_intact_all6")
        r2_b = collect_batch(student_v1, 1.0, 0.12, LEG_GROUPS_ALL, [370001, 400001], noise_std=0.0, sample_weight=2.0, keep_prebreak=True, tag="D1_dmg012_midbreak")
        r2_c = collect_batch(student_v1, 1.0, 0.00, LEG_GROUPS_ALL, [430001], noise_std=0.0, sample_weight=1.6, keep_prebreak=True, tag="D1_dmg000_midbreak")

        student_v2, m2 = train_student(obs_buf, mu_buf, regime_buf, weight_buf, device, init_model=student_v1, epochs=240, lr=1.5e-3)
        log_info["rounds"].append({"round": 2, "collect": [r2_a, r2_b, r2_c], "train": m2})

        # ROUND 3: DAgger Round 2 (Student v2 polish across intact all6, intact L14, and damaged 0.12)
        print("\n=== ROUND 3: DAgger Polish Rollouts (Student v2) ===", flush=True)
        r3_a = collect_batch(student_v2, 0.0, 0.00, LEG_GROUPS_ALL, [510001], noise_std=0.0, sample_weight=2.0, keep_prebreak=True, tag="D2_intact_all6")
        r3_b = collect_batch(student_v2, 0.0, 0.00, LEG_GROUPS_L14, [525001], noise_std=0.0, sample_weight=2.2, keep_prebreak=True, tag="D2_intact_l14")
        r3_c = collect_batch(student_v2, 1.0, 0.12, LEG_GROUPS_ALL, [540001, 570001], noise_std=0.0, sample_weight=2.5, keep_prebreak=True, tag="D2_dmg012_midbreak")

        student_v3, m3 = train_student(obs_buf, mu_buf, regime_buf, weight_buf, device, init_model=student_v2, epochs=320, lr=1.0e-3)
        log_info["rounds"].append({"round": 3, "collect": [r3_a, r3_b, r3_c], "train": m3})

        sha = save_student_checkpoint(student_v3, POSTURE_DMG_CKPT, OUT_CKPT)
        log_info["checkpoint"] = str(OUT_CKPT)
        log_info["sha256"] = sha
        log_info["elapsed_sec"] = round(time.time() - t0, 1)
        OUT_LOG.write_text(json.dumps(log_info, indent=2), encoding="utf-8")
        print(f"\nDISTILL_V3_DONE in {log_info['elapsed_sec']}s -> {OUT_CKPT} (SHA-256: {sha})", flush=True)
    finally:
        env.close()


if __name__ == "__main__":
    main()
