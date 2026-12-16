namespace UniScript
{
    internal interface IScriptLoop
    {
        /// <summary>
        /// 对象被创建时立即调用（不受 GameObject 的状态以及脚本的 Enable 影响）。
        /// </summary>
        void OnCreate();

        void Tick(EScriptLifeCycle lifeCycle);

        void NativeTick(UnityNativeTick nativeTick, bool hasFocus);
    }
}