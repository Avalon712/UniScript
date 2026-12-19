using UnityEngine;

namespace UniScript
{
    internal sealed class CollisionEnterCallback : MonoBehaviour
    {
        private void OnCollisionEnter(Collision collision)
        {
            ScriptSystem.InvokeCollisionEnter(gameObject, collision);
        }
    }
}
