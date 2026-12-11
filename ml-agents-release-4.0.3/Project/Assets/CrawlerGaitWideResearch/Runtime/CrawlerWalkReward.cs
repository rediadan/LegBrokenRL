using UnityEngine;

namespace CrawlerGaitWideResearch
{
    /// <summary>
    /// A single shared RewardObject in the scene owns all editable reward values.
    /// Evaluation has no per-agent mutable state; nine agents may use the same component.
    /// </summary>
    public sealed class CrawlerWalkReward : MonoBehaviour
    {
        [Header("Crawler-style velocity and heading")]
        [Min(0f)] public float VelocityFacingWeight = 0.01f;
        public float TargetReachedBonus = 1f;
        public float FallPenalty = -0.5f;
        public float TimeOutReward = 0f;

        [Header("Procedural gait similarity")]
        [Min(0f)] public float ProceduralGaitWeight = 0.002f;
        [Min(0.1f)] public float CycleSeconds = 1.8f;
        [Range(0.5f, 0.95f)] public float StanceFraction = 0.75f;
        [Min(0f)] public float StrideLength = 0.50f;
        [Min(0f)] public float SwingFootLift = 0.22f;
        [Range(0.2f, 1f)] public float NominalSpreadScale = 0.62f;
        [Min(0.01f)] public float FootPositionTolerance = 0.8f;
        [Range(0f, 1f)] public float ContactWeight = 0.2f;
        [Range(0f, 1f)] public float FaultStyleMultiplier = 0.4f;
        [Min(0.01f)] public float GateSpeedFraction = 0.5f;
        public bool ShowReferenceMarkers = true;

        [Header("Small optional regularizers per physics step")]
        [Min(0f)] public float GroundSlipPenalty = 0.0001f;
        [Min(0f)] public float ActionChangePenalty = 0.00002f;
        [Min(0f)] public float StepCost = 0.0001f;

        public struct Breakdown
        {
            public float VelocityMatch, Facing, Gait, GaitGate, Slip, Total;
        }

        public static float FootScore(float distance, float tolerance)
        {
            float scaled = Mathf.Max(0f, distance) / Mathf.Max(0.01f, tolerance);
            return Mathf.Exp(-scaled * scaled);
        }

        public static float MovementGate(float forwardSpeed, float requestedSpeed, float gateFraction, float upright)
        {
            float denominator = Mathf.Max(0.01f, requestedSpeed * Mathf.Max(0.01f, gateFraction));
            return Mathf.Clamp01(forwardSpeed / denominator) * Mathf.Clamp01((upright - 0.2f) / 0.6f);
        }

        public Breakdown CalculateStep(GaitCrawlerAgent a)
        {
            var result = new Breakdown();
            Vector3 direction = a.GoalDirection;
            Vector3 velocity = a.AverageBodyVelocity;
            float speed = Mathf.Max(0.1f, a.DesiredSpeed);
            float delta = Mathf.Clamp(Vector3.Distance(velocity, direction * speed), 0f, speed);
            float oneMinus = 1f - Mathf.Pow(delta / speed, 2f);
            result.VelocityMatch = oneMinus * oneMinus;
            Vector3 facing = Vector3.ProjectOnPlane(a.Body.forward, Vector3.up).normalized;
            result.Facing = facing.sqrMagnitude > 0.01f ? (Vector3.Dot(direction, facing) + 1f) * 0.5f : 0f;
            var bodyVelocity = a.Body.GetComponent<Rigidbody>().linearVelocity;
            result.GaitGate = MovementGate(Vector3.Dot(bodyVelocity, direction), speed, GateSpeedFraction,
                Vector3.Dot(a.Body.up, Vector3.up));

            Vector3 flatForward = facing.sqrMagnitude > 0.01f ? facing : Vector3.forward;
            Vector3 flatRight = Vector3.Cross(Vector3.up, flatForward);
            // A four-beat wave gait: one leg swings at a time while the others can support the body.
            float[] offsets = { 0f, 0.5f, 0.75f, 0.25f };
            float positionScore = 0f, contactScore = 0f, slip = 0f;
            int usable = 0;
            for (int leg = 0; leg < GaitCrawlerAgent.LegCount; leg++)
            {
                var foot = a.Feet[leg];
                if (foot.Grounded)
                {
                    var v = Vector3.ProjectOnPlane(a.Distal[leg].GetComponent<Rigidbody>().linearVelocity, Vector3.up);
                    slip += Mathf.Min(v.magnitude, 4f);
                }
                if (!a.IsUsableLeg(leg)) continue;
                usable++;
                float phase = Mathf.Repeat(a.GaitPhase + offsets[leg], 1f);
                bool stance = phase < StanceFraction;
                float z, lift;
                if (stance)
                {
                    float p = phase / Mathf.Max(StanceFraction, 0.01f);
                    z = Mathf.Lerp(StrideLength * 0.5f, -StrideLength * 0.5f, p); lift = 0f;
                }
                else
                {
                    float p = (phase - StanceFraction) / Mathf.Max(1f - StanceFraction, 0.01f);
                    z = Mathf.Lerp(-StrideLength * 0.5f, StrideLength * 0.5f, Mathf.SmoothStep(0f, 1f, p));
                    lift = SwingFootLift * Mathf.Sin(Mathf.PI * p);
                }
                Vector3 nominal = a.ReferenceOffsets[leg] * NominalSpreadScale;
                Vector3 reference = a.Body.position + flatRight * nominal.x + flatForward * nominal.z + direction * z;
                if (!a.Arena.TryGroundHeight(reference, out float groundY)) groundY = a.Arena.transform.position.y;
                reference.y = groundY + lift;
                a.SetReferencePoint(leg, reference);
                // The capsule tip is a positional reference; no forces or teleports are applied.
                Vector3 footTip = a.Distal[leg].TransformPoint(Vector3.up);
                positionScore += FootScore(Vector3.Distance(footTip, reference), FootPositionTolerance);
                contactScore += (foot.Grounded == stance) ? 1f : 0f;
            }
            if (usable > 0)
                result.Gait = Mathf.Lerp(positionScore / usable, contactScore / usable, ContactWeight);
            result.Slip = slip / GaitCrawlerAgent.LegCount;
            float faultScale = a.CurrentFaultMask == 0 ? 1f : FaultStyleMultiplier;
            result.Total = VelocityFacingWeight * result.VelocityMatch * result.Facing +
                ProceduralGaitWeight * result.Gait * result.GaitGate * faultScale -
                GroundSlipPenalty * result.Slip - ActionChangePenalty * a.LastActionChange - StepCost;
            return result;
        }
    }
}
