#if SCRIPT_ENABLE_PROFILER
using System.Diagnostics;
using UnityEngine;

namespace UniScript
{
    /// <summary>
    /// 仅在定义 SCRIPT_ENABLE_PROFILER 时存在。负责累计当前帧并通知已注册的 Profiler。
    /// </summary>
    internal static class ScriptSystemProfilerCollector
    {
        private static readonly double TickToMs = 1000.0 / Stopwatch.Frequency;
        private static IScriptSystemProfiler _profiler;
        private static ScriptSystemFrameSample _frame;
        private static ScriptSystemPhaseSample _phase;
        private static int _frameCount = -1;
        private static int _invokeIndex;
        private static long _phaseStart;
        private static long _scriptStart;
        private static long _scriptAlloc;
        private static bool _frameOpen;
        private static bool _published;
        private static GameScript _script;

        public static bool IsRegistered => _profiler != null;

        public static void Register(IScriptSystemProfiler profiler)
        {
            _profiler = profiler;
        }

        public static void Unregister(IScriptSystemProfiler profiler)
        {
            if (_profiler != profiler)
                return;

            Reset();
        }

        public static void Reset()
        {
            _profiler = null;
            ResetFrame();
        }

        public static void BeginPhase(string name)
        {
            if (_profiler == null)
                return;

            EnsureFrame();
            _phase = FindOrAddPhase(name);
            _invokeIndex = _phase.Scripts.Count;
            _phaseStart = Stopwatch.GetTimestamp();
        }

        public static void EndPhase()
        {
            if (_profiler == null || _phase == null)
                return;

            double elapsed = (Stopwatch.GetTimestamp() - _phaseStart) * TickToMs;
            _phase.ElapsedMs += elapsed;
            _frame.ElapsedMs += elapsed;
            if (_phase.Scripts.Count == 0)
                _frame.Phases.Remove(_phase);
            _phase = null;
            if (_published)
                Publish();
        }

        public static void BeginScript(GameScript script)
        {
            if (_profiler == null || _phase == null)
                return;

            _script = script;
            _scriptAlloc = System.GC.GetAllocatedBytesForCurrentThread();
            _scriptStart = Stopwatch.GetTimestamp();
        }

        public static void EndScript()
        {
            if (_profiler == null || _phase == null || _script == null)
                return;

            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - _scriptAlloc;
            if (allocated < 0)
                allocated = 0;

            GameObject go = _script.go;
            _phase.Scripts.Add(new ScriptSystemScriptSample
            {
                TypeName = _script.GetType().Name,
                ObjectName = go ? go.name : string.Empty,
                HostOrder = _script.hostOrder,
                ScriptOrder = _script.scriptOrder,
                InvokeIndex = _invokeIndex++,
                ElapsedMs = (Stopwatch.GetTimestamp() - _scriptStart) * TickToMs,
                AllocatedBytes = allocated
            });
            _script = null;
        }

        public static void EndFrame()
        {
            if (_profiler == null || !_frameOpen)
                return;

            _frame.DeltaTime = Time.deltaTime;
            _published = true;
            Publish();
        }

        private static void EnsureFrame()
        {
            int frameCount = Time.frameCount;
            if (_frameOpen && _frameCount == frameCount)
                return;

            _frame = new ScriptSystemFrameSample
            {
                FrameCount = frameCount
            };
            _frameCount = frameCount;
            _frameOpen = true;
            _published = false;
            _phase = null;
        }

        private static ScriptSystemPhaseSample FindOrAddPhase(string name)
        {
            for (int i = 0; i < _frame.Phases.Count; i++)
            {
                if (_frame.Phases[i].Name == name)
                    return _frame.Phases[i];
            }

            var phase = new ScriptSystemPhaseSample
            {
                Name = name
            };
            _frame.Phases.Add(phase);
            return phase;
        }

        private static void Publish()
        {
            _frame.DeltaTime = Time.deltaTime;
            _profiler.OnFrame(Clone(_frame));
        }

        private static ScriptSystemFrameSample Clone(ScriptSystemFrameSample source)
        {
            var frame = new ScriptSystemFrameSample
            {
                FrameCount = source.FrameCount,
                ElapsedMs = source.ElapsedMs,
                DeltaTime = source.DeltaTime
            };

            for (int i = 0; i < source.Phases.Count; i++)
            {
                ScriptSystemPhaseSample sourcePhase = source.Phases[i];
                var phase = new ScriptSystemPhaseSample
                {
                    Name = sourcePhase.Name,
                    ElapsedMs = sourcePhase.ElapsedMs
                };
                for (int j = 0; j < sourcePhase.Scripts.Count; j++)
                {
                    ScriptSystemScriptSample sourceScript = sourcePhase.Scripts[j];
                    phase.Scripts.Add(new ScriptSystemScriptSample
                    {
                        TypeName = sourceScript.TypeName,
                        ObjectName = sourceScript.ObjectName,
                        HostOrder = sourceScript.HostOrder,
                        ScriptOrder = sourceScript.ScriptOrder,
                        InvokeIndex = sourceScript.InvokeIndex,
                        ElapsedMs = sourceScript.ElapsedMs,
                        AllocatedBytes = sourceScript.AllocatedBytes
                    });
                }

                frame.Phases.Add(phase);
            }

            return frame;
        }

        private static void ResetFrame()
        {
            _frame = null;
            _phase = null;
            _script = null;
            _frameOpen = false;
            _published = false;
            _frameCount = -1;
        }
    }
}
#endif
