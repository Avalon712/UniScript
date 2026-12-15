using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UniScript
{
    /// <summary>
    /// 全局唯一的脚本调度器。由外部调用 <see cref="Bootstrap" /> 创建，调用 <see cref="Dispose" /> 销毁。
    /// 创建之后由内部驱动推进生命周期。驱动物体被销毁时会自己 <see cref="Dispose" />。
    /// 改变物体的激活、销毁请调用 <see cref="ScriptExtensions.SetActive" /> 和 <see cref="ScriptExtensions.Destroy" />。
    /// </summary>
    public static class ScriptSystem
    {
        private const int LifeCycleCount = 8;

        private static bool _created;
        private static bool _initialized;
        private static LinkedList<GameScript>[] _lifeCycles;
        private static Dictionary<int, List<GameScript>> _scripts;
        private static Driver _driver;

        internal static bool IsCreated => _created;

        internal static float DeltaTime { get; private set; }

        internal static float FixedDeltaTime { get; private set; }

        /// <summary>
        /// 创建调度数据并挂上内部驱动。由外部在进入 Play 后调用。
        /// </summary>
        public static void Bootstrap()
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
            _created = true;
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

        /// <summary>
        /// 清掉队列和脚本表，并销毁内部驱动。
        /// </summary>
        public static void Dispose()
        {
            if (!_created)
                return;

            _created = false;
            _initialized = false;
            if (_scripts != null)
            {
                foreach (KeyValuePair<int, List<GameScript>> kv in _scripts)
                    ScriptListPool.Return(kv.Value);
                _scripts.Clear();
                _scripts = null;
            }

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

        public static T AddScript<T>(GameObject go, bool useNativeCallback = false) where T : GameScript, new()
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

            scripts.Add(script);
            script.go = go;
            script.transform = go.transform;

            EnqueueInvoked(script, EScriptLifeCycle.OnAwake);

            if (useNativeCallback)
            {
                if (!go.TryGetComponent(out UnityNativeCallback callback))
                    callback = go.AddComponent<UnityNativeCallback>();
                callback.hideFlags |= HideFlags.HideInInspector;
            }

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
            ScriptListPool.Return(list);
        }

        internal static void NativeTick(GameObject go, UnityNativeTick tick)
        {
            if (!_initialized || !go)
                return;
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null)
                return;
            foreach (GameScript script in scripts)
            {
                if (!script.Enabled || script.HadInvoked(EScriptLifeCycle.OnDestroy) || !script.HadInvoked(EScriptLifeCycle.OnAwake) || !script.HadInvoked(EScriptLifeCycle.OnEnable) || !script.HadInvoked(EScriptLifeCycle.OnStart))
                    continue;

                ((IScriptLoop)script).NativeTick(tick);
            }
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

        private static void EnqueueInvoked(GameScript script, EScriptLifeCycle lifecycle)
        {
            LinkedList<GameScript> queue = GetInvokeQueue(lifecycle);
            if (queue.Contains(script))
                return;
            switch (lifecycle)
            {
                // 这些回调负责把脚本推进到下一条队列，不能因为标记位跳过入队。
                case EScriptLifeCycle.OnAwake:
                case EScriptLifeCycle.OnEnable:
                case EScriptLifeCycle.OnStart:
                    queue.AddLast(script);
                    break;
                case EScriptLifeCycle.OnFixedUpdate:
                case EScriptLifeCycle.OnUpdate:
                case EScriptLifeCycle.OnLateUpdate:
                case EScriptLifeCycle.OnDisable:
                    if (script.IsMarkedNoUseScriptLoop(lifecycle))
                        return;
                    queue.AddLast(script);
                    break;
                // OnDestroy 回调可以跳过，但队列里的清理不能跳过。
                case EScriptLifeCycle.OnDestroy:
                    queue.AddLast(script);
                    break;
            }
        }

        private static void DequeueInvoked(GameScript script, EScriptLifeCycle lifecycle)
        {
            LinkedList<GameScript> queue = GetInvokeQueue(lifecycle);
            queue.Remove(script);
        }

        private static void DoSetEnabled(GameScript script, bool enabled)
        {
            if (enabled)
            {
                DequeueInvoked(script, EScriptLifeCycle.OnDisable);
                if (script.HadInvoked(EScriptLifeCycle.OnAwake))
                    EnqueueInvoked(script, EScriptLifeCycle.OnEnable);
            }
            else
            {
                DequeueInvoked(script, EScriptLifeCycle.OnStart);
                DequeueInvoked(script, EScriptLifeCycle.OnEnable);
                DequeueInvoked(script, EScriptLifeCycle.OnFixedUpdate);
                DequeueInvoked(script, EScriptLifeCycle.OnUpdate);
                DequeueInvoked(script, EScriptLifeCycle.OnLateUpdate);
                if (script.HadInvoked(EScriptLifeCycle.OnEnable) && script.Enabled)
                    EnqueueInvoked(script, EScriptLifeCycle.OnDisable);
            }
        }

        private static void DoSetDestroyed(GameScript script)
        {
            script.MarkInvoked(EScriptLifeCycle.OnDestroy);
            DoSetEnabled(script, false);
            if (!script.HadInvoked(EScriptLifeCycle.OnEnable))
                DequeueInvoked(script, EScriptLifeCycle.OnEnable);
            // 必须 OnAwake 过才执行 OnDestroy。
            if (script.HadInvoked(EScriptLifeCycle.OnAwake))
                EnqueueInvoked(script, EScriptLifeCycle.OnDestroy);
            else
                DequeueInvoked(script, EScriptLifeCycle.OnAwake);
        }

        private static void DoTick(EScriptLifeCycle lifecycle)
        {
            LinkedList<GameScript> queue = GetInvokeQueue(lifecycle);
            LinkedListNode<GameScript> current = queue.First;
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                {
                    while (current != null)
                    {
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        // 宿主已被销毁时移出等待队列，避免 activeSelf 把整条生命周期打断。
                        if (!current.Value.go)
                        {
                            queue.Remove(current);
                            current = next;
                            continue;
                        }

                        // 只看物体自身的 activeSelf，不看父节点。OnAwake 队列同时充当等待初始化队列。
                        if (current.Value.go.activeSelf)
                        {
                            current.Value.MarkInvoked(EScriptLifeCycle.OnAwake);
                            script.Tick(lifecycle);
                            queue.Remove(current);
                            if (!current.Value.HadInvoked(EScriptLifeCycle.OnDestroy))
                                EnqueueInvoked(current.Value, EScriptLifeCycle.OnEnable);
                        }

                        current = next;
                    }

                    break;
                }
                case EScriptLifeCycle.OnEnable:
                {
                    while (current != null)
                    {
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        if (current.Value.Enabled)
                        {
                            current.Value.MarkInvoked(EScriptLifeCycle.OnEnable);
                            script.Tick(lifecycle);
                            queue.Remove(current);

                            if (current.Value.Enabled && !current.Value.HadInvoked(EScriptLifeCycle.OnDestroy))
                            {
                                if (current.Value.HadInvoked(EScriptLifeCycle.OnStart))
                                {
                                    EnqueueInvoked(current.Value, EScriptLifeCycle.OnFixedUpdate);
                                    EnqueueInvoked(current.Value, EScriptLifeCycle.OnUpdate);
                                    EnqueueInvoked(current.Value, EScriptLifeCycle.OnLateUpdate);
                                }
                                else
                                {
                                    EnqueueInvoked(current.Value, EScriptLifeCycle.OnStart);
                                }
                            }
                        }

                        current = next;
                    }

                    break;
                }
                case EScriptLifeCycle.OnStart:
                {
                    while (current != null)
                    {
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        if (current.Value.Enabled)
                        {
                            current.Value.MarkInvoked(EScriptLifeCycle.OnStart);
                            script.Tick(lifecycle);
                            queue.Remove(current);
                            if (current.Value.Enabled && !current.Value.HadInvoked(EScriptLifeCycle.OnDestroy))
                            {
                                EnqueueInvoked(current.Value, EScriptLifeCycle.OnFixedUpdate);
                                EnqueueInvoked(current.Value, EScriptLifeCycle.OnUpdate);
                                EnqueueInvoked(current.Value, EScriptLifeCycle.OnLateUpdate);
                            }
                        }

                        current = next;
                    }

                    break;
                }
                case EScriptLifeCycle.OnFixedUpdate:
                case EScriptLifeCycle.OnUpdate:
                case EScriptLifeCycle.OnLateUpdate:
                {
                    while (current != null)
                    {
                        current.Value.MarkInvoked(lifecycle);
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        script.Tick(lifecycle);
                        current = next;
                    }

                    break;
                }
                case EScriptLifeCycle.OnDisable:
                {
                    while (current != null)
                    {
                        current.Value.MarkInvoked(EScriptLifeCycle.OnDisable);
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        script.Tick(lifecycle);
                        queue.Remove(current);
                        current = next;
                    }

                    break;
                }
                case EScriptLifeCycle.OnDestroy:
                {
                    while (current != null)
                    {
                        current.Value.MarkInvoked(EScriptLifeCycle.OnDestroy);
                        LinkedListNode<GameScript> next = current.Next;
                        IScriptLoop script = current.Value;
                        script.Tick(lifecycle);
                        queue.Remove(current);
                        current = next;
                    }

                    break;
                }
            }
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
            }

            private void OnDestroy()
            {
                if (_driver != this)
                    return;
                _driver = null;
                Dispose();
            }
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