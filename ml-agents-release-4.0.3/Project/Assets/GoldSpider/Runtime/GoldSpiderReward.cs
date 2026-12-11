using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderReward : MonoBehaviour
    {
        // The published worker advances 16 physics substeps per policy decision.
        const float DecisionSeconds = 1f / 30f;

        [Header("Walking reward per simulated second")]
        [SerializeField, Min(0f)] float speedTracking = 1f;
        [SerializeField, Min(.01f), Tooltip("Speed error in m/s at which the tracking reward falls to 1/e.")]
        float speedTolerance = .30f;
        [SerializeField, Min(0f)] float forwardProgress = .5f;

        [Header("Posture and gait costs per simulated second")]
        [SerializeField, Min(0f)] float tiltCost = 1f;
        [SerializeField, Min(0f)] float headingCost = .3f;
        [SerializeField, Min(0f)] float lateralSpeedCost = 1f;
        [SerializeField, Min(0f)] float angularSpeedCost = .1f;
        [SerializeField, Min(0f)] float nonFootContactCost = .2f;
        [SerializeField, Min(0f)] float actionChangeCost = 1f;
        [SerializeField, Min(0f), Tooltip("Cost for each 100 W of average absolute mechanical power per active motor.")]
        float powerCostPer100Watts = .05f;

        [Header("One-time outcome rewards")]
        [SerializeField, Min(0f)] float fallPenalty = 1f;
        [SerializeField, Min(0f)] float courseExitPenalty = 1f;
        [SerializeField, Min(0f)] float courseCompletion = 1f;

        public float Evaluate(JObject metrics, string termination)
        {
            if (metrics == null) throw new ArgumentNullException(nameof(metrics));
            float forward = (float)metrics["forwardSpeed"];
            float target = (float)metrics["targetSpeed"];
            float speedError = (forward - target) / Mathf.Max(.01f, speedTolerance);
            float rate = speedTracking * Mathf.Exp(-speedError * speedError);
            rate += forwardProgress * Mathf.Clamp(forward, -target, target);
            rate -= tiltCost * (1f - Mathf.Clamp((float)metrics["upright"], -1f, 1f));
            rate -= headingCost * (1f - Mathf.Clamp((float)metrics["headingCos"], -1f, 1f));
            rate -= lateralSpeedCost * Mathf.Abs((float)metrics["lateralSpeed"]);
            rate -= angularSpeedCost * Mathf.Max(0f, (float)metrics["angularSpeed"]);
            rate -= actionChangeCost * Mathf.Max(0f, (float)metrics["actionChange"]);
            rate -= powerCostPer100Watts * Mathf.Max(0f, (float)metrics["meanJointPower"]) / 100f;
            if ((bool)metrics["nonFootContact"]) rate -= nonFootContactCost;

            float reward = DecisionSeconds * rate;
            switch (termination)
            {
                case "fell": reward -= fallPenalty; break;
                case "edge": reward -= courseExitPenalty; break;
                case "end": reward += courseCompletion; break;
            }
            return reward;
        }
    }
}
