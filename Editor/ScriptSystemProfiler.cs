using System.Collections.Generic;

namespace UniScript.Editor
{
    /// <summary>
    /// 把运行时采样收进最近 1000 帧，供性能窗口读取。
    /// </summary>
    internal sealed class ScriptSystemProfiler : IScriptSystemProfiler
    {
        public const int Capacity = 1000;

        private readonly List<ScriptSystemFrameSample> _frames = new(Capacity);

        public int Count => _frames.Count;

        public ScriptSystemFrameSample GetFrame(int index)
        {
            return _frames[index];
        }

        public ScriptSystemFrameSample Latest => _frames.Count == 0 ? null : _frames[_frames.Count - 1];

        public void Clear()
        {
            _frames.Clear();
        }

        public void OnFrame(ScriptSystemFrameSample frame)
        {
            if (frame == null)
                return;

            if (_frames.Count > 0 && _frames[_frames.Count - 1].FrameCount == frame.FrameCount)
            {
                _frames[_frames.Count - 1] = frame;
                return;
            }

            if (_frames.Count == Capacity)
                _frames.RemoveAt(0);

            _frames.Add(frame);
        }
    }
}
