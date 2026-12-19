using System.Collections.Generic;

namespace UniScript
{
    /// <summary>
    /// 一帧里的一个回调阶段。脚本按实际调用顺序排列。
    /// </summary>
    public sealed class ScriptSystemPhaseSample
    {
        public string Name;
        public double ElapsedMs;
        public readonly List<ScriptSystemScriptSample> Scripts = new();
    }
}
