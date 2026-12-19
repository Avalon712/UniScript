using UnityEngine;

namespace UniScript
{
    internal sealed class TriggerStayCallback : MonoBehaviour
    {
        private void OnTriggerStay(Collider other)
        {
            ScriptSystem.InvokeTriggerStay(gameObject, other);
        }
    }
}
