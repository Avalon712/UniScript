using UnityEngine;

namespace UniScript
{
    internal enum UnityNativeTick
    {
        OnAnimatorMove,
        OnApplicationFocus,
        OnApplicationQuit
    }


    /// <summary>
    /// 把 Unity 没有暴露给普通 C# 对象的回调转给 <see cref="GameScript" />。由脚本系统按需挂上。
    /// </summary>
    internal sealed class UnityNativeCallback : MonoBehaviour
    {
        private void OnAnimatorMove()
        {
            ScriptSystem.NativeTick(gameObject, UnityNativeTick.OnAnimatorMove);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            ScriptSystem.NativeTick(gameObject, UnityNativeTick.OnApplicationFocus, hasFocus);
        }

        private void OnApplicationQuit()
        {
            ScriptSystem.NativeTick(gameObject, UnityNativeTick.OnApplicationQuit);
        }
    }
}