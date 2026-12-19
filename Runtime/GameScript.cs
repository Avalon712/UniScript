using System.Collections.Generic;
using UnityEngine;

namespace UniScript
{
    /// <summary>
    /// 不继承 MonoBehaviour 的脚本。
    /// 改变所在物体的激活、销毁请调用 <see cref="ScriptExtensions.SetActive" /> 和 <see cref="ScriptExtensions.Destroy" />。
    /// </summary>
    public abstract class GameScript : IScriptLoop
    {
        private bool _enabled = true;

        /// <summary>
        /// 高 8 位记录已经调用过的生命周期（初始全 0）。低 8 位记录需要回调的生命周期（初始全 1）。
        /// </summary>
        private ushort _mask = byte.MaxValue;

        /// <summary>
        /// 最高位为 1 表示原生回调按物体添加，物体上的脚本都接收。为 0 表示只加在当前脚本上。
        /// 其余位按 <see cref="EUnityNativeCallback"/> 的取值记录是否接收，最低位是 OnAnimatorMove。
        /// </summary>
        private int _nativeMask;

        /// <summary>物体第一次挂上脚本时的先后。同一物体上的脚本相同。</summary>
        internal int hostOrder;

        /// <summary>同一物体上脚本的添加先后。</summary>
        internal int scriptOrder;

        /// <summary>本轮队列遍历的标记。回调里改队列时用来跳过已经走过的节点。</summary>
        internal int invokeStamp;

        public GameObject go { get; internal set; }

        public Transform transform { get; internal set; }

        private bool _isVaild;

