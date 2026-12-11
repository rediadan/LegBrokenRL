using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    // Per-arena reward state. The shared clip describes one foot in target-relative
    // coordinates and contains no leg labels. Physics always decides the actual hit.
    public sealed class GoldSpiderMotionImitation
    {
        [Serializable] sealed class Sample
        {
            public float forward, lateral, lift, height, upright;
            public Vector3 Position => new Vector3(forward, lateral, lift);
        }
        [Serializable] sealed class Clip { public string kind; public int hz; public Sample[] swing, recovery; }

        struct Track
        {
            public Vector3 last, anchor, lastLocal;
            public Vector2 direction;
            public bool supported, initialized;
            public int phase;
            public float quality;
            public float takeoffHeight;
            public bool qualifiedLift;

            public void Begin(Vector3 foot, Vector3 target, bool stomp)
            {
                anchor = foot;
                takeoffHeight = foot.z - target.z;
                qualifiedLift = false;
                Vector2 aim = new Vector2(target.x - foot.x, target.y - foot.y);
                direction = aim.normalized;
                if (stomp && direction == Vector2.zero) direction = Vector2.right;
                phase = direction == Vector2.zero ? 0 : 1;
                lastLocal = Vector3.zero;
                quality = 0f;
            }

            public float Match(Vector3 foot, float height, float up, Sample[] clip, bool swing)
            {
                Vector3 delta = foot - anchor;
                Vector3 local = new Vector3(direction.x * delta.x + direction.y * delta.y,
                    Mathf.Abs(direction.x * delta.y - direction.y * delta.x), delta.z);
                Vector3 step = local - lastLocal;
                Sample target = clip[phase];
                Vector3 referenceStep = target.Position - clip[phase - 1].Position;
                // Both trajectories are sampled at 30 Hz. Step differences measure velocity error.
                float error = (local - target.Position).sqrMagnitude / (.13f * .13f)
                    + (step - referenceStep).sqrMagnitude / (.09f * .09f)
                    + Mathf.Pow((height - target.height) / .24f, 2f)
                    + Mathf.Pow((up - target.upright) / .16f, 2f);
                float similarity = Mathf.Exp(-error);
                if (swing)
                    similarity *= Mathf.Clamp01(local.magnitude / Mathf.Max(.012f, target.Position.magnitude));
                lastLocal = local;
                phase++;
                return similarity;
            }
        }

        static Clip originalClip, stompClip;
        Clip reference;
        bool stomp;
        readonly Track[] feet = new Track[6];
        Track recovery;
        Vector3 previousTarget;
        float weight, bestSwing, postSum, requiredLift;
        int hitter;
        public float Bonus { get; private set; }
        public float Total { get; private set; }
        public float Weight => weight;

        public void Reset(float value, bool useStomp = false, float minimumLift = .07f)
        {
            if (!float.IsFinite(value) || value < 0f) throw new ArgumentOutOfRangeException(nameof(value));
            stomp = useStomp;
            if (stomp && (!float.IsFinite(minimumLift) || minimumLift <= 0f))
                throw new ArgumentOutOfRangeException(nameof(minimumLift));
            requiredLift = minimumLift;
            reference = stomp ? stompClip : originalClip;
            if (value > 0f && reference == null)
            {
                string path = stomp ? "GoldSpider/StompMotionImitation" : "GoldSpider/MotionImitation";
                var file = Resources.Load<TextAsset>(path);
                if (!file) throw new InvalidOperationException("Missing motion reference at " + path);
                var clip = JsonUtility.FromJson<Clip>(file.text);
                if (clip == null || clip.hz != 30 || clip.swing == null || clip.swing.Length < 2 ||
                    clip.recovery == null || clip.recovery.Length < 2 || (stomp && clip.kind != "intact_stationary_stomp"))
                    throw new InvalidOperationException("Incomplete or mismatched motion reference at " + path);
                reference = clip;
                if (stomp) stompClip = clip; else originalClip = clip;
            }
            weight = value;
            Bonus = Total = bestSwing = postSum = 0f;
            hitter = -1;
            recovery = default;
            Array.Clear(feet, 0, feet.Length);
        }

        static Vector3 Read(JArray values, int index) =>
            new Vector3((float)values[index], (float)values[index+1], (float)values[index+2]);

        public void Observe(JArray values, JObject metrics)
        {
            Bonus = 0f;
            if (weight == 0f) return;
            Vector3 target = Read(values, 393);
            float height = (float)metrics["standingHeightRatio"], up = (float)metrics["upright"];
            bool hitNow = (bool)metrics["hit"];
            bool hasHit = (bool)metrics["hasHit"];
            for (int i = 0; i < feet.Length; i++)
            {
                if ((float)values[414+i] < .5f) { feet[i] = default; continue; }
                ref Track f = ref feet[i];
                Vector3 pos = Read(values, 396 + 3*i);
                bool down = (float)values[422+i] > .5f;
                if (!hasHit || hitNow)
                {
                    if (f.initialized && f.supported && !down) f.Begin(f.last, previousTarget, stomp);
                    // The physics hit may precede ground contact within the same 30 Hz decision.
                    // Keep the impact sample even when the pad is grounded by the end of that step.
                    if (down && !(stomp && hitNow && i == (int)metrics["hitLeg"])) f.phase = 0;
                    if (f.phase > 0 && f.phase < reference.swing.Length)
                    {
                        f.quality += f.Match(pos, height, up, reference.swing, true) / (reference.swing.Length - 1);
                        // Subtract the fixed target height to cancel changes in the observation's torso origin.
                        // Initial settling can toggle a support bit without raising a foot meaningfully.
                        if (stomp && pos.z - target.z - f.takeoffHeight >= requiredLift) f.qualifiedLift = true;
                        bool validStrike = hitNow && i == (int)metrics["hitLeg"];
                        if (!stomp || f.qualifiedLift || validStrike) bestSwing = Mathf.Max(bestSwing, f.quality);
                    }
                }
                if (hitNow && i == (int)metrics["hitLeg"])
                {
                    hitter = i;
                    recovery.Begin(pos, target, stomp);
                }
                else if (i == hitter && hasHit && recovery.phase > 0 && recovery.phase < reference.recovery.Length)
                    postSum += recovery.Match(pos, height, up, reference.recovery, false) / (reference.recovery.Length - 1);
                f.last = pos;
                f.supported = down;
                f.initialized = true;
            }
            previousTarget = target;
            // The last portion requires the surviving hitter to replant and the game's
            // sustained stability test to pass. Repeating a swing cannot stack credit.
            bool survivingHit = hitter >= 0 && (float)values[414+hitter] > .5f;
            float settled = survivingHit && (bool)metrics["strikingFootReplanted"] && (bool)metrics["recovered"] ? 1f : 0f;
            float score = weight * (.4f*Mathf.Clamp01(bestSwing) + .4f*Mathf.Clamp01(postSum) + .2f*settled);
            Bonus = Mathf.Max(0f, score - Total);
            Total += Bonus;
        }
    }
}

