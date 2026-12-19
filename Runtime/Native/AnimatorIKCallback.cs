using UnityEngine;

namespace UniScript
{
    internal sealed class AnimatorIKCallback : MonoBehaviour
    {
        private void OnAnimatorIK(int layerIndex)
        {
            ScriptSystem.InvokeAnimatorIK(gameObject, layerIndex);
        }
    }
}
