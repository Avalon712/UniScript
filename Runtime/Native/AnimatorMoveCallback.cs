using UnityEngine;

namespace UniScript
{
    internal sealed class AnimatorMoveCallback : MonoBehaviour
    {
        private void OnAnimatorMove()
        {
            ScriptSystem.InvokeAnimatorMove(gameObject);
        }
    }
}
