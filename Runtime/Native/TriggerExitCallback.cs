using UnityEngine;

namespace UniScript
{
    internal sealed class TriggerExitCallback : MonoBehaviour
    {
        private void OnTriggerExit(Collider other)
        {
            ScriptSystem.InvokeTriggerExit(gameObject, other);
        }
    }
}
