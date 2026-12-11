using UnityEngine;

namespace GoldSpider
{
    public sealed class GoldSpiderNativeContact : MonoBehaviour
    {
        internal GoldSpiderNativeRig Rig;
        void OnCollisionEnter(Collision contact) => Rig.RecordContacts(contact);
        void OnCollisionStay(Collision contact) => Rig.RecordContacts(contact);
    }
}
