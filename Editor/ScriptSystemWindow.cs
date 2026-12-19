using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UniScript.Editor
{
    /// <summary>
    /// 左栏列出脚本系统里的物体，右栏复用 GameScript Inspector。
    /// 调用顺序页按登记先后排列物体。队列页列出 8 条回调队列，选中后在右栏按调用顺序列出脚本。
    /// 左栏选中物体时同步选中 Hierarchy 里的同一个物体。
    /// </summary>
    public sealed class ScriptSystemWindow : EditorWindow
    {
        private const float SplitterWidth = 1f;
        private const float MinLeftWidth = 180f;
        private const float MinRightWidth = 360f;

        private static readonly GUIContent[] ListPages =
        {
            new("Objects"),
            new("Order"),
            new("Queues")
        };

        private static readonly EScriptLifeCycle[] Queues = (EScriptLifeCycle[])Enum.GetValues(typeof(EScriptLifeCycle));

        private readonly List<GameObject> _objects = new();
        private readonly List<GameObject> _ordered = new();
        private readonly List<GameScript> _orderedScripts = new();
        private readonly List<GameScript> _queueScripts = new();
        private readonly List<EUnityNativeCallback> _nativeCallbacks = new();
        private readonly Dictionary<int, int> _hostOrders = new();
        private GUIStyle _hintStyle;
        private int _listPage;
        private int _queueIndex;
        private Vector2 _leftScroll;
        private Vector2 _orderScroll;
        private Vector2 _nativeScroll;
        private Vector2 _queueScroll;

        private float _leftWidth = 240f;
        private string _nameFilter = string.Empty;
        private GameObject _pendingSelection;
        private bool _resizing;
        private Vector2 _rightScroll;
        private string _scriptFilter = string.Empty;

        private void OnEnable()
        {
            titleContent = new GUIContent("Script System");
            minSize = new Vector2(MinLeftWidth + MinRightWidth + SplitterWidth, 320f);
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            Selection.selectionChanged += Repaint;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            Selection.selectionChanged -= Repaint;
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.Layout && _pendingSelection)
            {
                GameObject pending = _pendingSelection;
                _pendingSelection = null;
                if (pending)
                {
                    Selection.activeGameObject = pending;
                    EditorGUIUtility.PingObject(pending);
                }
            }

            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("Enter Play Mode to list objects in the script system.", MessageType.Info);
                return;
            }

            float maxLeft = Mathf.Max(MinLeftWidth, position.width - MinRightWidth - SplitterWidth);
            _leftWidth = Mathf.Clamp(_leftWidth, MinLeftWidth, maxLeft);
            CollectObjects();

            EditorGUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            DrawObjectList();
            DrawSplitter();
            EditorGUILayout.EndHorizontal();

            float rightWidth = Mathf.Max(0f, position.width - _leftWidth - SplitterWidth);
            Rect column = new(_leftWidth + SplitterWidth, 0f, rightWidth, position.height);
            GUILayout.BeginArea(column);
            if (_listPage == 0)
                ScriptSystemInspector.DrawSelection(ref _rightScroll, column.width);
            else if (_listPage == 1)
                DrawCallOrder(column.height);
            else
                DrawQueue();
            GUILayout.EndArea();
        }

        [MenuItem("UniScript/Script System")]
        private static void Open()
        {
            GetWindow<ScriptSystemWindow>("Script System");
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            _objects.Clear();
            _ordered.Clear();
            _orderedScripts.Clear();
            _queueScripts.Clear();
            _nativeCallbacks.Clear();
            _hostOrders.Clear();
            _pendingSelection = null;
            Repaint();
        }

        private void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling)
                return;

            Repaint();
        }

        private void CollectObjects()
        {
            _objects.Clear();
            _ordered.Clear();
            _hostOrders.Clear();
            Dictionary<int, List<GameScript>> scripts = ScriptSystem.GetAllScripts();
            if (scripts == null)
                return;

            string nameFilter = _nameFilter.Trim();
            string scriptFilter = _scriptFilter.Trim();
            foreach (KeyValuePair<int, List<GameScript>> pair in scripts)
            {
                List<GameScript> list = pair.Value;
                if (list == null)
                    continue;

                GameObject go = null;
                int hostOrder = int.MaxValue;
                bool scriptMatch = scriptFilter.Length == 0;
                for (int i = 0; i < list.Count; i++)
                {
                    GameScript script = list[i];
                    if (script == null || !script.go)
                        continue;

                    if (!go)
                        go = script.go;
                    if (script.hostOrder < hostOrder)
                        hostOrder = script.hostOrder;

                    if (!scriptMatch && TypeMatches(script.GetType(), scriptFilter))
                        scriptMatch = true;
                }

                if (!go || !scriptMatch)
                    continue;

                if (nameFilter.Length > 0 && go.name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                _hostOrders[go.GetInstanceID()] = hostOrder;
                _objects.Add(go);
                _ordered.Add(go);
            }

            _objects.Sort(CompareName);
            _ordered.Sort(CompareHost);
        }

        private void DrawObjectList()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(_leftWidth), GUILayout.ExpandHeight(true));
            EditorGUILayout.Space(4f);
            if (_listPage != 2)
            {
                _nameFilter = DrawFilter("Search object name", _nameFilter);
                EditorGUILayout.Space(2f);
                _scriptFilter = DrawFilter("Search script type", _scriptFilter);
                EditorGUILayout.Space(4f);
            }

            _listPage = GUILayout.Toolbar(_listPage, ListPages, EditorStyles.toolbarButton);
            EditorGUILayout.Space(4f);
            if (_listPage == 2)
            {
                DrawQueueList();
            }
            else
            {
                List<GameObject> shown = _listPage == 0 ? _objects : _ordered;
                string title = _listPage == 0 ? "GameObjects (" + shown.Count + ")" : "Call Order (" + shown.Count + ")";
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll);
                if (shown.Count == 0)
                {
                    string message = _nameFilter.Trim().Length == 0 && _scriptFilter.Trim().Length == 0
                        ? "No objects in the script system."
                        : "No matching objects.";
                    EditorGUILayout.HelpBox(message, MessageType.Info);
                }
                else
                {
                    int selectedId = Selection.activeGameObject ? Selection.activeGameObject.GetInstanceID() : 0;
                    for (int i = 0; i < shown.Count; i++)
                    {
                        GameObject go = shown[i];
                        if (!go)
                            continue;

                        DrawObjectRow(go, go.GetInstanceID() == selectedId, _listPage == 0 ? 0 : i + 1);
                    }
                }

                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawQueueList()
        {
            EditorGUILayout.LabelField("Queues", EditorStyles.boldLabel);
            _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll);
            if (_queueIndex < 0 || _queueIndex >= Queues.Length)
                _queueIndex = 0;

            for (int i = 0; i < Queues.Length; i++)
            {
                EScriptLifeCycle lifecycle = Queues[i];
                int count = ScriptSystem.GetInvokeQueueCount(lifecycle);
                DrawQueueRow(lifecycle, count, i == _queueIndex, i);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawQueueRow(EScriptLifeCycle lifecycle, int count, bool selected, int index)
        {
            string label = lifecycle + " (" + count + ")";
            Rect row = GUILayoutUtility.GetRect(new GUIContent(label), EditorStyles.label, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && row.Contains(Event.current.mousePosition))
            {
                _queueIndex = index;
                Event.current.Use();
            }

            if (Event.current.type != EventType.Repaint)
                return;

            if (selected)
                EditorGUI.DrawRect(row, new Color(0.17f, 0.36f, 0.53f, 1f));

            GUI.Label(new Rect(row.x + 4f, row.y, row.width - 8f, row.height), label, EditorStyles.label);
        }

        private void DrawQueue()
        {
            _queueScroll = EditorGUILayout.BeginScrollView(_queueScroll);
            EditorGUILayout.Space(4f);
            if (_queueIndex < 0 || _queueIndex >= Queues.Length)
                _queueIndex = 0;

            EScriptLifeCycle lifecycle = Queues[_queueIndex];
            ScriptSystem.CopyInvokeQueue(lifecycle, _queueScripts);
            EditorGUILayout.LabelField(lifecycle.ToString(), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_queueScripts.Count == 1 ? "1 script" : _queueScripts.Count + " scripts", EditorStyles.miniLabel);
            EditorGUILayout.Space(4f);
            if (_queueScripts.Count == 0)
            {
                EditorGUILayout.HelpBox("This queue is empty.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUILayout.HelpBox("Top to bottom is the invocation order.", MessageType.None);
            for (int i = 0; i < _queueScripts.Count; i++)
                DrawQueueScriptRow(_queueScripts[i], i + 1);

            EditorGUILayout.EndScrollView();
        }

        private string DrawFilter(string hint, string value)
        {
            Rect rect = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
            value = EditorGUI.TextField(rect, value, EditorStyles.toolbarSearchField);
            if (value.Length == 0 && Event.current.type == EventType.Repaint)
            {
                _hintStyle ??= new GUIStyle(EditorStyles.miniLabel)
                {
                    fontStyle = FontStyle.Italic,
                    alignment = TextAnchor.MiddleLeft
                };
                _hintStyle.normal.textColor = EditorGUIUtility.isProSkin
                    ? new Color(1f, 1f, 1f, 0.35f)
                    : new Color(0f, 0f, 0f, 0.45f);
                GUI.Label(new Rect(rect.x + 16f, rect.y, rect.width - 18f, rect.height), hint, _hintStyle);
            }

            return value;
        }

        private void DrawCallOrder(float height)
        {
            GameObject go = Selection.activeGameObject;
            if (!go)
            {
                EditorGUILayout.HelpBox("Select an object to list its scripts and native callbacks.", MessageType.Info);
                return;
            }

            float scriptsHeight = Mathf.Max(120f, height * 0.62f);
            EditorGUILayout.BeginVertical(GUILayout.Height(scriptsHeight));
            DrawScriptOrder(go);
            EditorGUILayout.EndVertical();

            Rect divider = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(divider, EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.9f) : new Color(0.55f, 0.55f, 0.55f, 1f));

            EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            DrawNativeCallbacks(go);
            EditorGUILayout.EndVertical();
        }

        private void DrawScriptOrder(GameObject go)
        {
            _orderScroll = EditorGUILayout.BeginScrollView(_orderScroll);
            EditorGUILayout.Space(4f);
            CollectOrderedScripts(go);
            EditorGUILayout.LabelField("GameScripts", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(go.name, EditorStyles.miniLabel);
            int objectIndex = _ordered.IndexOf(go);
            if (objectIndex >= 0)
                EditorGUILayout.LabelField("Object " + (objectIndex + 1) + " / " + _ordered.Count, EditorStyles.miniLabel);

            EditorGUILayout.Space(4f);
            if (_orderedScripts.Count == 0)
            {
                EditorGUILayout.HelpBox("This object has no scripts.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            EditorGUILayout.HelpBox("Top to bottom is the order for Awake, Enable, Start, and the update loops. OnDisable and OnDestroy run in reverse, so the last entry runs first.", MessageType.None);
            for (int i = 0; i < _orderedScripts.Count; i++)
                DrawScriptRow(_orderedScripts[i], i + 1);

            EditorGUILayout.EndScrollView();
        }

        private void DrawNativeCallbacks(GameObject go)
        {
            _nativeScroll = EditorGUILayout.BeginScrollView(_nativeScroll);
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Native Callbacks", EditorStyles.boldLabel);
            ScriptSystem.CopyNativeCallbacks(go, _nativeCallbacks);
            EditorGUILayout.Space(4f);
            if (_nativeCallbacks.Count == 0)
            {
                EditorGUILayout.HelpBox("This object has no native callbacks.", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            for (int i = 0; i < _nativeCallbacks.Count; i++)
                EditorGUILayout.LabelField(_nativeCallbacks[i].ToString());

            EditorGUILayout.EndScrollView();
        }

        private void CollectOrderedScripts(GameObject go)
        {
            _orderedScripts.Clear();
            IReadOnlyList<GameScript> scripts = ScriptSystem.GetScripts(go);
            if (scripts == null)
                return;

            for (int i = 0; i < scripts.Count; i++)
            {
                GameScript script = scripts[i];
                if (script != null)
                    _orderedScripts.Add(script);
            }

            _orderedScripts.Sort(CompareScript);
        }

        private void DrawQueueScriptRow(GameScript script, int order)
        {
            string name = order + "  " + script.GetType().Name;
            GUIContent icon = EditorGUIUtility.IconContent("cs Script Icon");
            GUIContent content = new(name, icon.image);
            EditorGUILayout.BeginHorizontal();
            Rect row = GUILayoutUtility.GetRect(content, EditorStyles.label, GUILayout.Height(EditorGUIUtility.singleLineHeight), GUILayout.ExpandWidth(true));
            if (script.go && Event.current.type == EventType.MouseDown && Event.current.button == 0 && row.Contains(Event.current.mousePosition))
            {
                _pendingSelection = script.go;
                Event.current.Use();
            }

            if (Event.current.type == EventType.Repaint)
            {
                Rect iconRect = new(row.x + 4f, row.y, 16f, row.height);
                if (content.image != null)
                    GUI.DrawTexture(iconRect, content.image, ScaleMode.ScaleToFit);

                Rect labelRect = new(iconRect.xMax + 4f, row.y, row.width - iconRect.width - 8f, row.height);
                Color previous = GUI.contentColor;
                if (!script.Enabled)
                    GUI.contentColor = new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(labelRect, name, EditorStyles.label);
                GUI.contentColor = previous;
            }

            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.ObjectField(script.go, typeof(GameObject), true, GUILayout.MinWidth(120f), GUILayout.MaxWidth(220f));
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawScriptRow(GameScript script, int order)
        {
            string name = order + "  " + script.GetType().Name;
            GUIContent icon = EditorGUIUtility.IconContent("cs Script Icon");
            GUIContent content = new(name, icon.image);
            Rect row = GUILayoutUtility.GetRect(content, EditorStyles.label, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (Event.current.type != EventType.Repaint)
                return;

            Rect iconRect = new(row.x + 4f, row.y, 16f, row.height);
            if (content.image != null)
                GUI.DrawTexture(iconRect, content.image, ScaleMode.ScaleToFit);

            Rect labelRect = new(iconRect.xMax + 4f, row.y, row.width - iconRect.width - 8f, row.height);
            Color previous = GUI.contentColor;
            if (!script.Enabled)
                GUI.contentColor = new Color(1f, 1f, 1f, 0.45f);
            GUI.Label(labelRect, name, EditorStyles.label);
            GUI.contentColor = previous;
        }

        private void DrawObjectRow(GameObject go, bool selected, int order)
        {
            GUIContent source = EditorGUIUtility.ObjectContent(go, typeof(GameObject));
            string label = order > 0 ? order + "  " + go.name : go.name;
            GUIContent content = new(label, source.image);

            Rect row = GUILayoutUtility.GetRect(content, EditorStyles.label, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && row.Contains(Event.current.mousePosition))
            {
                _pendingSelection = go;
                Event.current.Use();
            }

            if (Event.current.type != EventType.Repaint)
                return;

            if (selected)
                EditorGUI.DrawRect(row, new Color(0.17f, 0.36f, 0.53f, 1f));

            Rect iconRect = new(row.x + 4f, row.y, 16f, row.height);
            if (content.image != null)
                GUI.DrawTexture(iconRect, content.image, ScaleMode.ScaleToFit);

            Rect labelRect = new(iconRect.xMax + 4f, row.y, row.width - iconRect.width - 8f, row.height);
            Color previous = GUI.contentColor;
            if (!go.activeInHierarchy)
                GUI.contentColor = new Color(1f, 1f, 1f, 0.45f);
            GUI.Label(labelRect, label, EditorStyles.label);
            GUI.contentColor = previous;
        }

        private void DrawSplitter()
        {
            Rect splitter = GUILayoutUtility.GetRect(SplitterWidth, SplitterWidth, GUILayout.Width(SplitterWidth), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(splitter, EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.9f) : new Color(0.55f, 0.55f, 0.55f, 1f));

            Rect hit = new(splitter.x - 3f, splitter.y, 7f, splitter.height);
            EditorGUIUtility.AddCursorRect(hit, MouseCursor.ResizeHorizontal);

            Event current = Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && hit.Contains(current.mousePosition))
            {
                _resizing = true;
                current.Use();
            }

            if (_resizing && current.type == EventType.MouseDrag)
            {
                _leftWidth = Mathf.Clamp(current.mousePosition.x, MinLeftWidth, Mathf.Max(MinLeftWidth, position.width - MinRightWidth - SplitterWidth));
                current.Use();
                Repaint();
            }

            if (current.type == EventType.MouseUp)
                _resizing = false;
        }

        private static bool TypeMatches(Type type, string filter)
        {
            for (Type current = type; current != null && current != typeof(GameScript); current = current.BaseType)
                if (current.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

            return false;
        }

        private int CompareHost(GameObject left, GameObject right)
        {
            if (!left && !right)
                return 0;
            if (!left)
                return 1;
            if (!right)
                return -1;

            _hostOrders.TryGetValue(left.GetInstanceID(), out int leftOrder);
            _hostOrders.TryGetValue(right.GetInstanceID(), out int rightOrder);
            int order = leftOrder.CompareTo(rightOrder);
            if (order != 0)
                return order;

            return CompareName(left, right);
        }

        private static int CompareScript(GameScript left, GameScript right)
        {
            if (left == null && right == null)
                return 0;
            if (left == null)
                return 1;
            if (right == null)
                return -1;

            return left.scriptOrder.CompareTo(right.scriptOrder);
        }

        private static int CompareName(GameObject left, GameObject right)
        {
            if (!left && !right)
                return 0;
            if (!left)
                return 1;
            if (!right)
                return -1;

            return string.Compare(left.name, right.name, StringComparison.OrdinalIgnoreCase);
        }
    }
}