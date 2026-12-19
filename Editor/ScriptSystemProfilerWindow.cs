using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UniScript.Editor
{
    /// <summary>
    /// 查看已记录帧里 ScriptSystem 各阶段、各脚本的耗时和托管分配。
    /// </summary>
    public sealed class ScriptSystemProfilerWindow : EditorWindow
    {
        private const float DefaultReferenceMs = 8f;
        private const float ChartHeight = 140f;
        private const int MinVisibleFrames = 50;
        private const int MaxVisibleFrames = 1000;
        private const int DefaultVisibleFrames = 120;
        private const string DefineSymbol = "SCRIPT_ENABLE_PROFILER";

        private static readonly Color ScriptBarBelow = new(0.25f, 0.55f, 0.95f, 1f);
        private static readonly Color ScriptBarAbove = new(0.95f, 0.72f, 0.15f, 1f);
        private static readonly Color DeltaBar = new(0.45f, 0.45f, 0.48f, 1f);
        private static readonly Color MaxColor = new(0.9f, 0.2f, 0.2f, 1f);
        private static readonly Color MinColor = new(0.25f, 0.75f, 0.3f, 1f);
        private static readonly Color ReferenceLine = new(1f, 1f, 1f, 0.45f);
        private static readonly Color SelectedFrame = new(1f, 1f, 1f, 0.18f);

        private readonly ScriptSystemProfiler _profiler = new();
        private readonly HashSet<int> _expandedPhases = new();
        private readonly List<ScriptSystemScriptSample> _sortedScripts = new();
        private float _referenceMs = DefaultReferenceMs;
        private int _visibleFrames = DefaultVisibleFrames;
        private int _recordFrames = ScriptSystemProfiler.DefaultCapacity;
        private int _selectedFrameCount = -1;
        private int _viewStartFrameCount = -1;
        private bool _followLatest = true;
        private bool _sortByElapsed;
        private Vector2 _detailScroll;
        private bool _registered;
        private GUIContent _playContent;
        private GUIContent _pauseContent;
        private GUIContent _stepContent;
        private Rect _referenceField;
        private Rect _recordField;
        private bool _resumePlayPending;
        private bool _pausePlayPending;
        private bool _stepPending;

        private void OnEnable()
        {
            titleContent = new GUIContent("Profiler");
            minSize = new Vector2(860f, 420f);
            _playContent = EditorGUIUtility.IconContent("PlayButton");
            _pauseContent = EditorGUIUtility.IconContent("PauseButton");
            _stepContent = EditorGUIUtility.IconContent("StepButton");
            _profiler.SetCapacity(_recordFrames);
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.update += OnEditorUpdate;
            TryRegister();
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.update -= OnEditorUpdate;
            Unregister();
        }

        private void OnEditorUpdate()
        {
            if (_resumePlayPending)
            {
                _resumePlayPending = false;
                _pausePlayPending = false;
                EditorApplication.isPaused = false;
            }
            else if (_pausePlayPending)
            {
                _pausePlayPending = false;
                EditorApplication.isPaused = true;
            }

            if (_stepPending)
            {
                _stepPending = false;
                EditorApplication.Step();
            }

            Repaint();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                _profiler.Clear();
                _selectedFrameCount = -1;
                _viewStartFrameCount = -1;
                _followLatest = true;
                _expandedPhases.Clear();
                TryRegister();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                Unregister();
                _profiler.Clear();
                _selectedFrameCount = -1;
            }

            Repaint();
        }

        private void OnGUI()
        {
            if (!HasProfilerDefine())
            {
                EditorGUILayout.HelpBox("Define SCRIPT_ENABLE_PROFILER to collect ScriptSystem timings.", MessageType.Warning);
                if (GUILayout.Button("Define SCRIPT_ENABLE_PROFILER", GUILayout.Width(240f)))
                    AddProfilerDefine();
                return;
            }

            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("Enter Play Mode to profile ScriptSystem.", MessageType.Info);
                return;
            }

            ReleaseTextFocus();
            TryRegister();
            DrawToolbar();
            DrawStats();
            DrawChart();
            DrawSelectedFrame();
        }

        private void ReleaseTextFocus()
        {
            Event current = Event.current;
            if (current.type != EventType.MouseDown || GUIUtility.keyboardControl == 0)
                return;

            Vector2 mouse = current.mousePosition;
            if (_referenceField.Contains(mouse) || _recordField.Contains(mouse))
                return;

            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
        }

        [MenuItem("UniScript/Profiler")]
        private static void Open()
        {
            GetWindow<ScriptSystemProfilerWindow>("Profiler");
        }

        private void DrawToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Reference", GUILayout.Width(68f));
            GUI.SetNextControlName("UniScriptProfilerReference");
            float reference = EditorGUILayout.DelayedFloatField(_referenceMs, GUILayout.Width(48f));
            if (Event.current.type == EventType.Repaint)
                _referenceField = GUILayoutUtility.GetLastRect();
            if (!Mathf.Approximately(reference, _referenceMs))
                _referenceMs = reference < 0.01f ? 0.01f : reference;
            GUILayout.Label("ms", GUILayout.Width(22f));

            GUILayout.Label("Visible", GUILayout.Width(46f));
            int visibleMax = MaxVisibleFrames;
            if (visibleMax > _profiler.Capacity)
                visibleMax = _profiler.Capacity;
            if (visibleMax < MinVisibleFrames)
                visibleMax = MinVisibleFrames;
            _visibleFrames = EditorGUILayout.IntSlider(_visibleFrames, MinVisibleFrames, visibleMax, GUILayout.Width(160f));

            GUILayout.Label("Record", GUILayout.Width(46f));
            GUI.SetNextControlName("UniScriptProfilerRecord");
            int record = EditorGUILayout.DelayedIntField(_recordFrames, GUILayout.Width(52f));
            if (Event.current.type == EventType.Repaint)
                _recordField = GUILayoutUtility.GetLastRect();
            if (record != _recordFrames)
            {
                _profiler.SetCapacity(record);
                _recordFrames = _profiler.Capacity;
            }

            GUILayout.FlexibleSpace();
            DrawPlayControls();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear", EditorStyles.toolbarButton, GUILayout.Width(48f)))
                ClearFrames();
            _sortByElapsed = GUILayout.Toolbar(_sortByElapsed ? 1 : 0, new[] { "Call Order", "Elapsed Time" }, EditorStyles.toolbarButton, GUILayout.Width(200f)) == 1;
            EditorGUILayout.EndHorizontal();
        }

        private void ClearFrames()
        {
            _profiler.Clear();
            _selectedFrameCount = -1;
            _viewStartFrameCount = -1;
            _followLatest = true;
            _expandedPhases.Clear();
            _detailScroll = Vector2.zero;
        }

        private void DrawPlayControls()
        {
            bool paused = EditorApplication.isPaused;
            if (GUILayout.Toggle(!paused, _playContent, EditorStyles.toolbarButton, GUILayout.Width(32f)) && paused)
                _resumePlayPending = true;

            if (GUILayout.Toggle(paused, _pauseContent, EditorStyles.toolbarButton, GUILayout.Width(32f)) && !paused)
                _pausePlayPending = true;

            if (GUILayout.Button(_stepContent, EditorStyles.toolbarButton, GUILayout.Width(32f)))
                _stepPending = true;
        }

        private void DrawStats()
        {
            ScriptSystemFrameSample current = CurrentFrame();
            double average = 0;
            double max = 0;
            double min = 0;
            if (_profiler.Count > 0)
            {
                min = double.MaxValue;
                for (int i = 0; i < _profiler.Count; i++)
                {
                    double elapsed = _profiler.GetFrame(i).ElapsedMs;
                    average += elapsed;
                    if (elapsed > max)
                        max = elapsed;
                    if (elapsed < min)
                        min = elapsed;
                }

                average /= _profiler.Count;
            }

            EditorGUILayout.BeginHorizontal();
            DrawStat("Frame", current == null ? "-" : current.ElapsedMs.ToString("0.000") + " ms", FrameColor(current));
            DrawStat("Delta", current == null ? "-" : (current.DeltaTime * 1000f).ToString("0.000") + " ms", EditorStyles.label.normal.textColor);
            DrawStat("Share", current == null ? "-" : FormatShare(current), EditorStyles.label.normal.textColor);
            DrawStat("Average", _profiler.Count == 0 ? "-" : average.ToString("0.000") + " ms", EditorStyles.label.normal.textColor);
            DrawColoredStat("Max", _profiler.Count == 0 ? "-" : max.ToString("0.000") + " ms", MaxColor);
            DrawColoredStat("Min", _profiler.Count == 0 ? "-" : min.ToString("0.000") + " ms", MinColor);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("Frames " + _profiler.Count + " / " + _profiler.Capacity, EditorStyles.miniLabel);
        }

        private void DrawChart()
        {
            Rect chart = GUILayoutUtility.GetRect(10f, ChartHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(chart, EditorGUIUtility.isProSkin ? new Color(0.12f, 0.12f, 0.12f, 1f) : new Color(0.82f, 0.82f, 0.82f, 1f));

            if (_profiler.Count == 0)
                return;

            int first;
            int visible;
            GetVisibleRange(out first, out visible);

            double peak = _referenceMs;
            for (int i = 0; i < visible; i++)
            {
                double deltaMs = _profiler.GetFrame(first + i).DeltaTime * 1000.0;
                if (deltaMs > peak)
                    peak = deltaMs;
            }

            float slot = chart.width / visible;
            int selected = SelectedIndex();
            for (int i = 0; i < visible; i++)
            {
                int frameIndex = first + i;
                ScriptSystemFrameSample frame = _profiler.GetFrame(frameIndex);
                float x = chart.x + i * slot;
                if (frameIndex == selected && Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(x, chart.y, Mathf.Max(1f, slot), chart.height), SelectedFrame);

                float gap = Mathf.Max(1f, slot * 0.12f);
                float barWidth = Mathf.Max(1f, slot - gap * 2f);
                DrawBar(chart, x + gap, barWidth, frame.DeltaTime * 1000.0, peak, DeltaBar);
            }

            float referenceY = chart.yMax - (float)(_referenceMs / peak) * chart.height;
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(chart.x, referenceY, chart.width, 1f), ReferenceLine);

            if (Event.current.type == EventType.MouseDown && chart.Contains(Event.current.mousePosition))
            {
                int offset = Mathf.Clamp((int)((Event.current.mousePosition.x - chart.x) / slot), 0, visible - 1);
                ScriptSystemFrameSample frame = _profiler.GetFrame(first + offset);
                _selectedFrameCount = frame.FrameCount;
                _followLatest = first + offset == _profiler.Count - 1;
                if (!_followLatest)
                    _viewStartFrameCount = _profiler.GetFrame(first).FrameCount;
                _expandedPhases.Clear();
                Event.current.Use();
                Repaint();
            }

            if (_profiler.Count > visible)
            {
                Rect scroll = GUILayoutUtility.GetRect(10f, 16f, GUILayout.ExpandWidth(true));
                float next = GUI.HorizontalScrollbar(scroll, first, visible, 0f, _profiler.Count);
                SetViewStart(Mathf.RoundToInt(next), visible);
            }

            if (Event.current.type == EventType.ScrollWheel && chart.Contains(Event.current.mousePosition) && _profiler.Count > visible)
            {
                int step = Event.current.delta.y > 0f ? 1 : -1;
                SetViewStart(first + step * Mathf.Max(1, visible / 8), visible);
                Event.current.Use();
                Repaint();
            }
        }

        private void SetViewStart(int first, int visible)
        {
            int maxStart = Mathf.Max(0, _profiler.Count - visible);
            if (first < 0)
                first = 0;
            if (first > maxStart)
                first = maxStart;

            _followLatest = first >= maxStart;
            _viewStartFrameCount = _followLatest || _profiler.Count == 0 ? -1 : _profiler.GetFrame(first).FrameCount;
        }

        private void GetVisibleRange(out int first, out int visible)
        {
            visible = _visibleFrames;
            if (visible > _profiler.Count)
                visible = _profiler.Count;
            if (visible < 1)
                visible = 1;

            int maxStart = Mathf.Max(0, _profiler.Count - visible);
            if (_followLatest || _viewStartFrameCount < 0)
            {
                first = maxStart;
                return;
            }

            first = _profiler.IndexOf(_viewStartFrameCount);
            if (first < 0)
                first = 0;
            if (first > maxStart)
                first = maxStart;
        }

        private void DrawSelectedFrame()
        {
            ScriptSystemFrameSample frame = CurrentFrame();
            if (frame == null)
            {
                EditorGUILayout.HelpBox("Waiting for the first ScriptSystem frame.", MessageType.Info);
                return;
            }

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Frame " + frame.FrameCount + "    " + frame.ElapsedMs.ToString("0.000") + " ms    Delta " + (frame.DeltaTime * 1000f).ToString("0.000") + " ms    Share " + FormatShare(frame), EditorStyles.boldLabel);

            _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll);
            if (frame.Phases.Count == 0)
            {
                EditorGUILayout.HelpBox("This frame has no script callbacks.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            for (int i = 0; i < frame.Phases.Count; i++)
            {
                ScriptSystemPhaseSample phase = frame.Phases[i];
                bool expanded = _expandedPhases.Contains(i);
                bool next = EditorGUILayout.Foldout(expanded, phase.Name + "    " + phase.ElapsedMs.ToString("0.000") + " ms    " + phase.Scripts.Count + " scripts", true);
                if (next)
                    _expandedPhases.Add(i);
                else
                    _expandedPhases.Remove(i);

                if (!next)
                    continue;

                CopyScripts(phase);
                for (int j = 0; j < _sortedScripts.Count; j++)
                {
                    ScriptSystemScriptSample script = _sortedScripts[j];
                    EditorGUILayout.BeginHorizontal();
                    GUILayout.Space(16f);
                    EditorGUILayout.LabelField(script.TypeName + "  (" + script.ObjectName + ")", GUILayout.MinWidth(180f));
                    EditorGUILayout.LabelField(script.ElapsedMs.ToString("0.000") + " ms", GUILayout.Width(90f));
                    EditorGUILayout.LabelField(FormatBytes(script.AllocatedBytes), GUILayout.Width(80f));
                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.EndScrollView();
        }

        private void CopyScripts(ScriptSystemPhaseSample phase)
        {
            _sortedScripts.Clear();
            for (int i = 0; i < phase.Scripts.Count; i++)
                _sortedScripts.Add(phase.Scripts[i]);

            if (_sortByElapsed)
                _sortedScripts.Sort(CompareElapsed);
        }

        private static int CompareElapsed(ScriptSystemScriptSample a, ScriptSystemScriptSample b)
        {
            int order = b.ElapsedMs.CompareTo(a.ElapsedMs);
            if (order != 0)
                return order;
            return a.InvokeIndex.CompareTo(b.InvokeIndex);
        }

        private ScriptSystemFrameSample CurrentFrame()
        {
            if (_profiler.Count == 0)
                return null;
            return _profiler.GetFrame(SelectedIndex());
        }

        private int SelectedIndex()
        {
            if (_profiler.Count == 0)
                return -1;
            if (_followLatest || _selectedFrameCount < 0)
                return _profiler.Count - 1;

            int index = _profiler.IndexOf(_selectedFrameCount);
            if (index >= 0)
                return index;

            _followLatest = true;
            _selectedFrameCount = -1;
            return _profiler.Count - 1;
        }

        private void TryRegister()
        {
            if (_registered || !EditorApplication.isPlaying || !HasProfilerDefine())
                return;

            ScriptSystem.RegisterProfiler(_profiler);
            _registered = true;
        }

        private void Unregister()
        {
            if (!_registered)
                return;

            ScriptSystem.UnregisterProfiler(_profiler);
            _registered = false;
        }

        private static bool HasProfilerDefine()
        {
#if SCRIPT_ENABLE_PROFILER
            return true;
#else
            return false;
#endif
        }

        private static void AddProfilerDefine()
        {
            BuildTargetGroup group = EditorUserBuildSettings.selectedBuildTargetGroup;
            string defines = PlayerSettings.GetScriptingDefineSymbolsForGroup(group);
            if (ContainsDefine(defines, DefineSymbol))
                return;

            if (string.IsNullOrEmpty(defines))
                PlayerSettings.SetScriptingDefineSymbolsForGroup(group, DefineSymbol);
            else
                PlayerSettings.SetScriptingDefineSymbolsForGroup(group, defines + ";" + DefineSymbol);
        }

        private static bool ContainsDefine(string defines, string symbol)
        {
            if (string.IsNullOrEmpty(defines))
                return false;

            string[] parts = defines.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Trim() == symbol)
                    return true;
            }

            return false;
        }

        private static void DrawBar(Rect chart, float x, float width, double valueMs, double peak, Color color)
        {
            if (Event.current.type != EventType.Repaint || peak <= 0)
                return;

            float height = (float)(valueMs / peak) * chart.height;
            if (height < 1f && valueMs > 0)
                height = 1f;
            EditorGUI.DrawRect(new Rect(x, chart.yMax - height, width, height), color);
        }

        private static void DrawStat(string label, string value, Color color)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(110f));
            EditorGUILayout.LabelField(label, EditorStyles.miniLabel);
            Color previous = GUI.color;
            GUI.color = color;
            EditorGUILayout.LabelField(value, EditorStyles.boldLabel);
            GUI.color = previous;
            EditorGUILayout.EndVertical();
        }

        private static void DrawColoredStat(string label, string value, Color color)
        {
            DrawStat(label, value, color);
        }

        private Color FrameColor(ScriptSystemFrameSample frame)
        {
            if (frame == null)
                return EditorStyles.label.normal.textColor;
            return frame.ElapsedMs > _referenceMs ? ScriptBarAbove : ScriptBarBelow;
        }

        private static string FormatShare(ScriptSystemFrameSample frame)
        {
            if (frame.DeltaTime <= 0f)
                return "0%";
            double share = frame.ElapsedMs / (frame.DeltaTime * 1000.0) * 100.0;
            return share.ToString("0.0") + "%";
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
                return bytes + " B";
            return (bytes / 1024.0).ToString("0.00") + " KB";
        }
    }
}
