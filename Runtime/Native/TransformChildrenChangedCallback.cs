using UnityEngine;

namespace UniScript
{
    internal sealed class TransformChildrenChangedCallback : MonoBehaviour
    {
        private void OnTransformChildrenChanged()
        {
            ScriptSystem.InvokeTransformChildrenChanged(gameObject);
        }
    }
}
