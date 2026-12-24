using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UniScript
{
    /// <summary>
    /// 全局唯一的脚本调度器。进入 Play 后自己创建，并由内部驱动推进生命周期。
    /// 回调先按物体登记先后，再按同一物体上脚本的添加先后。<see cref="EScriptLifeCycle.OnDisable" /> 和 <see cref="EScriptLifeCycle.OnDestroy" /> 相反。
    /// 改变物体的激活、销毁请调用 <see cref="ScriptExtensions.SetActive" /> 和 <see cref="ScriptExtensions.Destroy" />。
    /// </summary>
    public static class ScriptSystem
    {
        private const int LifeCycleCount = 8;
        
        private static bool _created;
        private static bool _initialized;
        private static bool _applicationHooked;
        private static int _nextHostOrder;
        private static int _invokeStamp;
        private static LinkedList<GameScript>[] _lifeCycles;
        private static Dictionary<int, List<GameScript>> _scripts;
        private static Dictionary<int, HostSlot> _hostSlots;
        private static List<GameScript> _bypassAwake;
        private static List<GameScript> _bypassEnable;
        private static List<GameScript> _bypassStart;
        private static List<GameScript> _bypassDestroy;
        private static bool _phaseOpen;
        private static EScriptLifeCycle _phase;
        private static Driver _driver;

        internal static bool IsCreated => _created;

        internal static float DeltaTime { get; private set; }

        internal static float FixedDeltaTime { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            if (!_created)
                Create();
            InstallDriver();
        }

        private static void Create()
        {
            if (_created)
                return;

            _lifeCycles = new LinkedList<GameScript>[LifeCycleCount];
            for (int i = 0; i < LifeCycleCount; i++)
                _lifeCycles[i] = new LinkedList<GameScript>();
            _scripts = new Dictionary<int, List<GameScript>>(64);
            _hostSlots = new Dictionary<int, HostSlot>(64);
            _bypassAwake = new List<GameScript>(16);
            _bypassEnable = new List<GameScript>(16);
            _bypassStart = new List<GameScript>(16);
            _bypassDestroy = new List<GameScript>(16);
            _phaseOpen = false;
            _nextHostOrder = 0;
            _created = true;
            HookApplication();
        }

        private static void OnStart()
        {
            if (!_created)
                return;
            _initialized = true;
        }

        private static void OnFixedUpdate(float fixedDeltaTime)
        {
            if (!_created)
                return;
            FixedDeltaTime = fixedDeltaTime;
            DoTick(EScriptLifeCycle.OnFixedUpdate);
        }

        private static void OnUpdate(float deltaTime)
        {
            if (!_created)
                return;
            DeltaTime = deltaTime;
            DoTick(EScriptLifeCycle.OnUpdate);
        }

        private static void OnLateUpdate(float deltaTime)
        {
            if (!_created)
                return;
            DeltaTime = deltaTime;
            DoTick(EScriptLifeCycle.OnLateUpdate);

            // 帧末处理一次性生命周期。
            DoTick(EScriptLifeCycle.OnAwake);
            // Start 一定在 OnEnable 之前。Unity 里二者不在同一帧。
            // 放在 OnEnable 之后的话，本帧 OnEnable 刚入队的 Start 会在同一帧执行。
            DoTick(EScriptLifeCycle.OnStart);
            DoTick(EScriptLifeCycle.OnEnable);
            DoTick(EScriptLifeCycle.OnDisable);
            DoTick(EScriptLifeCycle.OnDestroy);
        }

        private static void Dispose()
        {
            if (!_created)
                return;

            UnhookApplication();
            ProfilerReset();
            _created = false;
            _initialized = false;
            if (_scripts != null)
            {
                foreach (KeyValuePair<int, List<GameScript>> kv in _scripts)
                    ScriptListPool.Return(kv.Value);
                _scripts.Clear();
                _scripts = null;
            }

            if (_hostSlots != null)
            {
                _hostSlots.Clear();
                _hostSlots = null;
            }

            _nextHostOrder = 0;
            _bypassAwake = null;
            _bypassEnable = null;
            _bypassStart = null;
            _bypassDestroy = null;
            _phaseOpen = false;

            if (_lifeCycles != null)
            {
                for (int i = 0; i < _lifeCycles.Length; i++)
                {
                    if (_lifeCycles[i] == null)
                        continue;
                    _lifeCycles[i].Clear();
                    _lifeCycles[i] = null;
                }

                _lifeCycles = null;
            }

            Driver driver = _driver;
            _driver = null;
            if (driver != null)
                Object.Destroy(driver.gameObject);
        }

        public static void SetActive(GameObject go, bool active)
        {
            if (!_created || !go)
                return;
            if (go.activeSelf == active)
                return;
            go.SetActive(active);
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null)
                return;
            foreach (GameScript script in scripts)
            {
                if (script.HadInvoked(EScriptLifeCycle.OnDestroy))
                    continue;
                DoSetEnabled(script, active && script.Enabled);
            }
        }

        public static void DestroyGameObject(GameObject go)
        {
            if (!go)
                return;
            if (_created)
                DestroyAllScripts(go);
            Object.Destroy(go);
        }

        internal static void SetEnable(GameScript script, bool enabled)
        {
            if (!_created || script == null || script.go is null || script.HadInvoked(EScriptLifeCycle.OnDestroy))
                return;
            int instanceID = script.go.GetInstanceID();
            if (_scripts.TryGetValue(instanceID, out List<GameScript> scripts) && scripts.Contains(script))
                DoSetEnabled(script, enabled);
        }

        public static T AddScript<T>(GameObject go) where T : GameScript, new()
        {
            if (!_created)
            {
                Debug.LogError("UniScript: ScriptSystem 已销毁或尚未完成初始化");
                return null;
            }

            if (!go)
                return null;

            int instanceID = go.GetInstanceID();
            T script = new();
            if (!_scripts.TryGetValue(instanceID, out List<GameScript> scripts))
            {
                scripts = ScriptListPool.Rent();
                _scripts.Add(instanceID, scripts);
            }

            AssignCallOrder(instanceID, script);
            scripts.Add(script);
            script.go = go;
            script.transform = go.transform;
            script.IsVaild = true;
            ApplyHostNativeMaskFromSiblings(scripts, script);

            Schedule(script, EScriptLifeCycle.OnAwake);

            ((IScriptLoop)script).OnCreate();
            return script;
        }

        public static T GetScript<T>(GameObject go) where T : GameScript
        {
            if (!_created || !go)
                return null;
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts != null)
                foreach (GameScript script in scripts)
                    if (script is T tScript)
                        return tScript;

            return null;
        }

        public static T GetOrAddScript<T>(GameObject go) where T : GameScript, new()
        {
            if (!go)
                return null;
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts != null)
                foreach (GameScript script in scripts)
                    if (script is T tScript)
                        return tScript;
            return AddScript<T>(go);
        }

        /// <summary>
        /// 全部物体上的脚本。返回的是内部表。
        /// </summary>
        internal static Dictionary<int, List<GameScript>> GetAllScripts()
        {
            return _scripts;
        }

        internal static int GetInvokeQueueCount(EScriptLifeCycle lifecycle)
        {
            LinkedList<GameScript> queue = FindInvokeQueue(lifecycle);
            return queue == null ? 0 : queue.Count;
        }

        internal static void CopyInvokeQueue(EScriptLifeCycle lifecycle, List<GameScript> destination)
        {
            destination.Clear();
            LinkedList<GameScript> queue = FindInvokeQueue(lifecycle);
            if (queue == null)
                return;

            foreach (GameScript script in queue)
                destination.Add(script);
        }

        private static LinkedList<GameScript> FindInvokeQueue(EScriptLifeCycle lifecycle)
        {
            if (_lifeCycles == null)
                return null;

            int index = (int)lifecycle;
            if ((uint)index >= (uint)_lifeCycles.Length)
                return null;

            return _lifeCycles[index];
        }

        /// <summary>
        /// 该物体上的脚本。返回的是内部列表，销毁时会被改掉。
        /// </summary>
        public static IReadOnlyList<GameScript> GetScripts(GameObject go)
        {
            if (!_created || !go)
                return null;
            return _scripts.TryGetValue(go.GetInstanceID(), out List<GameScript> scripts) ? scripts : null;
        }

        public static bool TryGetScript<T>(GameObject go, out T script) where T : GameScript
        {
            script = GetScript<T>(go);
            return script != null;
        }

        public static void DestroyScript(GameScript script)
        {
            if (!_created || script == null || script.go is null)
                return;
            int instanceID = script.go.GetInstanceID();
            if (_scripts.TryGetValue(instanceID, out List<GameScript> scripts))
            {
                int index = scripts.IndexOf(script);
                if (index >= 0)
                {
                    DoSetDestroyed(script);
                    scripts.RemoveAt(index);
                    if (scripts.Count <= 0)
                    {
                        _scripts.Remove(instanceID);
                        _hostSlots.Remove(instanceID);
                        ScriptListPool.Return(scripts);
                    }
                }
            }
        }

        public static void DestroyScript<T>(GameObject go) where T : GameScript
        {
            if (TryGetScript(go, out T script))
                DestroyScript(script);
        }

        public static void DestroyAllScripts(GameObject go)
        {
            if (!_created)
                return;
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null)
                return;
            foreach (GameScript script in scripts)
                DoSetDestroyed(script);

            int instanceID = go.GetInstanceID();
            if (!_scripts.TryGetValue(instanceID, out List<GameScript> list))
                return;
            _scripts.Remove(instanceID);
            _hostSlots.Remove(instanceID);
            ScriptListPool.Return(list);
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        public static void RegisterProfiler(IScriptSystemProfiler profiler)
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.Register(profiler);
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        public static void UnregisterProfiler(IScriptSystemProfiler profiler)
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.Unregister(profiler);
#endif
        }

        public static void AddNativeCallback(GameObject go, EUnityNativeCallback callback)
        {
            if (!_created)
            {
                Debug.LogError("UniScript: ScriptSystem 已销毁或尚未完成初始化");
                return;
            }

            if (!go || !CanAddNativeCallback(go, callback))
                return;

            EnsureNativeComponent(go, callback);

            int instanceID = go.GetInstanceID();
            if (!_scripts.TryGetValue(instanceID, out List<GameScript> scripts))
                return;

            int hostMask = 1 << 31;
            for (int i = 0; i < scripts.Count; i++)
            {
                if ((scripts[i].nativeMask & (1 << 31)) == 0)
                    continue;
                hostMask |= scripts[i].nativeMask & ~(1 << 31);
                break;
            }

            hostMask |= 1 << (int)callback;
            for (int i = 0; i < scripts.Count; i++)
                scripts[i].nativeMask = hostMask;
        }

        public static void AddNativeCallback(GameScript script, EUnityNativeCallback callback)
        {
            if (!_created)
            {
                Debug.LogError("UniScript: ScriptSystem 已销毁或尚未完成初始化");
                return;
            }

            if (script == null || !script.go || !CanAddNativeCallback(script.go, callback))
                return;

            int instanceID = script.go.GetInstanceID();
            if (_scripts.TryGetValue(instanceID, out List<GameScript> scripts) && HasHostNativeMask(scripts))
                return;

            EnsureNativeComponent(script.go, callback);
            script.nativeMask |= 1 << (int)callback;
            script.nativeMask &= ~(1 << 31);
        }

        internal static void CopyNativeCallbacks(GameObject go, List<EUnityNativeCallback> destination)
        {
            destination.Clear();
            if (!go)
                return;

            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null)
                return;

            foreach (EUnityNativeCallback callback in Enum.GetValues(typeof(EUnityNativeCallback)))
            {
                for (int i = 0; i < scripts.Count; i++)
                {
                    if (!scripts[i].HasNativeCallback(callback))
                        continue;
                    destination.Add(callback);
                    break;
                }
            }
        }

        private static bool HasHostNativeMask(List<GameScript> scripts)
        {
            for (int i = 0; i < scripts.Count; i++)
            {
                if ((scripts[i].nativeMask & (1 << 31)) != 0)
                    return true;
            }

            return false;
        }

        private static void ApplyHostNativeMaskFromSiblings(List<GameScript> scripts, GameScript script)
        {
            for (int i = 0; i < scripts.Count; i++)
            {
                GameScript sibling = scripts[i];
                if (sibling == script || (sibling.nativeMask & (1 << 31)) == 0)
                    continue;
                script.nativeMask = sibling.nativeMask;
                return;
            }
        }

        private static void EnsureNativeComponent(GameObject go, EUnityNativeCallback callback)
        {
            Type componentType = NativeCallbackType(callback);
            if (componentType == null || go.GetComponent(componentType) != null)
                return;

            var callbackComponent = (Component)go.AddComponent(componentType);
            callbackComponent.hideFlags |= HideFlags.HideInInspector;
        }

        internal static void InvokeAnimatorMove(GameObject go)
        {
            InvokeOn(go, EUnityNativeCallback.OnAnimatorMove, 0, null, null);
        }

        internal static void InvokeAnimatorIK(GameObject go, int layerIndex)
        {
            InvokeOn(go, EUnityNativeCallback.OnAnimatorIK, layerIndex, null, null);
        }

        internal static void InvokeTriggerEnter(GameObject go, Collider other)
        {
            InvokeOn(go, EUnityNativeCallback.OnTriggerEnter, 0, other, null);
        }

        internal static void InvokeTriggerStay(GameObject go, Collider other)
        {
            InvokeOn(go, EUnityNativeCallback.OnTriggerStay, 0, other, null);
        }

        internal static void InvokeTriggerExit(GameObject go, Collider other)
        {
            InvokeOn(go, EUnityNativeCallback.OnTriggerExit, 0, other, null);
        }

        internal static void InvokeCollisionEnter(GameObject go, Collision collision)
        {
            InvokeOn(go, EUnityNativeCallback.OnCollisionEnter, 0, null, collision);
        }

        internal static void InvokeCollisionStay(GameObject go, Collision collision)
        {
            InvokeOn(go, EUnityNativeCallback.OnCollisionStay, 0, null, collision);
        }

        internal static void InvokeCollisionExit(GameObject go, Collision collision)
        {
            InvokeOn(go, EUnityNativeCallback.OnCollisionExit, 0, null, collision);
        }

        internal static void InvokeTransformParentChanged(GameObject go)
        {
            InvokeOn(go, EUnityNativeCallback.OnTransformParentChanged, 0, null, null);
        }

        internal static void InvokeTransformChildrenChanged(GameObject go)
        {
            InvokeOn(go, EUnityNativeCallback.OnTransformChildrenChanged, 0, null, null);
        }

        private static void HookApplication()
        {
            if (_applicationHooked)
                return;

            Application.focusChanged += HandleApplicationFocus;
            Application.quitting += HandleApplicationQuit;
            _applicationHooked = true;
        }

        private static void UnhookApplication()
        {
            if (!_applicationHooked)
                return;

            Application.focusChanged -= HandleApplicationFocus;
            Application.quitting -= HandleApplicationQuit;
            _applicationHooked = false;
        }

        private static void HandleApplicationFocus(bool hasFocus)
        {
            InvokeAllFocus(hasFocus);
        }

        private static void HandleApplicationQuit()
        {
            InvokeAllQuit();
        }

        private static bool CanAddNativeCallback(GameObject go, EUnityNativeCallback callback)
        {
            switch (callback)
            {
                case EUnityNativeCallback.OnAnimatorMove:
                case EUnityNativeCallback.OnAnimatorIK:
                    if (go.GetComponent<Animator>() != null)
                        return true;
                    Debug.LogWarning("UniScript: " + callback + " 需要 Animator 组件，未添加。");
                    return false;
                case EUnityNativeCallback.OnTriggerEnter:
                case EUnityNativeCallback.OnTriggerStay:
                case EUnityNativeCallback.OnTriggerExit:
                case EUnityNativeCallback.OnCollisionEnter:
                case EUnityNativeCallback.OnCollisionStay:
                case EUnityNativeCallback.OnCollisionExit:
                    if (go.GetComponent<Collider>() != null)
                        return true;
                    Debug.LogWarning("UniScript: " + callback + " 需要 Collider 组件，未添加。");
                    return false;
                case EUnityNativeCallback.OnApplicationFocus:
                case EUnityNativeCallback.OnApplicationQuit:
                case EUnityNativeCallback.OnTransformParentChanged:
                case EUnityNativeCallback.OnTransformChildrenChanged:
                    return true;
                default:
                    return false;
            }
        }

        private static Type NativeCallbackType(EUnityNativeCallback callback)
        {
            switch (callback)
            {
                case EUnityNativeCallback.OnAnimatorMove:
                    return typeof(AnimatorMoveCallback);
                case EUnityNativeCallback.OnAnimatorIK:
                    return typeof(AnimatorIKCallback);
                case EUnityNativeCallback.OnTriggerEnter:
                    return typeof(TriggerEnterCallback);
                case EUnityNativeCallback.OnTriggerStay:
                    return typeof(TriggerStayCallback);
                case EUnityNativeCallback.OnTriggerExit:
                    return typeof(TriggerExitCallback);
                case EUnityNativeCallback.OnCollisionEnter:
                    return typeof(CollisionEnterCallback);
                case EUnityNativeCallback.OnCollisionStay:
                    return typeof(CollisionStayCallback);
                case EUnityNativeCallback.OnCollisionExit:
                    return typeof(CollisionExitCallback);
                case EUnityNativeCallback.OnTransformParentChanged:
                    return typeof(TransformParentChangedCallback);
                case EUnityNativeCallback.OnTransformChildrenChanged:
                    return typeof(TransformChildrenChangedCallback);
                default:
                    return null;
            }
        }

        private static bool IsNativeReady(GameScript script)
        {
            return script != null && script.IsVaild && script.Enabled && script.HadInvoked(EScriptLifeCycle.OnAwake) && script.HadInvoked(EScriptLifeCycle.OnEnable) && script.HadInvoked(EScriptLifeCycle.OnStart);
        }

        private static void InvokeOn(GameObject go, EUnityNativeCallback callback, int layerIndex, Collider other, Collision collision)
        {
            if (!_initialized || !go)
                return;

            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null || scripts.Count == 0)
                return;

            List<GameScript> snapshot = ScriptListPool.Rent();
            for (int i = 0; i < scripts.Count; i++)
                snapshot.Add(scripts[i]);

            ProfilerBeginPhase(NativePhaseName(callback));
            for (int i = 0; i < snapshot.Count; i++)
            {
                GameScript script = snapshot[i];
                if (!IsNativeReady(script) || !script.HasNativeCallback(callback))
                    continue;

                ProfilerBeginScript(script);
                InvokeNative(script, callback, layerIndex, other, collision);
                ProfilerEndScript();
            }

            ProfilerEndPhase();
            ScriptListPool.Return(snapshot);
        }

        private static void InvokeNative(GameScript script, EUnityNativeCallback callback, int layerIndex, Collider other, Collision collision)
        {
            switch (callback)
            {
                case EUnityNativeCallback.OnAnimatorMove:
                    script.OnAnimatorMove();
                    break;
                case EUnityNativeCallback.OnAnimatorIK:
                    script.OnAnimatorIK(layerIndex);
                    break;
                case EUnityNativeCallback.OnTriggerEnter:
                    script.OnTriggerEnter(other);
                    break;
                case EUnityNativeCallback.OnTriggerStay:
                    script.OnTriggerStay(other);
                    break;
                case EUnityNativeCallback.OnTriggerExit:
                    script.OnTriggerExit(other);
                    break;
                case EUnityNativeCallback.OnCollisionEnter:
                    script.OnCollisionEnter(collision);
                    break;
                case EUnityNativeCallback.OnCollisionStay:
                    script.OnCollisionStay(collision);
                    break;
                case EUnityNativeCallback.OnCollisionExit:
                    script.OnCollisionExit(collision);
                    break;
                case EUnityNativeCallback.OnTransformParentChanged:
                    script.OnTransformParentChanged();
                    break;
                case EUnityNativeCallback.OnTransformChildrenChanged:
                    script.OnTransformChildrenChanged();
                    break;
            }
        }

        private static string NativePhaseName(EUnityNativeCallback callback)
        {
            switch (callback)
            {
                case EUnityNativeCallback.OnAnimatorMove:
                    return "OnAnimatorMove";
                case EUnityNativeCallback.OnAnimatorIK:
                    return "OnAnimatorIK";
                case EUnityNativeCallback.OnTriggerEnter:
                    return "OnTriggerEnter";
                case EUnityNativeCallback.OnTriggerStay:
                    return "OnTriggerStay";
                case EUnityNativeCallback.OnTriggerExit:
                    return "OnTriggerExit";
                case EUnityNativeCallback.OnCollisionEnter:
                    return "OnCollisionEnter";
                case EUnityNativeCallback.OnCollisionStay:
                    return "OnCollisionStay";
                case EUnityNativeCallback.OnCollisionExit:
                    return "OnCollisionExit";
                case EUnityNativeCallback.OnApplicationFocus:
                    return "OnApplicationFocus";
                case EUnityNativeCallback.OnApplicationQuit:
                    return "OnApplicationQuit";
                case EUnityNativeCallback.OnTransformParentChanged:
                    return "OnTransformParentChanged";
                case EUnityNativeCallback.OnTransformChildrenChanged:
                    return "OnTransformChildrenChanged";
                default:
                    return callback.ToString();
            }
        }

        private static void InvokeAllFocus(bool hasFocus)
        {
            InvokeAll("OnApplicationFocus", hasFocus, false);
        }

        private static void InvokeAllQuit()
        {
            InvokeAll("OnApplicationQuit", false, true);
        }

        private static void InvokeAll(string phaseName, bool hasFocus, bool quit)
        {
            if (!_initialized || _scripts == null)
                return;

            List<GameScript> snapshot = ScriptListPool.Rent();
            foreach (KeyValuePair<int, List<GameScript>> pair in _scripts)
            {
                List<GameScript> list = pair.Value;
                if (list == null)
                    continue;
                for (int i = 0; i < list.Count; i++)
                    snapshot.Add(list[i]);
            }

            snapshot.Sort(CompareOrder);
            ProfilerBeginPhase(phaseName);
            for (int i = 0; i < snapshot.Count; i++)
            {
                GameScript script = snapshot[i];
                EUnityNativeCallback callback = quit ? EUnityNativeCallback.OnApplicationQuit : EUnityNativeCallback.OnApplicationFocus;
                if (!IsNativeReady(script) || !script.HasNativeCallback(callback))
                    continue;

                ProfilerBeginScript(script);
                if (quit)
                    script.OnApplicationQuit();
                else
                    script.OnApplicationFocus(hasFocus);
                ProfilerEndScript();
            }

            ProfilerEndPhase();
            ScriptListPool.Return(snapshot);
        }

        private static void InstallDriver()
        {
            if (_driver != null || !Application.isPlaying)
                return;

            GameObject go = new(nameof(ScriptSystem))
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            Object.DontDestroyOnLoad(go);
            _driver = go.AddComponent<Driver>();
            _driver.hideFlags = HideFlags.HideAndDontSave;
        }

        private static LinkedList<GameScript> GetInvokeQueue(EScriptLifeCycle lifecycle)
        {
            return _lifeCycles[(int)lifecycle];
        }

        private static void AssignCallOrder(int instanceID, GameScript script)
        {
            if (!_hostSlots.TryGetValue(instanceID, out HostSlot slot))
            {
                slot.Order = _nextHostOrder++;
                slot.NextScriptOrder = 0;
            }

            script.hostOrder = slot.Order;
            script.scriptOrder = slot.NextScriptOrder;
            slot.NextScriptOrder++;
            _hostSlots[instanceID] = slot;
        }

        private static void Schedule(GameScript script, EScriptLifeCycle lifecycle)
        {
            if (!script.IsMarkedNoUseScriptLoop(lifecycle))
            {
                EnqueueInvoked(script, lifecycle);
                return;
            }

            // 标记过的回调不进回调队列。一次性阶段仍在原来的帧推进，只是不调用用户重写。
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                    if (script.HadInvoked(EScriptLifeCycle.OnAwake) || script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.go)
                        return;
                    if (_phaseOpen && _phase == EScriptLifeCycle.OnAwake && script.go.activeSelf)
                    {
                        CompleteAwake(script);
                        return;
                    }

                    Park(_bypassAwake, script, false);
                    break;
                case EScriptLifeCycle.OnEnable:
                    if (script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.Enabled)
                        return;
                    if (_phaseOpen && _phase == EScriptLifeCycle.OnEnable)
                    {
                        CompleteEnable(script);
                        return;
                    }

                    Park(_bypassEnable, script, false);
                    break;
                case EScriptLifeCycle.OnStart:
                    if (script.HadInvoked(EScriptLifeCycle.OnStart) || script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.Enabled)
                        return;
                    if (_phaseOpen && _phase == EScriptLifeCycle.OnStart)
                    {
                        CompleteStart(script);
                        return;
                    }

                    Park(_bypassStart, script, false);
                    break;
                case EScriptLifeCycle.OnDisable:
                    script.MarkInvoked(EScriptLifeCycle.OnDisable);
                    break;
                case EScriptLifeCycle.OnDestroy:
                    Park(_bypassDestroy, script, true);
                    break;
            }
        }

        private static void CompleteAwake(GameScript script)
        {
            if (script.HadInvoked(EScriptLifeCycle.OnAwake) || script.HadInvoked(EScriptLifeCycle.OnDestroy))
                return;
            script.MarkInvoked(EScriptLifeCycle.OnAwake);
            Schedule(script, EScriptLifeCycle.OnEnable);
        }

        private static void CompleteEnable(GameScript script)
        {
            if (script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.Enabled)
                return;
            script.MarkInvoked(EScriptLifeCycle.OnEnable);
            if (script.HadInvoked(EScriptLifeCycle.OnStart))
            {
                Schedule(script, EScriptLifeCycle.OnFixedUpdate);
                Schedule(script, EScriptLifeCycle.OnUpdate);
                Schedule(script, EScriptLifeCycle.OnLateUpdate);
            }
            else
            {
                Schedule(script, EScriptLifeCycle.OnStart);
            }
        }

        private static void CompleteStart(GameScript script)
        {
            if (script.HadInvoked(EScriptLifeCycle.OnStart) || script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.Enabled)
                return;
            script.MarkInvoked(EScriptLifeCycle.OnStart);
            Schedule(script, EScriptLifeCycle.OnFixedUpdate);
            Schedule(script, EScriptLifeCycle.OnUpdate);
            Schedule(script, EScriptLifeCycle.OnLateUpdate);
        }

        private static void EnqueueInvoked(GameScript script, EScriptLifeCycle lifecycle)
        {
            // 先按物体登记先后，再按同一物体上的添加先后。拆卸回调整段反过来，先添加的后调用。
            LinkedList<GameScript> queue = GetInvokeQueue(lifecycle);
            bool reverse = lifecycle == EScriptLifeCycle.OnDisable || lifecycle == EScriptLifeCycle.OnDestroy;
            LinkedListNode<GameScript> node = queue.First;
            while (node != null)
            {
                if (node.Value == script)
                    return;
                int order = CompareOrder(script, node.Value);
                if (reverse)
                    order = -order;
                if (order < 0)
                {
                    queue.AddBefore(node, script);
                    return;
                }

                node = node.Next;
            }

            queue.AddLast(script);
        }

        private static int CompareOrder(GameScript a, GameScript b)
        {
            int order = a.hostOrder.CompareTo(b.hostOrder);
            if (order == 0)
                order = a.scriptOrder.CompareTo(b.scriptOrder);
            return order;
        }

        private static List<GameScript> BypassList(EScriptLifeCycle lifecycle)
        {
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                    return _bypassAwake;
                case EScriptLifeCycle.OnEnable:
                    return _bypassEnable;
                case EScriptLifeCycle.OnStart:
                    return _bypassStart;
                case EScriptLifeCycle.OnDestroy:
                    return _bypassDestroy;
                default:
                    return null;
            }
        }

        private static void Park(List<GameScript> list, GameScript script, bool reverse)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == script)
                    return;
                int order = CompareOrder(script, list[i]);
                if (reverse)
                    order = -order;
                if (order < 0)
                {
                    list.Insert(i, script);
                    return;
                }
            }

            list.Add(script);
        }

        private static void BeginPhase(EScriptLifeCycle lifecycle)
        {
            _phase = lifecycle;
            _phaseOpen = true;
            if (lifecycle != EScriptLifeCycle.OnDestroy)
                DrainBypass(lifecycle);
        }

        private static void EndPhase()
        {
            _phaseOpen = false;
        }

        private static void DrainBypass(EScriptLifeCycle lifecycle)
        {
            List<GameScript> list = BypassList(lifecycle);
            if (list == null)
                return;

            if (lifecycle == EScriptLifeCycle.OnAwake)
            {
                for (int i = 0; i < list.Count;)
                {
                    GameScript script = list[i];
                    if (!script.go || script.HadInvoked(EScriptLifeCycle.OnDestroy))
                    {
                        list.RemoveAt(i);
                        continue;
                    }

                    if (!script.go.activeSelf)
                    {
                        i++;
                        continue;
                    }

                    list.RemoveAt(i);
                    CompleteAwake(script);
                }

                return;
            }

            while (list.Count > 0)
            {
                GameScript script = list[0];
                list.RemoveAt(0);
                if (lifecycle == EScriptLifeCycle.OnEnable)
                    CompleteEnable(script);
                else if (lifecycle == EScriptLifeCycle.OnStart)
                    CompleteStart(script);
            }
        }

        private static void DequeueInvoked(GameScript script, EScriptLifeCycle lifecycle)
        {
            GetInvokeQueue(lifecycle).Remove(script);
            BypassList(lifecycle)?.Remove(script);
        }

        private static void DoSetEnabled(GameScript script, bool enabled)
        {
            if (enabled)
            {
                DequeueInvoked(script, EScriptLifeCycle.OnDisable);
                if (script.HadInvoked(EScriptLifeCycle.OnAwake))
                    Schedule(script, EScriptLifeCycle.OnEnable);
            }
            else
            {
                DequeueInvoked(script, EScriptLifeCycle.OnStart);
                DequeueInvoked(script, EScriptLifeCycle.OnEnable);
                DequeueInvoked(script, EScriptLifeCycle.OnFixedUpdate);
                DequeueInvoked(script, EScriptLifeCycle.OnUpdate);
                DequeueInvoked(script, EScriptLifeCycle.OnLateUpdate);
                if (script.HadInvoked(EScriptLifeCycle.OnEnable) && script.Enabled)
                    Schedule(script, EScriptLifeCycle.OnDisable);
            }
        }

        private static void DoSetDestroyed(GameScript script)
        {
            script.IsVaild = false;
            script.MarkInvoked(EScriptLifeCycle.OnDestroy);
            DoSetEnabled(script, false);
            if (!script.HadInvoked(EScriptLifeCycle.OnEnable))
                DequeueInvoked(script, EScriptLifeCycle.OnEnable);
            // 必须 OnAwake 过才执行 OnDestroy。
            if (script.HadInvoked(EScriptLifeCycle.OnAwake))
                Schedule(script, EScriptLifeCycle.OnDestroy);
            else
                DequeueInvoked(script, EScriptLifeCycle.OnAwake);
        }

        private static void DoTick(EScriptLifeCycle lifecycle)
        {
            LinkedList<GameScript> queue = GetInvokeQueue(lifecycle);
            _invokeStamp++;
            if (_invokeStamp == 0)
                _invokeStamp = 1;

            ProfilerBeginPhase(LifeCyclePhaseName(lifecycle));
            BeginPhase(lifecycle);
            LinkedListNode<GameScript> current = queue.First;
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                {
                    while (current != null)
                    {
                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        // 宿主已被销毁时移出等待队列，避免 activeSelf 把整条生命周期打断。
                        if (!script.go)
                        {
                            queue.Remove(current);
                        }
                        // 只看物体自身的 activeSelf，不看父节点。OnAwake 队列同时充当等待初始化队列。
                        else if (script.go.activeSelf)
                        {
                            script.MarkInvoked(EScriptLifeCycle.OnAwake);
                            TickScript(script, lifecycle);
                            if (current.List != null)
                                queue.Remove(current);
                            if (!script.HadInvoked(EScriptLifeCycle.OnDestroy))
                                Schedule(script, EScriptLifeCycle.OnEnable);
                        }

                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
                case EScriptLifeCycle.OnEnable:
                {
                    while (current != null)
                    {
                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        if (script.Enabled)
                        {
                            script.MarkInvoked(EScriptLifeCycle.OnEnable);
                            TickScript(script, lifecycle);
                            if (current.List != null)
                                queue.Remove(current);

                            if (script.Enabled && !script.HadInvoked(EScriptLifeCycle.OnDestroy))
                            {
                                if (script.HadInvoked(EScriptLifeCycle.OnStart))
                                {
                                    Schedule(script, EScriptLifeCycle.OnFixedUpdate);
                                    Schedule(script, EScriptLifeCycle.OnUpdate);
                                    Schedule(script, EScriptLifeCycle.OnLateUpdate);
                                }
                                else
                                {
                                    Schedule(script, EScriptLifeCycle.OnStart);
                                }
                            }
                        }

                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
                case EScriptLifeCycle.OnStart:
                {
                    while (current != null)
                    {
                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        if (script.Enabled)
                        {
                            script.MarkInvoked(EScriptLifeCycle.OnStart);
                            TickScript(script, lifecycle);
                            if (current.List != null)
                                queue.Remove(current);
                            if (script.Enabled && !script.HadInvoked(EScriptLifeCycle.OnDestroy))
                            {
                                Schedule(script, EScriptLifeCycle.OnFixedUpdate);
                                Schedule(script, EScriptLifeCycle.OnUpdate);
                                Schedule(script, EScriptLifeCycle.OnLateUpdate);
                            }
                        }

                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
                case EScriptLifeCycle.OnFixedUpdate:
                case EScriptLifeCycle.OnUpdate:
                case EScriptLifeCycle.OnLateUpdate:
                {
                    while (current != null)
                    {
                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        script.MarkInvoked(lifecycle);
                        TickScript(script, lifecycle);
                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
                case EScriptLifeCycle.OnDisable:
                {
                    while (current != null)
                    {
                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        script.MarkInvoked(EScriptLifeCycle.OnDisable);
                        TickScript(script, lifecycle);
                        if (current.List != null)
                            queue.Remove(current);
                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
                case EScriptLifeCycle.OnDestroy:
                {
                    while (current != null || _bypassDestroy.Count > 0)
                    {
                        // 后创建的先销毁。跳过回调的脚本不在回调队列里，按同一顺序在这里清掉宿主。
                        if (_bypassDestroy.Count > 0 && (current == null || CompareOrder(_bypassDestroy[0], current.Value) > 0))
                        {
                            GameScript skipped = _bypassDestroy[0];
                            _bypassDestroy.RemoveAt(0);
                            skipped.FinishDestroy();
                            continue;
                        }

                        GameScript script = current.Value;
                        script.invokeStamp = _invokeStamp;
                        LinkedListNode<GameScript> savedNext = current.Next;
                        int countBefore = queue.Count;
                        _bypassDestroy.Remove(script);
                        script.MarkInvoked(EScriptLifeCycle.OnDestroy);
                        TickScript(script, lifecycle);
                        if (current.List != null)
                            queue.Remove(current);
                        current = Advance(queue, current, savedNext, countBefore);
                    }

                    break;
                }
            }

            EndPhase();
            ProfilerEndPhase();
        }

        private static void TickScript(GameScript script, EScriptLifeCycle lifecycle)
        {
            ProfilerBeginScript(script);
            ((IScriptLoop)script).Tick(lifecycle);
            ProfilerEndScript();
        }

        private static string LifeCyclePhaseName(EScriptLifeCycle lifecycle)
        {
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                    return "OnAwake";
                case EScriptLifeCycle.OnEnable:
                    return "OnEnable";
                case EScriptLifeCycle.OnStart:
                    return "OnStart";
                case EScriptLifeCycle.OnFixedUpdate:
                    return "OnFixedUpdate";
                case EScriptLifeCycle.OnUpdate:
                    return "OnUpdate";
                case EScriptLifeCycle.OnLateUpdate:
                    return "OnLateUpdate";
                case EScriptLifeCycle.OnDisable:
                    return "OnDisable";
                case EScriptLifeCycle.OnDestroy:
                    return "OnDestroy";
                default:
                    return lifecycle.ToString();
            }
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerBeginPhase(string name)
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.BeginPhase(name);
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerEndPhase()
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.EndPhase();
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerBeginScript(GameScript script)
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.BeginScript(script);
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerEndScript()
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.EndScript();
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerEndFrame()
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.EndFrame();
#endif
        }

        [System.Diagnostics.Conditional("SCRIPT_ENABLE_PROFILER")]
        private static void ProfilerReset()
        {
#if SCRIPT_ENABLE_PROFILER
            ScriptSystemProfilerCollector.Reset();
#endif
        }

        private static LinkedListNode<GameScript> Advance(LinkedList<GameScript> queue, LinkedListNode<GameScript> current, LinkedListNode<GameScript> savedNext, int countBefore)
        {
            bool removedOnlyCurrent = queue.Count == countBefore - 1 && current.List == null && (savedNext == null || savedNext.List != null);
            if (removedOnlyCurrent)
                return savedNext;

            bool unchanged = queue.Count == countBefore && current.List != null && (savedNext == null || savedNext.List != null);
            if (unchanged)
                return current.Next;

            // 回调里插进来的脚本按顺序补进本轮，已经走过的不再回头。
            for (LinkedListNode<GameScript> node = queue.First; node != null; node = node.Next)
            {
                if (node.Value.invokeStamp != _invokeStamp)
                    return node;
            }

            return null;
        }


        private sealed class Driver : MonoBehaviour
        {
            private float _deltaTime;

            private void Start()
            {
                OnStart();
            }

            private void Update()
            {
                _deltaTime = Time.deltaTime;
                OnUpdate(_deltaTime);
            }

            private void FixedUpdate()
            {
                OnFixedUpdate(Time.fixedDeltaTime);
            }

            private void LateUpdate()
            {
                // 与 Update 使用同一份 delta，避免本帧后半段 timeScale 变化导致两处时间不一致。
                OnLateUpdate(_deltaTime);
                ProfilerEndFrame();
            }

            private void OnDestroy()
            {
                if (_driver != this)
                    return;
                _driver = null;
                Dispose();
            }
        }


        private struct HostSlot
        {
            public int Order;
            public int NextScriptOrder;
        }

        private static class ScriptListPool
        {
            private static readonly Stack<List<GameScript>> Pool = new();

            public static List<GameScript> Rent()
            {
                return Pool.Count > 0 ? Pool.Pop() : new List<GameScript>();
            }

            public static void Return(List<GameScript> list)
            {
                if (list == null)
                    return;
                list.Clear();
                Pool.Push(list);
            }
        }
    }
}