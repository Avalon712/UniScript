using System.Collections.Generic;

namespace UniScript
{
    /// <summary>
    /// 一帧里 <see cref="ScriptSystem" /> 的采样。阶段按本帧实际回调顺序排列。
    /// </summary>
    public sealed class ScriptSystemFrameSample
    {
        public int FrameCount;
        public double ElapsedMs;
        public float DeltaTime;
        public readonly List<ScriptSystemPhaseSample> Phases = new();
    }
}
