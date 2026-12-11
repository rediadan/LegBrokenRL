using System;
using UnityEngine;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderRecomposition : MonoBehaviour
    {
        [Range(0f, 1f), Tooltip("Training episodes that place the moving player near foot 4 and interrupt a swing of foot 3.")]
        public float focusedFraction = .5f;

        public bool Focus(System.Random rng, Func<string, float, float> parameter, int forcedSpawn)
        {
            // Explicit controls used by earlier paired evaluations take precedence.
            if (forcedSpawn >= 0 || parameter("gold_loss_leg", -2) != -2) return false;
            float fraction = Mathf.Clamp01(parameter("gold_transfer_fraction", focusedFraction));
            return fraction >= 1f || (fraction > 0f && rng.NextDouble() < fraction);
        }
    }
}

