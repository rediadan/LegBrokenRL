using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderSmallPlayerSettings : MonoBehaviour
    {
        [Header("Player capsule (metres)")]
        [Min(.01f)] public float radius = .09f;
        [Min(.02f)] public float height = .32f;
        [Header("Motion at episode reset")]
        [Min(0), Tooltip("Maximum extra outward distance from the starting foot in metres. Sampled independently per arena.")]
        public float extraSpawnDistance = .15f;
        [Min(0), Tooltip("Lateral movement amplitude in metres.")] public float playerTravel = .30f;
        [Min(0), Tooltip("Peak lateral speed in metres per second.")] public float playerSpeed = .25f;
        [Header("Leg loss at episode reset")]
        [Range(0, 1), Tooltip("Fraction of episodes scheduled to lose one randomly selected leg.")]
        public float removalProbability = 1f;
        [Min(1)] public int firstRemovalDecision = 6;
        [Min(1)] public int lastRemovalDecision = 32;
        [Min(0), Tooltip("Horizontal recoil at removal in metres per second. Set zero to compare removal without recoil.")]
        public float recoilSpeed = .15f;

        void OnValidate()
        {
            height = Mathf.Max(height, 2f * radius);
            lastRemovalDecision = Mathf.Max(firstRemovalDecision, lastRemovalDecision);
        }

        public void AddResetParameters(JObject request, System.Random rng, Func<string,float,float> parameter)
        {
            int limit = (int)request["maxDecisions"];
            float chance = Mathf.Clamp01(parameter("gold_player_loss_probability", removalProbability));
            int forcedLeg = Mathf.RoundToInt(parameter("gold_loss_leg", -2));
            if (forcedLeg < -2 || forcedLeg >= 6) throw new ArgumentOutOfRangeException("gold_loss_leg");
            int selected = forcedLeg == -2 ? (rng.NextDouble() < chance ? rng.Next(6) : -1) : forcedLeg;
            int first = Mathf.Clamp(firstRemovalDecision, 0, limit - 1);
            int last = Mathf.Clamp(lastRemovalDecision, first, limit - 1);
            int onset = Mathf.Clamp(Mathf.RoundToInt(parameter("gold_loss_decision", rng.Next(first, last + 1))), 0, limit - 1);
            float widthRadius = parameter("gold_player_radius", radius);
            float totalHeight = parameter("gold_player_height", height);
            if (!(widthRadius > 0f && totalHeight >= 2f * widthRadius))
                throw new ArgumentOutOfRangeException("gold_player_height", "The player capsule must be at least two radii tall.");
            request["smallPlayer"] = true;
            request["strikeSharedTarget"] = false;
            request["playerRadius"] = widthRadius;
            request["playerHeight"] = totalHeight;
            request["playerDistance"] = parameter("gold_player_spawn_offset", (float)rng.NextDouble() * extraSpawnDistance);
            request["playerTravel"] = parameter("gold_player_travel", playerTravel);
            request["playerSpeed"] = parameter("gold_player_speed", playerSpeed);
            request["recoilSpeed"] = parameter("gold_player_kick_speed", recoilSpeed);
            request["leg"] = selected;
            request["removeDecision"] = selected < 0 ? 0 : onset;
            // Practice the difficult right-middle target with all legs present.
            // Existing scenes keep their original target and random-number sequence.
            float middleFraction = Mathf.Clamp01(parameter("gold_intact_middle_fraction", 0f));
            if (middleFraction > 0f && selected < 0 && (int)request["playerSpawnLeg"] == 4 &&
                (middleFraction == 1f || rng.NextDouble() < middleFraction))
            {
                request["middleFootOffset"] = new JArray(.405 + .03 * (rng.NextDouble() - .5),
                    -.045 + .03 * (rng.NextDouble() - .5));
                request["playerDistance"] = 0f;
                request["playerSpeed"] = .21 + .08 * rng.NextDouble();
            }
        }
    }
}
