namespace UniScript
{
    /// <summary>
    /// 接收 <see cref="ScriptSystem" /> 每一帧的性能采样。由 Editor 实现并注册。
    /// </summary>
    public interface IScriptSystemProfiler
    {
        void OnFrame(ScriptSystemFrameSample frame);
    }
}
