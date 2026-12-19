using UnityEngine;

namespace UniScript
{
    internal sealed class CollisionStayCallback : MonoBehaviour
    {
        private void OnCollisionStay(Collision collision)
        {
            ScriptSystem.InvokeCollisionStay(gameObject, collision);
        }
    }
}
