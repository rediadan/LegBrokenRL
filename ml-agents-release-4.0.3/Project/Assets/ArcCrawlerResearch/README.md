# Three-joint Crawler and stepped terrain

This is a separate research environment built from the Unity ML-Agents 4.0.3 Crawler prefab. The original Crawler scene, prefab, and pretrained model are not modified. It is not the ARC Raiders codebase or an exact reproduction of its controller.

Each of the four legs has its original upper and lower configurable joints plus a new actuated distal joint and foot. The new policy observes 218 values, including a 5x5 local terrain height map and 12 joint-failure flags, and outputs 28 continuous values: 16 joint target-angle controls and 12 drive strengths. The old walking model is incompatible with these dimensions; the new behavior starts untrained.

The target is on the far side of three solid steps. A successful strike requires actual collision of an operational distal foot with its own arena's target above the speed and impulse thresholds. A failed motor has zero spring, damper and force. `fault_probability` controls the fraction of training episodes with one sampled disabled joint. Two or more simultaneous failures can be set through `ForcedFaultMask` for separate evaluation; they are not automatically represented by the default training distribution.

The PPO and SAC configuration files define an adaptive, reward-based curriculum for increasing step height, starting with low steps. PPO is retained as a familiar baseline; an optional SAC config is provided because Embark's 2022 presentation explicitly describes SAC for its Lizzie locomotion example. Reward thresholds and physical parameters are initial experiment settings and must be validated empirically. Adaptive difficulty, sensor choices, this goal and reward design are our implementation, not Embark's released code.

References: https://media.gdcvault.com/GDC%2B2022/Speaker%2BSlides/WalkLizzieWalk_delValSantos_Jorge.pdf and https://medium.com/embarkstudios/transforming-animation-with-machine-learning-27ac694590c
