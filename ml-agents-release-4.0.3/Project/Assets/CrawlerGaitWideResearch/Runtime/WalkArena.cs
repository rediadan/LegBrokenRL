using UnityEngine;

namespace CrawlerGaitWideResearch
{
    public sealed class WalkArena : MonoBehaviour
    {
        public GaitCrawlerAgent Agent;
        public Transform[] Steps;
        public Transform Target;
        public float StepRise = 0.22f;
        public float Difficulty { get; private set; }
        private readonly RaycastHit[] hits = new RaycastHit[64];

        public void Configure(float difficulty)
        {
            Difficulty = Mathf.Clamp01(difficulty);
            for (int i = 0; i < Steps.Length; i++)
            {
                float height = Mathf.Max(0.005f, StepRise * Difficulty * (i + 1));
                var s = Steps[i]; var scale = s.localScale; scale.y = height; s.localScale = scale;
                var p = s.localPosition; p.y = height * 0.5f; s.localPosition = p;
            }
        }

        public bool TryGroundHeight(Vector3 world, out float height)
        {
            int count = Physics.RaycastNonAlloc(world + Vector3.up * 8f, Vector3.down, hits, 20f,
                ~0, QueryTriggerInteraction.Ignore);
            height = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var c = hits[i].collider;
                if (c == null) continue;
                var ground = c.GetComponentInParent<WalkGround>();
                if (ground != null && ground.Arena == this) height = Mathf.Max(height, hits[i].point.y);
            }
            return !float.IsNegativeInfinity(height);
        }
    }
}
