using UnityEngine;

namespace UniScript
{
    internal sealed class TransformParentChangedCallback : MonoBehaviour
    {
        private void OnTransformParentChanged()
        {
            ScriptSystem.InvokeTransformParentChanged(gameObject);
        }
    }
}
