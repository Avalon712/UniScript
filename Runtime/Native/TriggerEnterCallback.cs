using UnityEngine;

namespace UniScript
{
    internal sealed class TriggerEnterCallback : MonoBehaviour
    {
        private void OnTriggerEnter(Collider other)
        {
            ScriptSystem.InvokeTriggerEnter(gameObject, other);
        }
    }
}
