using System.Collections.Generic;

namespace UniScript.Editor
{
    /// <summary>
    /// 把运行时采样收进可调长度的帧缓冲，供性能窗口读取。
    /// </summary>
    internal sealed class ScriptSystemProfiler : IScriptSystemProfiler
    {
        public const int MinCapacity = 120;
        public const int MaxCapacity = 10000;
        public const int DefaultCapacity = 10000;

        private readonly List<ScriptSystemFrameSample> _frames = new(DefaultCapacity);
        private int _capacity = DefaultCapacity;

        public int Capacity => _capacity;

        public int Count => _frames.Count;

        public ScriptSystemFrameSample GetFrame(int index)
        {
            return _frames[index];
        }

        public int IndexOf(int frameCount)
        {
            for (int i = _frames.Count - 1; i >= 0; i--)
            {
                if (_frames[i].FrameCount == frameCount)
                    return i;
            }

            return -1;
        }

        public void SetCapacity(int capacity)
        {
            if (capacity < MinCapacity)
                capacity = MinCapacity;
            if (capacity > MaxCapacity)
                capacity = MaxCapacity;

            _capacity = capacity;
            while (_frames.Count > _capacity)
                _frames.RemoveAt(0);
        }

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

            if (_frames.Count == _capacity)
                _frames.RemoveAt(0);

            _frames.Add(frame);
        }
    }
}
