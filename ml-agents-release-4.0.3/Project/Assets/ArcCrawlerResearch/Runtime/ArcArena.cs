using UnityEngine;

namespace ArcCrawlerResearch
{
    public sealed class ArcArena : MonoBehaviour
    {
        public ArcCrawlerAgent Owner;
        public Transform[] Steps;
        public ArcTarget Target;
        // Difficulty 1 means each consecutive step rises by 0.22 Unity units.
        public float StepRise = 0.22f;
        public float CurrentDifficulty { get; private set; }

        public void Configure(float difficulty)
        {
            CurrentDifficulty = Mathf.Clamp01(difficulty);
            for (int i = 0; i < Steps.Length; i++)
            {
                float height = Mathf.Max(0.005f, StepRise * CurrentDifficulty * (i + 1));
                var step = Steps[i];
                var scale = step.localScale; scale.y = height; step.localScale = scale;
                var pos = step.localPosition; pos.y = height * 0.5f; step.localPosition = pos;
            }
            var targetPosition = Target.transform.localPosition;
            targetPosition.y = StepRise * CurrentDifficulty * Steps.Length + 0.75f;
            Target.transform.localPosition = targetPosition;
        }

        // Only this arena's colliders are used, so an agent cannot sense another arena.
        public float RelativeGroundHeight(Vector3 xz, float referenceY)
        {
            Vector3 origin = new Vector3(xz.x, referenceY + 8f, xz.z);
            var hits = Physics.RaycastAll(origin, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore);
            float height = float.NegativeInfinity;
            foreach (var hit in hits)
            {
                var ground = hit.collider.GetComponentInParent<ArcGround>();
                if (ground != null && ground.Owner == Owner) height = Mathf.Max(height, hit.point.y);
            }
            return float.IsNegativeInfinity(height) ? -1f : Mathf.Clamp((height - referenceY) / 4f, -1f, 1f);
        }
    }
}
