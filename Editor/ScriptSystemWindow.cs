using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UniScript.Editor
{
    /// <summary>
    /// 左栏列出脚本系统里的物体，右栏复用 GameScript Inspector。
    /// 左栏选中时同步选中 Hierarchy 里的同一个物体。
    /// </summary>
    public sealed class ScriptSystemWindow : EditorWindow
    {
        private const float SplitterWidth = 1f;
        private const float MinLeftWidth = 180f;
        private const float MinRightWidth = 360f;

        private readonly List<GameObject> _objects = new();
        private GUIStyle _hintStyle;
        private Vector2 _leftScroll;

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
                EditorGUILayout.HelpBox("进入运行模式后，这里列出脚本系统中的物体。", MessageType.Info);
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
            ScriptSystemInspector.DrawSelection(ref _rightScroll, column.width);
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
                bool scriptMatch = scriptFilter.Length == 0;
                for (int i = 0; i < list.Count; i++)
                {
                    GameScript script = list[i];
                    if (script == null || !script.go)
                        continue;

                    if (!go)
                        go = script.go;

                    if (!scriptMatch && TypeMatches(script.GetType(), scriptFilter))
                        scriptMatch = true;
                }

                if (!go || !scriptMatch)
                    continue;

                if (nameFilter.Length > 0 && go.name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                _objects.Add(go);
            }

            _objects.Sort(CompareName);
        }

        private void DrawObjectList()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(_leftWidth), GUILayout.ExpandHeight(true));
            EditorGUILayout.Space(4f);
            _nameFilter = DrawFilter("搜索物体名称", _nameFilter);
            EditorGUILayout.Space(2f);
            _scriptFilter = DrawFilter("搜索脚本类型", _scriptFilter);
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("GameObjects (" + _objects.Count + ")", EditorStyles.boldLabel);
            _leftScroll = EditorGUILayout.BeginScrollView(_leftScroll);
            if (_objects.Count == 0)
            {
                string message = _nameFilter.Trim().Length == 0 && _scriptFilter.Trim().Length == 0
                    ? "脚本系统里还没有物体。"
                    : "没有匹配的物体。";
                EditorGUILayout.HelpBox(message, MessageType.Info);
            }
            else
            {
                int selectedId = Selection.activeGameObject ? Selection.activeGameObject.GetInstanceID() : 0;
                for (int i = 0; i < _objects.Count; i++)
                {
                    GameObject go = _objects[i];
                    if (!go)
                        continue;

                    DrawObjectRow(go, go.GetInstanceID() == selectedId);
                }
            }

            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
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

        private void DrawObjectRow(GameObject go, bool selected)
        {
            GUIContent source = EditorGUIUtility.ObjectContent(go, typeof(GameObject));
            GUIContent content = new(go.name, source.image);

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
            GUI.Label(labelRect, go.name, EditorStyles.label);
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