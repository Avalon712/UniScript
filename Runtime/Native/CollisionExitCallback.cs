using UnityEngine;

namespace UniScript
{
    internal sealed class CollisionExitCallback : MonoBehaviour
    {
        private void OnCollisionExit(Collision collision)
        {
            ScriptSystem.InvokeCollisionExit(gameObject, collision);
        }
    }
}
