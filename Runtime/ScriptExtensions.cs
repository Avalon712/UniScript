using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UniScript
{
    public static class ScriptExtensions
    {
        public static void Destroy(GameObject go)
        {
            if (IsDestroyed(go))
                return;
            if (ScriptSystem.IsCreated)
                ScriptSystem.DestroyGameObject(go);
            else
                Object.Destroy(go);
        }

        public static void SetActive(GameObject go, bool active)
        {
            if (IsDestroyed(go))
                return;
            if (ScriptSystem.IsCreated)
                ScriptSystem.SetActive(go, active);
            else
                go.SetActive(active);
        }

        public static T AddScript<T>(this GameObject go) where T : GameScript, new()
        {
            if (Reject(go))
                return null;
            return ScriptSystem.AddScript<T>(go);
        }

        public static void AddNativeCallback(this GameObject go, EUnityNativeCallback callback)
        {
            if (Reject(go))
                return;
            ScriptSystem.AddNativeCallback(go, callback);
        }

        public static T GetScript<T>(this GameObject go) where T : GameScript
        {
            if (Reject(go))
                return null;
            return ScriptSystem.GetScript<T>(go);
        }

        public static bool TryGetScript<T>(this GameObject go, out T script) where T : GameScript
        {
            script = null;
            if (Reject(go))
                return false;
            return ScriptSystem.TryGetScript(go, out script);
        }

        public static T GetOrAddScript<T>(this GameObject go) where T : GameScript, new()
        {
            if (Reject(go))
                return null;
            return ScriptSystem.GetOrAddScript<T>(go);
        }

        public static IReadOnlyList<GameScript> GetScripts(this GameObject go)
        {
            if (Reject(go))
                return null;
            return ScriptSystem.GetScripts(go);
        }

        public static void DestroyScript(this GameObject go, GameScript script)
        {
            if (Reject(go))
                return;
            ScriptSystem.DestroyScript(script);
        }

        public static void DestroyScript<T>(this GameObject go) where T : GameScript
        {
            if (Reject(go))
                return;
            ScriptSystem.DestroyScript<T>(go);
        }

        public static void DestroyAllScripts(this GameObject go)
        {
            if (Reject(go))
                return;
            ScriptSystem.DestroyAllScripts(go);
        }

        private static bool Reject(GameObject go)
        {
            if (IsDestroyed(go))
                return true;
            if (ScriptSystem.IsCreated)
                return false;
            Debug.LogError("UniScript: ScriptSystem 已销毁或尚未完成初始化");
            return true;
        }

        private static bool IsDestroyed(GameObject go)
        {
            if (go)
                return false;
            Debug.LogWarning("UniScript: GameObject 已被销毁");
            return true;
        }
    }
}