        /// <summary>
        /// 已挂在物体上，物体未被销毁，且尚未执行 Destroy。
        /// </summary>
        public bool IsVaild
        {
            get => _isVaild && go;
            internal set => _isVaild = value;
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value || !go || !ScriptSystem.IsCreated)
                    return;
                ScriptSystem.SetEnable(this, value);
                _enabled = value; // 后赋值，脚本系统读到的仍是旧状态
            }
        }

        void IScriptLoop.OnCreate()
        {
            OnCreate();
        }

        void IScriptLoop.Tick(EScriptLifeCycle lifecycle)
        {
            switch (lifecycle)
            {
                case EScriptLifeCycle.OnAwake:
                    OnAwake();
                    break;
                case EScriptLifeCycle.OnEnable:
                    OnEnable();
                    break;
                case EScriptLifeCycle.OnStart:
                    OnStart();
                    break;
                case EScriptLifeCycle.OnFixedUpdate:
                    OnFixedUpdate(ScriptSystem.FixedDeltaTime);
                    break;
                case EScriptLifeCycle.OnUpdate:
                    OnUpdate(ScriptSystem.DeltaTime);
                    break;
                case EScriptLifeCycle.OnLateUpdate:
                    OnLateUpdate(ScriptSystem.DeltaTime);
                    break;
                case EScriptLifeCycle.OnDisable:
                    OnDisable();
                    break;
                case EScriptLifeCycle.OnDestroy:
                    OnDestroy();
                    FinishDestroy();
                    break;
            }
        }

        internal void FinishDestroy()
        {
            IsVaild = false;
            _mask = byte.MaxValue;
            _nativeMask = 0;
            _enabled = true;
            go = null;
            transform = null;
        }

        internal void MarkInvoked(EScriptLifeCycle lifeCycle)
        {
            _mask = (ushort)(_mask | (1 << ((int)lifeCycle + 8)));
        }

        internal bool HadInvoked(EScriptLifeCycle lifeCycle)
        {
            int flag = 1 << ((int)lifeCycle + 8);
            return (_mask & flag) == flag;
        }

        /// <summary>
        /// 标记不使用任何脚本循环（只有在构造函数调用才有效）。
        /// </summary>
        protected void MarkNoUseAnyScriptLoop()
        {
            _mask = (ushort)(_mask & 0xFF00);
        }

        /// <summary>
        /// 标记不使用的脚本循环（只有在构造函数调用才有效）。
        /// </summary>
        protected void MarkNoUsingScriptLoop(EScriptLifeCycle lifecycle)
        {
            _mask = (ushort)(_mask & ~(1 << (int)lifecycle));
        }

        /// <summary>
        /// 判断当前是否已经标记了指定的生命周期函数不加入脚本循环。
        /// </summary>
        /// <returns>true 表示标记为不回调。</returns>
        internal bool IsMarkedNoUseScriptLoop(EScriptLifeCycle lifecycle)
        {
            return (_mask & (1 << (int)lifecycle)) == 0;
        }

        protected internal virtual void OnAnimatorMove()
        {
        }

        protected internal virtual void OnAnimatorIK(int layerIndex)
        {
        }

        protected internal virtual void OnTriggerEnter(Collider other)
        {
        }

        protected internal virtual void OnTriggerStay(Collider other)
        {
        }

        protected internal virtual void OnTriggerExit(Collider other)
        {
        }

        protected internal virtual void OnCollisionEnter(Collision collision)
        {
        }

        protected internal virtual void OnCollisionStay(Collision collision)
        {
        }

        protected internal virtual void OnCollisionExit(Collision collision)
        {
        }

        protected internal virtual void OnApplicationFocus(bool hasFocus)
        {
        }

        protected internal virtual void OnApplicationQuit()
        {
        }

        /// <summary>
        /// 对象被创建时立即调用（不受 GameObject 的状态以及脚本的 Enable 影响）。
        /// </summary>
        protected virtual void OnCreate()
        {
        }

        protected virtual void OnAwake()
        {
        }

        protected virtual void OnStart()
        {
        }

        protected virtual void OnEnable()
        {
        }

        protected virtual void OnFixedUpdate(float fixedTime)
        {
        }

        protected virtual void OnUpdate(float deltaTime)
        {
        }

        protected virtual void OnLateUpdate(float deltaTime)
        {
        }

        protected virtual void OnDisable()
        {
        }

        protected virtual void OnDestroy()
        {
        }

        protected virtual void OnReceiveMessage(GameScript sender, object message)
        {
        }

        /// <summary>
        /// 广播消息。当前 GameObject 上挂载的其他脚本都能收到。
        /// </summary>
        protected void BroadcastMessage(object message)
        {
            SendMessage<GameScript>(message);
        }

        /// <summary>
        /// 向当前 GameObject 上指定类型的脚本发送消息。
        /// </summary>
        protected void SendMessage<TReceiver>(object message) where TReceiver : GameScript
        {
            if (!go)
                return;
            IReadOnlyList<GameScript> scripts = go.GetScripts();
            if (scripts == null)
                return;
            foreach (GameScript script in scripts)
                if (script != this && script is TReceiver receiver)
                    receiver.OnReceiveMessage(this, message);
        }

        public T AddScript<T>() where T : GameScript, new()
        {
            return go.AddScript<T>();
        }

        public void AddNativeCallback(EUnityNativeCallback callback)
        {
            ScriptSystem.AddNativeCallback(this, callback);
        }

        internal bool HasNativeCallback(EUnityNativeCallback callback)
        {
            return (_nativeMask & (1 << (int)callback)) != 0;
        }

        internal void AddNativeCallbackBit(EUnityNativeCallback callback, bool host)
        {
            _nativeMask |= 1 << (int)callback;
            if (host)
                _nativeMask |= 1 << 31;
            else
                _nativeMask &= ~(1 << 31);
        }

        internal void ApplyHostNativeMask(int hostMask)
        {
            _nativeMask = (1 << 31) | (hostMask & ~(1 << 31));
        }

        public T GetScript<T>() where T : GameScript
        {
            return go.GetScript<T>();
        }

        public T GetOrAddScript<T>() where T : GameScript, new()
        {
            return go.GetOrAddScript<T>();
        }

        public IReadOnlyList<GameScript> GetScripts()
        {
            return go.GetScripts();
        }

        public void Destroy(GameScript script)
        {
            go.DestroyScript(script);
        }

        public void Destroy<T>() where T : GameScript
        {
            go.DestroyScript<T>();
        }

        public void DestroyAllScripts()
        {
            go.DestroyAllScripts();
        }
    }
}