using UnityEngine;

namespace ArcCrawlerResearch
{
    public sealed class ArcFoot : MonoBehaviour
    {
        public ArcCrawlerAgent Owner;
        public int LegIndex;
        public bool Grounded { get; private set; }
        public void ResetContact() { Grounded = false; }

        private void OnCollisionEnter(Collision collision) { Handle(collision); }
        private void OnCollisionStay(Collision collision) { Handle(collision); }
        private void Handle(Collision collision)
        {
            if (Owner == null || collision == null || collision.collider == null) return;
            var ground = collision.collider.GetComponentInParent<ArcGround>();
            if (ground != null && ground.Owner == Owner) Grounded = true;
            var target = collision.collider.GetComponentInParent<ArcTarget>();
            if (target != null)
                Owner.RecordHit(LegIndex, target, collision.relativeVelocity.magnitude, collision.impulse.magnitude);
        }
        private void OnCollisionExit(Collision collision)
        {
            if (Owner == null || collision == null || collision.collider == null) return;
            var ground = collision.collider.GetComponentInParent<ArcGround>();
            if (ground != null && ground.Owner == Owner) Grounded = false;
        }
    }
}
