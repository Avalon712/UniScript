namespace UniScript
{
    /// <summary>
    /// 生命周期。取值必须从 0 连续排列，且不超过 8 个：低 8 位是回调开关，高 8 位是已调用标记。
    /// </summary>
    public enum EScriptLifeCycle
    {
        OnAwake,
        OnEnable,
        OnStart,
        OnFixedUpdate,
        OnUpdate,
        OnLateUpdate,
        OnDisable,
        OnDestroy
    }
}