using UnityEngine;

namespace CrawlerGaitWideResearch
{
    /// <summary>Keeps each independently rendered camera focused on its own agent.</summary>
    public sealed class WalkCameraFollow : MonoBehaviour
    {
        public Transform Target;
        public Vector3 Offset = new Vector3(0f, 10f, -9f);
        private void LateUpdate()
        {
            if (Target == null) return;
            transform.position = Target.position + Offset;
            transform.rotation = Quaternion.LookRotation(Target.position + Vector3.up * 0.5f - transform.position, Vector3.up);
        }
    }
}
