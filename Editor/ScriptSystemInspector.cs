using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace UniScript.Editor
{
    /// <summary>
    /// 运行时查看当前选中 GameObject 上的 <see cref="GameScript" />。
    /// 顶部是物体头和页签；字段是否出现遵循 Unity 序列化规则。
    /// 标了自定义绘制特性的成员会交给对应绘制器。
    /// 只有 getter，或 setter 非 public，且带 SerializeField 的属性会显示为只读。
    /// </summary>
    public sealed class ScriptSystemInspector : EditorWindow
    {
        private const int MaxDepth = 16;
        private const float CreateButtonWidth = 48f;
        private const float EnabledToggleWidth = 18f;
        private const float TabRowHeight = 25f;
        private static readonly Vector2 TabIconSize = new(12f, 12f);

        private static readonly Dictionary<Type, FieldDrawInfo[]> FieldCache = new();
        private static readonly Dictionary<Type, GUIContent> ScriptTitles = new();
        private static readonly Dictionary<Type, MonoScript> ScriptAssets = new();
        private static readonly HashSet<Type> ScriptAssetResolved = new();
        private static readonly Dictionary<string, bool> Foldouts = new();
        private static readonly Dictionary<string, Vector3> QuaternionEulers = new();
        private static readonly Dictionary<int, int> ScriptTabs = new();
        private static readonly List<GUIContent> ElementLabels = new();
        private static readonly DrawContext Context = new();
        private static readonly GUIContent SizeLabel = new("Size");
        private static readonly GUIContent ScriptLabel = new("Script");
        private static readonly GUIContent EnabledContent = new(string.Empty, "Enabled");
        private static readonly GUIContent StaticContent = new("Static");
        private static Texture _scriptIcon;
        private static Texture _allTabIcon;
        private static GUIStyle _tabLabelStyle;
        private static int _queuedTabOwner;
        private static int _queuedTab = -1;
        private static readonly FieldInfo OverriddenViewWidthField = typeof(EditorGUIUtility).GetField("s_OverriddenViewWidth", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo LabelWidthField = typeof(EditorGUIUtility).GetField("s_LabelWidth", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo LockContextWidthMethod = typeof(EditorGUIUtility).GetMethod("LockContextWidth", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo UnlockContextWidthMethod = typeof(EditorGUIUtility).GetMethod("UnlockContextWidth", BindingFlags.Static | BindingFlags.NonPublic);

        private Vector2 _scroll;

        private void OnEnable()
        {
            titleContent = new GUIContent("Inspector");
            minSize = new Vector2(360f, 240f);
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
            DrawSelection(ref _scroll);
        }

        public static void DrawSelection(ref Vector2 scroll, float viewWidth = 0f)
        {
            bool usePane = viewWidth > 1f;
            float previousWidth = 0f;
            float previousLabelWidth = 0f;
            bool previousWide = false;
            if (usePane)
            {
                previousWidth = SetOverriddenViewWidth(viewWidth);
                previousLabelWidth = LabelWidthField != null ? (float)LabelWidthField.GetValue(null) : 0f;
                previousWide = EditorGUIUtility.wideMode;
                // 只改标签宽度。hierarchyMode 会把折叠箭头画到控件左边的空白里，帮助框里就会贴边或挤出框外。
                EditorGUIUtility.labelWidth = Mathf.Max(viewWidth * 0.45f - 40f, 120f);
                EditorGUIUtility.wideMode = viewWidth > 330f;
                LockContextWidthMethod?.Invoke(null, null);
            }

            try
            {
                if (!EditorApplication.isPlaying)
                {
                    EditorGUILayout.HelpBox("Enter Play Mode to inspect GameScripts on the selected GameObject.", MessageType.Info);
                    return;
                }

                GameObject[] selected = Selection.gameObjects;
                GameObject pinned = null;
                if (selected.Length == 1)
                {
                    IReadOnlyList<GameScript> scripts = GetScripts(selected[0]);
                    if (scripts != null && scripts.Count > 0)
                    {
                        pinned = selected[0];
                        EditorGUILayout.Space(6f);
                        DrawGameObjectHeader(pinned);
                        EditorGUILayout.Space(10f);
                        DrawScriptTabs(pinned.GetInstanceID(), scripts);
                        EditorGUILayout.Space(4f);
                    }
                }

                scroll = EditorGUILayout.BeginScrollView(scroll);
                if (selected.Length == 0)
                {
                    EditorGUILayout.HelpBox("Select a scene object in the Hierarchy.", MessageType.Info);
                }
                else
                {
                    bool any = false;
                    for (int i = 0; i < selected.Length; i++)
                        if (DrawGameObjectScripts(selected[i], selected[i] != pinned))
                            any = true;

                    if (!any)
                        EditorGUILayout.HelpBox("The selected object has no GameScript.", MessageType.Info);
                }

                EditorGUILayout.EndScrollView();
            }
            finally
            {
                if (usePane)
                {
                    UnlockContextWidthMethod?.Invoke(null, null);
                    EditorGUIUtility.wideMode = previousWide;
                    LabelWidthField?.SetValue(null, previousLabelWidth);
                    SetOverriddenViewWidth(previousWidth);
                }
            }
        }

        private static float SetOverriddenViewWidth(float width)
        {
            if (OverriddenViewWidthField == null)
                return -1f;

            float previous = (float)OverriddenViewWidthField.GetValue(null);
            OverriddenViewWidthField.SetValue(null, width);
            return previous;
        }

        [MenuItem("UniScript/Inspector")]
        private static void Open()
        {
            GetWindow<ScriptSystemInspector>("Inspector");
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                Foldouts.Clear();
                QuaternionEulers.Clear();
                ScriptTabs.Clear();
                _queuedTab = -1;
            }

            Repaint();
        }

        private void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling)
                return;

            Repaint();
        }

        private static IReadOnlyList<GameScript> GetScripts(GameObject go)
        {
            if (!go)
                return null;

            if (!ScriptSystem.IsCreated)
                return null;

            try
            {
                return ScriptSystem.GetScripts(go);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static GameScript GetScriptAt(GameObject go, int index)
        {
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null || index < 0 || index >= scripts.Count)
                return null;

            return scripts[index];
        }

        private static bool DrawGameObjectScripts(GameObject go, bool drawChrome)
        {
            IReadOnlyList<GameScript> scripts = GetScripts(go);
            if (scripts == null || scripts.Count == 0)
                return false;

            int selected;
            if (drawChrome)
            {
                EditorGUILayout.Space(4f);
                DrawGameObjectHeader(go);
                EditorGUILayout.Space(10f);
                selected = DrawScriptTabs(go.GetInstanceID(), scripts);
                EditorGUILayout.Space(2f);
            }
            else if (!ScriptTabs.TryGetValue(go.GetInstanceID(), out selected) || selected < 0 || selected > scripts.Count)
            {
                selected = 0;
            }

            int count = scripts.Count;
            for (int i = 0; i < count && i < scripts.Count; i++)
            {
                if (selected != 0 && selected != i + 1)
                    continue;

                GameScript script = scripts[i];
                if (script == null)
                    continue;

                DrawScript(go, script, i);
            }

            return true;
        }

        private static void DrawGameObjectHeader(GameObject go)
        {
            Texture icon = EditorGUIUtility.ObjectContent(go, typeof(GameObject)).image;
            EditorGUILayout.BeginHorizontal();
            Rect iconRect = GUILayoutUtility.GetRect(32f, 32f, GUILayout.Width(32f), GUILayout.Height(32f));
            if (icon != null)
                GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit);
            EditorGUILayout.BeginVertical();

            EditorGUILayout.BeginHorizontal();
            bool active = EditorGUILayout.Toggle(go.activeSelf, GUILayout.Width(EnabledToggleWidth));
            if (active != go.activeSelf)
                SetGameObjectActive(go, active);

            EditorGUI.BeginChangeCheck();
            string name = EditorGUILayout.DelayedTextField(go.name);
            if (EditorGUI.EndChangeCheck())
                go.name = name;

            bool isStatic = EditorGUILayout.ToggleLeft(StaticContent, go.isStatic, GUILayout.Width(58f));
            if (isStatic != go.isStatic)
                go.isStatic = isStatic;
            EditorGUILayout.EndHorizontal();

            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUILayout.BeginHorizontal();
            try
            {
                EditorGUIUtility.labelWidth = 32f;
                string tag = EditorGUILayout.TagField("Tag", go.tag);
                if (tag != go.tag)
                    go.tag = tag;

                EditorGUIUtility.labelWidth = 40f;
                int layer = EditorGUILayout.LayerField("Layer", go.layer);
                if (layer != go.layer)
                    go.layer = layer;
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private static void SetGameObjectActive(GameObject go, bool active)
        {
            try
            {
                if (ScriptSystem.IsCreated)
                    ScriptSystem.SetActive(go, active);
                else
                    go.SetActive(active);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        private static int DrawScriptTabs(int ownerId, IReadOnlyList<GameScript> scripts)
        {
            if (Event.current.type == EventType.Layout && _queuedTab >= 0)
            {
                ScriptTabs[_queuedTabOwner] = _queuedTab;
                _queuedTab = -1;
            }

            int count = scripts.Count;
            if (!ScriptTabs.TryGetValue(ownerId, out int selected) || selected < 0 || selected > count)
                selected = 0;

            EnsureTabLabelStyle();
            string[] labels = BuildTabLabels(scripts);
            Texture[] icons = BuildTabIcons(labels.Length);
            float rowWidth = Mathf.Max(80f, EditorGUIUtility.currentViewWidth - 12f);
            float[] widths = new float[labels.Length];
            for (int i = 0; i < labels.Length; i++)
                widths[i] = Mathf.Min(GetTabWidth(labels[i]), rowWidth);

            int rows = GetTabRowCount(rowWidth, widths);
            Rect area = GUILayoutUtility.GetRect(0f, rowWidth, rows * TabRowHeight, rows * TabRowHeight, GUILayout.ExpandWidth(true));
            Rect[] placements = PlaceTabs(area, rowWidth, widths);

            for (int i = 0; i < placements.Length; i++)
            {
                bool wasOn = i == selected;
                if (DrawTabButton(placements[i], icons[i], labels[i], wasOn) && !wasOn)
                {
                    _queuedTabOwner = ownerId;
                    _queuedTab = i;
                }
            }

            return selected;
        }

        private static string[] BuildTabLabels(IReadOnlyList<GameScript> scripts)
        {
            int count = scripts.Count;
            Dictionary<Type, int> totals = new();
            for (int i = 0; i < count; i++)
            {
                GameScript script = scripts[i];
                if (script == null)
                    continue;

                Type type = script.GetType();
                totals.TryGetValue(type, out int total);
                totals[type] = total + 1;
            }

            string[] labels = new string[count + 1];
            labels[0] = "All";
            Dictionary<Type, int> seen = new();
            for (int i = 0; i < count; i++)
            {
                GameScript script = scripts[i];
                if (script == null)
                {
                    labels[i + 1] = "Missing";
                    continue;
                }

                Type type = script.GetType();
                seen.TryGetValue(type, out int index);
                index++;
                seen[type] = index;
                labels[i + 1] = totals[type] == 1 ? type.Name : type.Name + " " + index;
            }

            return labels;
        }

        private static Texture[] BuildTabIcons(int count)
        {
            Texture[] icons = new Texture[count];
            icons[0] = _allTabIcon;
            for (int i = 1; i < count; i++)
                icons[i] = _scriptIcon;
            return icons;
        }

        private static void EnsureTabLabelStyle()
        {
            _tabLabelStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 10 };
            if (_scriptIcon == null)
                _scriptIcon = EditorGUIUtility.IconContent("cs Script Icon").image;

            _allTabIcon = EditorGUIUtility.IconContent(EditorGUIUtility.isProSkin ? "d_GridLayoutGroup Icon" : "GridLayoutGroup Icon").image;
        }

        private static float GetTabWidth(string text)
        {
            float padding = _tabLabelStyle.margin.right * 2f;
            float textWidth = _tabLabelStyle.CalcSize(new GUIContent(text)).x;
            return TabIconSize.x + textWidth + padding;
        }

        private static int GetTabRowCount(float rowWidth, float[] widths)
        {
            int rows = 1;
            float remaining = rowWidth;
            for (int i = 0; i < widths.Length; i++)
            {
                if (remaining < widths[i])
                {
                    remaining = rowWidth;
                    rows++;
                }

                remaining -= widths[i];
            }

            return rows;
        }

        private static Rect[] PlaceTabs(Rect area, float rowWidth, float[] widths)
        {
            Rect[] placements = new Rect[widths.Length];
            float x = area.x;
            float y = area.y;
            float remaining = rowWidth;
            for (int i = 0; i < widths.Length; i++)
            {
                float width = widths[i];
                if (x > area.x && remaining < width)
                {
                    x = area.x;
                    y += TabRowHeight;
                    remaining = rowWidth;
                }

                placements[i] = new Rect(x, y, width, TabRowHeight);
                x += width;
                remaining -= width;
            }

            return placements;
        }

        private static bool DrawTabButton(Rect placement, Texture icon, string label, bool toggled)
        {
            if (Event.current.type == EventType.MouseUp && Event.current.button == 0 && placement.Contains(Event.current.mousePosition))
                toggled = true;

            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            GUI.Toggle(placement, controlId, toggled, GUIContent.none, GUI.skin.button);

            float pad = _tabLabelStyle.margin.right;
            Rect iconRect = new(placement.x + pad, placement.y, TabIconSize.x, TabIconSize.y);
            iconRect.y += (placement.height - iconRect.height) * 0.5f;
            if (icon != null)
                GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit);

            Vector2 labelSize = _tabLabelStyle.CalcSize(new GUIContent(label));
            Rect labelRect = new(iconRect.xMax, placement.y, labelSize.x, labelSize.y);
            labelRect.y += (placement.height - labelRect.height) * 0.5f;
            GUI.Label(labelRect, label, _tabLabelStyle);
            return toggled;
        }

        private static void DrawScript(GameObject go, GameScript script, int index)
        {
            int indent = EditorGUI.indentLevel;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            try
            {
                Type type = script.GetType();
                string key = go.GetInstanceID() + ":" + index + ":" + type.FullName;
                if (!Foldouts.TryGetValue(key, out bool expanded))
                    expanded = true;

                EditorGUILayout.BeginHorizontal();
                expanded = EditorGUILayout.Foldout(expanded, GetScriptTitle(type), true);
                Foldouts[key] = expanded;
                GUILayout.FlexibleSpace();
                bool enabled = EditorGUILayout.Toggle(EnabledContent, script.Enabled, GUILayout.Width(EnabledToggleWidth));
                EditorGUILayout.EndHorizontal();

                if (enabled != script.Enabled)
                    try
                    {
                        script.Enabled = enabled;
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }

                if (!expanded)
                    return;

                using (new EditorGUI.DisabledScope(true))
                {
                    if (TryGetScriptAsset(type, out MonoScript asset))
                        EditorGUILayout.ObjectField(ScriptLabel, asset, typeof(MonoScript), false);
                    else
                        EditorGUILayout.TextField(ScriptLabel, type.FullName);
                }

                Context.Visited.Clear();
                DrawFields(null, type, key, 0, go, index);
            }
            catch (Exception exception)
            {
                EditorGUILayout.HelpBox(exception.Message, MessageType.Error);
            }
            finally
            {
                EditorGUI.indentLevel = indent;
                EditorGUILayout.EndVertical();
            }
        }

        private static GUIContent GetScriptTitle(Type type)
        {
            if (ScriptTitles.TryGetValue(type, out GUIContent title))
                return title;

            if (_scriptIcon == null)
                _scriptIcon = EditorGUIUtility.IconContent("cs Script Icon").image;

            title = new GUIContent(type.Name, _scriptIcon);
            ScriptTitles[type] = title;
            return title;
        }

        private static bool TryGetScriptAsset(Type type, out MonoScript script)
        {
            if (!ScriptAssetResolved.Add(type))
                return ScriptAssets.TryGetValue(type, out script) && script != null;

            script = null;
            string[] guids = AssetDatabase.FindAssets("t:MonoScript " + type.Name);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                MonoScript candidate = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (candidate != null && candidate.GetClass() == type)
                {
                    script = candidate;
                    break;
                }
            }

            if (script != null)
                ScriptAssets[type] = script;
            return script != null;
        }

        /// <summary>
        /// Unity 会序列化 public 字段，以及带 SerializeField 的非 public 字段。
        /// 字段类型可以是基元、枚举、字符串、UnityEngine.Object、Unity 内置类型，以及带 Serializable 的自定义类型。
        /// static、const、readonly、NonSerialized、HideInInspector 不显示。
        /// 带自定义绘制特性的字段和属性会显示。
        /// 自动属性如果本身会显示，就不再重复显示它的后备字段。
        /// GameScript.go、transform 是宿主引用，_mask 和调用顺序是脚本系统元数据，都不进面板。
        /// </summary>
        private static bool ShouldDisplay(FieldInfo field)
        {
            if (MyCustomPropertyDrawer.Find(field) != null)
                return true;

            if (TryGetAutoProperty(field, out PropertyInfo autoProperty) && ShouldDisplay(autoProperty))
                return false;

            if (field.IsStatic || field.IsLiteral || field.IsInitOnly)
                return false;

            // go / transform 是宿主引用；_mask 和调用顺序是 ScriptSystem 的元数据。
            if (field.DeclaringType == typeof(GameScript) && field.Name is "go" or "transform" or "_mask" or "Mask" or "__mask__" or "nativeMask" or "hostOrder" or "scriptOrder" or "invokeStamp")
                return false;

            if (field.IsDefined(typeof(NonSerializedAttribute), false))
                return false;
            if (field.IsDefined(typeof(HideInInspector), false))
                return false;
            if (field.IsDefined(typeof(CompilerGeneratedAttribute), false) && !field.IsDefined(typeof(SerializeField), false))
                return false;

            bool exposed = field.IsPublic || field.IsDefined(typeof(SerializeField), false);
            if (!exposed)
                return false;

            if (field.IsDefined(typeof(SerializeReference), false))
                return true;

            return IsSerializableType(field.FieldType);
        }

        private static bool IsSerializableType(Type type, int depth = 0)
        {
            if (type == null || depth > MaxDepth)
                return false;
            if (type.IsPointer || type.IsByRef)
                return false;
            if (type == typeof(IntPtr) || type == typeof(UIntPtr))
                return false;
            if (typeof(Delegate).IsAssignableFrom(type))
                return false;
            if (type.IsEnum || type.IsPrimitive || type == typeof(string))
                return true;
            if (typeof(Object).IsAssignableFrom(type))
                return true;
            if (IsUnityBuiltInSerializedType(type))
                return true;

            if (type.IsArray)
            {
                if (type.GetArrayRank() != 1)
                    return false;
                return IsSerializableType(type.GetElementType(), depth + 1);
            }

            if (type.IsGenericType)
            {
                if (type.GetGenericTypeDefinition() == typeof(List<>))
                    return IsSerializableType(type.GetGenericArguments()[0], depth + 1);
                return false;
            }

            if (type.IsInterface || type.IsAbstract || type.IsGenericTypeDefinition)
                return false;
            if (type.GetCustomAttribute<SerializableAttribute>(false) == null)
                return false;

            // DateTime 等 BCL 类型带有 Serializable，Unity 并不会序列化它们。
            string ns = type.Namespace;
            if (ns != null && (ns == "System" || ns.StartsWith("System.")))
                return false;

            return true;
        }

        /// <summary>
        /// Vector3、Color、AnimationCurve 等 Unity 内置类型由引擎序列化。
        /// 反射里它们没有 Serializable，但 Inspector 仍应显示。
        /// </summary>
        private static bool IsUnityBuiltInSerializedType(Type type)
        {
            return type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)
                || type == typeof(Vector2Int) || type == typeof(Vector3Int)
                || type == typeof(Quaternion) || type == typeof(Color) || type == typeof(Color32)
                || type == typeof(Rect) || type == typeof(RectInt)
                || type == typeof(Bounds) || type == typeof(BoundsInt)
                || type == typeof(LayerMask) || type == typeof(Matrix4x4)
                || type == typeof(AnimationCurve) || type == typeof(Gradient);
        }

        private static FieldDrawInfo[] GetFields(Type type)
        {
            if (FieldCache.TryGetValue(type, out FieldDrawInfo[] cached))
                return cached;

            List<Type> chain = new();
            for (Type current = type; current != null && current != typeof(object); current = current.BaseType)
                chain.Add(current);
            chain.Reverse();

            List<FieldDrawInfo> result = new();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (int i = 0; i < chain.Count; i++)
            {
                FieldInfo[] fields = chain[i].GetFields(flags);
                Array.Sort(fields, CompareMetadata);
                for (int f = 0; f < fields.Length; f++)
                    if (ShouldDisplay(fields[f]))
                        result.Add(FieldDrawInfo.Create(fields[f]));

                PropertyInfo[] properties = chain[i].GetProperties(flags);
                Array.Sort(properties, CompareMetadata);
                for (int p = 0; p < properties.Length; p++)
                    if (ShouldDisplay(properties[p]))
                        result.Add(FieldDrawInfo.Create(properties[p]));
            }

            FieldDrawInfo[] drawn = result.ToArray();
            FieldCache[type] = drawn;
            return drawn;
        }

        /// <summary>
        /// 注册了自定义绘制器的属性会显示。
        /// 只有 getter，或 setter 不是 public，并且属性或自动属性后备字段上有 SerializeField 时，显示为只读。
        /// </summary>
        private static bool ShouldDisplay(PropertyInfo property)
        {
            if (property.GetIndexParameters().Length > 0)
                return false;

            MethodInfo getter = property.GetGetMethod(true);
            if (getter == null || getter.IsStatic)
                return false;

            if (property.IsDefined(typeof(HideInInspector), false))
                return false;

            if (MyCustomPropertyDrawer.Find(property) != null)
                return true;

            if (property.IsDefined(typeof(NonSerializedAttribute), false) || !HasSerializeField(property))
                return false;

            MethodInfo setter = property.GetSetMethod(true);
            return setter == null || !setter.IsPublic;
        }

        private static bool HasSerializeField(PropertyInfo property)
        {
            if (property.IsDefined(typeof(SerializeField), false))
                return true;

            FieldInfo backing = GetBackingField(property);
            return backing != null && backing.IsDefined(typeof(SerializeField), false);
        }

        private static FieldInfo GetBackingField(PropertyInfo property)
        {
            if (property.DeclaringType == null)
                return null;

            return property.DeclaringType.GetField(
                "<" + property.Name + ">k__BackingField",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        }

        private static bool TryGetAutoProperty(FieldInfo field, out PropertyInfo property)
        {
            property = null;
            const string suffix = ">k__BackingField";
            string name = field.Name;
            if (name.Length <= suffix.Length + 1 || name[0] != '<' || !name.EndsWith(suffix, StringComparison.Ordinal))
                return false;

            if (field.DeclaringType == null)
                return false;

            string propertyName = name.Substring(1, name.Length - suffix.Length - 1);
            property = field.DeclaringType.GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            return property != null;
        }

        private static int CompareMetadata(MemberInfo left, MemberInfo right)
        {
            return left.MetadataToken.CompareTo(right.MetadataToken);
        }

        private static bool DrawFields(object owner, Type type, string path, int depth, GameObject source = null, int scriptIndex = -1)
        {
            FieldDrawInfo[] fields = GetFields(type);
            bool any = false;
            for (int i = 0; i < fields.Length; i++)
            {
                FieldDrawInfo info = fields[i];
                try
                {
                    object target = owner;
                    if (depth == 0 && source != null)
                        target = GetScriptAt(source, scriptIndex);
                    if (target == null)
                        continue;

                    if (DrawField(target, info, path, depth))
                        any = true;
                }
                catch (Exception exception)
                {
                    EditorGUILayout.HelpBox(info.Label.text + ": " + exception.Message, MessageType.Error);
                }
            }

            return any;
        }

        private static bool DrawField(object owner, FieldDrawInfo info, string path, int depth)
        {
            if (info.Space != null)
                EditorGUILayout.Space(info.Space.height);
            if (info.Header != null && !string.IsNullOrEmpty(info.Header.header))
                EditorGUILayout.LabelField(info.Header.header, EditorStyles.boldLabel);

            if (info.ReadOnly)
                Context.ReadOnly++;

            try
            {
                string memberName = info.MemberName;
                object value = GetMemberValue(info, owner);
                bool changed = false;
                bool wasEnabled = GUI.enabled;
                if (Context.ReadOnly > 0 && info.Drawer == null)
                    GUI.enabled = false;

                object updated;
                try
                {
                    updated = DrawValue(info.Label, info.ValueType, value, path + "/" + memberName, info, depth, false, ref changed);
                }
                finally
                {
                    GUI.enabled = wasEnabled;
                }

                if (Context.ReadOnly > 0 || !changed || info.Field == null || info.Field.IsStatic || info.Field.IsInitOnly || info.Field.IsLiteral)
                    return false;

                info.Field.SetValue(owner, updated);
                return true;
            }
            finally
            {
                if (info.ReadOnly)
                    Context.ReadOnly--;
            }
        }

        private static object GetMemberValue(FieldDrawInfo info, object owner)
        {
            if (info.Field != null)
                return info.Field.GetValue(info.Field.IsStatic ? null : owner);

            MethodInfo getter = info.Property.GetGetMethod(true);
            if (getter == null)
                return null;

            return info.Property.GetValue(getter.IsStatic ? null : owner);
        }

        private static object DrawValue(GUIContent label, Type type, object value, string path, FieldDrawInfo info, int depth, bool polymorphic, ref bool changed)
        {
            if (type == null || depth > MaxDepth)
            {
                EditorGUILayout.LabelField(label, "Nested too deeply");
                return value;
            }

            MyCustomPropertyDrawer drawer = info?.Drawer;
            if (drawer != null)
            {
                if (drawer.OnGUI(label, ref value, path))
                    changed = true;
                return value;
            }

            bool managedReference = polymorphic || (info != null && info.SerializeReference);
            if (managedReference && !type.IsValueType && type != typeof(string) && !type.IsArray && !IsList(type) && !typeof(Object).IsAssignableFrom(type))
                return DrawSerializeReference(label, type, value, path, depth, ref changed);

            if (type.IsEnum)
                return DrawEnum(label, type, value, ref changed);
            if (TryDrawPrimitive(label, type, value, info, ref changed, out object primitive))
                return primitive;
            if (typeof(Object).IsAssignableFrom(type))
                return DrawUnityObject(label, type, value, ref changed);
            if (TryDrawUnityStruct(label, type, value, path, info, ref changed, out object unityStruct))
                return unityStruct;
            if (type == typeof(AnimationCurve))
                return DrawCurve(label, value as AnimationCurve, ref changed);
            if (type == typeof(Gradient))
                return DrawGradient(label, value as Gradient, ref changed);
            if (typeof(UnityEventBase).IsAssignableFrom(type) || type == typeof(GUIStyle))
            {
                EditorGUILayout.LabelField(label, value == null ? "None" : type.Name);
                return value;
            }

            if (type.IsArray)
                return DrawArray(label, type, value as Array, path, info, depth, ref changed);
            if (IsList(type))
                return DrawList(label, type, value as IList, path, info, depth, ref changed);
            if (IsSerializableType(type))
                return DrawComposite(label, type, value, path, depth, ref changed);

            EditorGUILayout.LabelField(label, type.Name);
            return value;
        }

        private static object DrawSerializeReference(GUIContent label, Type fieldType, object value, string path, int depth, ref bool changed)
        {
            Type shown = value == null ? fieldType : value.GetType();
            GUIContent title = new(value == null ? label.text : label.text + " (" + shown.Name + ")", label.tooltip);
            if (!Foldout(path, title))
                return value;

            EditorGUI.indentLevel++;
            try
            {
                if (value == null)
                    return DrawLabeledNull(new GUIContent("Reference"), fieldType, ref changed);

                if (!shown.IsValueType && !Context.Visited.Add(value))
                {
                    EditorGUILayout.LabelField("Circular reference");
                    return value;
                }

                try
                {
                    DrawFields(value, shown, path, depth + 1);
                }
                finally
                {
                    if (!shown.IsValueType)
                        Context.Visited.Remove(value);
                }

                return value;
            }
            finally
            {
                EditorGUI.indentLevel--;
            }
        }

        private static object DrawComposite(GUIContent label, Type type, object value, string path, int depth, ref bool changed)
        {
            if (value == null)
            {
                if (!type.IsValueType)
                    return DrawLabeledNull(label, type, ref changed);

                value = Activator.CreateInstance(type);
                changed = true;
            }

            if (!Foldout(path, label))
                return value;

            bool trackVisit = !type.IsValueType;
            if (trackVisit && !Context.Visited.Add(value))
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField("Circular reference");
                EditorGUI.indentLevel--;
                return value;
            }

            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = indent + 1;
            bool childChanged = false;
            try
            {
                childChanged = DrawFields(value, type, path, depth + 1);
            }
            finally
            {
                EditorGUI.indentLevel = indent;
                if (trackVisit)
                    Context.Visited.Remove(value);
            }

            if (childChanged && type.IsValueType)
                changed = true;
            return value;
        }

        private static object DrawLabeledNull(GUIContent label, Type type, ref bool changed)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel(label);
            EditorGUILayout.LabelField("None (" + type.Name + ")");
            bool create = GUI.enabled && Context.ReadOnly == 0 && CanCreate(type) && GUILayout.Button("New", GUILayout.Width(CreateButtonWidth));
            EditorGUILayout.EndHorizontal();
            if (!create)
                return null;

            changed = true;
            return CreateDefault(type);
        }

        private static object DrawArray(GUIContent label, Type type, Array array, string path, FieldDrawInfo info, int depth, ref bool changed)
        {
            if (!Foldout(path, label))
                return array;

            Type elementType = type.GetElementType();
            int size = array?.Length ?? 0;
            EditorGUI.indentLevel++;
            try
            {
                EditorGUI.BeginChangeCheck();
                int newSize = Mathf.Max(0, EditorGUILayout.IntField(SizeLabel, size));
                bool sizeChanged = EditorGUI.EndChangeCheck();
                if (sizeChanged)
                {
                    Array resized = Array.CreateInstance(elementType, newSize);
                    if (array != null)
                        Array.Copy(array, resized, Math.Min(size, newSize));
                    for (int i = size; i < newSize; i++)
                        resized.SetValue(CreateDefault(elementType), i);
                    array = resized;
                    changed = true;
                }

                if (array == null)
                    return null;

                bool polymorphic = info != null && info.SerializeReference && IsPolymorphicElement(elementType);
                for (int i = 0; i < array.Length; i++)
                {
                    bool elementChanged = false;
                    object updated = DrawValue(GetElementLabel(i), elementType, array.GetValue(i), path + "/" + i, null, depth + 1, polymorphic, ref elementChanged);
                    if (elementChanged)
                        array.SetValue(updated, i);
                }

                return array;
            }
            finally
            {
                EditorGUI.indentLevel--;
            }
        }

        private static object DrawList(GUIContent label, Type type, IList list, string path, FieldDrawInfo info, int depth, ref bool changed)
        {
            if (!Foldout(path, label))
                return list;

            Type elementType = type.GetGenericArguments()[0];
            int size = list?.Count ?? 0;
            EditorGUI.indentLevel++;
            try
            {
                EditorGUI.BeginChangeCheck();
                int newSize = Mathf.Max(0, EditorGUILayout.IntField(SizeLabel, size));
                bool sizeChanged = EditorGUI.EndChangeCheck();
                if (sizeChanged || (list == null && newSize > 0))
                {
                    if (list == null)
                        list = (IList)Activator.CreateInstance(type);

                    while (list.Count < newSize)
                        list.Add(CreateDefault(elementType));
                    while (list.Count > newSize)
                        list.RemoveAt(list.Count - 1);
                    changed = true;
                }

                if (list == null)
                    return null;

                bool polymorphic = info != null && info.SerializeReference && IsPolymorphicElement(elementType);
                for (int i = 0; i < list.Count; i++)
                {
                    bool elementChanged = false;
                    object updated = DrawValue(GetElementLabel(i), elementType, list[i], path + "/" + i, null, depth + 1, polymorphic, ref elementChanged);
                    if (elementChanged)
                        list[i] = updated;
                }

                return list;
            }
            finally
            {
                EditorGUI.indentLevel--;
            }
        }

        private static bool IsPolymorphicElement(Type elementType)
        {
            return !elementType.IsValueType && elementType != typeof(string) && !typeof(Object).IsAssignableFrom(elementType);
        }

        private static object DrawEnum(GUIContent label, Type type, object value, ref bool changed)
        {
            Enum current = value as Enum ?? (Enum)Activator.CreateInstance(type);
            EditorGUI.BeginChangeCheck();
            Enum edited = type.IsDefined(typeof(FlagsAttribute), false)
                ? EditorGUILayout.EnumFlagsField(label, current)
                : EditorGUILayout.EnumPopup(label, current);
            if (!EditorGUI.EndChangeCheck())
                return current;

            changed = true;
            return edited;
        }

        private static bool TryDrawPrimitive(GUIContent label, Type type, object value, FieldDrawInfo info, ref bool changed, out object result)
        {
            result = value;
            if (type == typeof(string))
            {
                result = DrawString(label, value as string ?? string.Empty, info, ref changed);
                return true;
            }

            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Boolean:
                case TypeCode.Char:
                case TypeCode.SByte:
                case TypeCode.Byte:
                case TypeCode.Int16:
                case TypeCode.UInt16:
                case TypeCode.Int32:
                case TypeCode.UInt32:
                case TypeCode.Int64:
                case TypeCode.UInt64:
                case TypeCode.Single:
                case TypeCode.Double:
                    break;
                default:
                    return false;
            }

            if (info?.Range != null && type == typeof(float))
            {
                float current = value is float number ? number : 0f;
                EditorGUI.BeginChangeCheck();
                float edited = EditorGUILayout.Slider(label, current, info.Range.min, info.Range.max);
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                result = edited;
                return true;
            }

            if (info?.Range != null && type == typeof(int))
            {
                int current = value is int number ? number : 0;
                EditorGUI.BeginChangeCheck();
                int edited = EditorGUILayout.IntSlider(label, current, (int)info.Range.min, (int)info.Range.max);
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                result = edited;
                return true;
            }

            bool delayed = info?.Delayed != null;
            EditorGUI.BeginChangeCheck();
            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Boolean:
                    result = EditorGUILayout.Toggle(label, value is bool flag && flag);
                    break;
                case TypeCode.Char:
                {
                    string text = value is char character && character != '\0' ? character.ToString() : string.Empty;
                    text = delayed ? EditorGUILayout.DelayedTextField(label, text) : EditorGUILayout.TextField(label, text);
                    result = string.IsNullOrEmpty(text) ? '\0' : text[0];
                    break;
                }
                case TypeCode.SByte:
                    result = (sbyte)Mathf.Clamp(DrawInt(label, Convert.ToInt32(value), delayed), sbyte.MinValue, sbyte.MaxValue);
                    break;
                case TypeCode.Byte:
                    result = (byte)Mathf.Clamp(DrawInt(label, Convert.ToInt32(value), delayed), byte.MinValue, byte.MaxValue);
                    break;
                case TypeCode.Int16:
                    result = (short)Mathf.Clamp(DrawInt(label, Convert.ToInt32(value), delayed), short.MinValue, short.MaxValue);
                    break;
                case TypeCode.UInt16:
                    result = (ushort)Mathf.Clamp(DrawInt(label, Convert.ToInt32(value), delayed), ushort.MinValue, ushort.MaxValue);
                    break;
                case TypeCode.Int32:
                {
                    int current = value is int number ? number : 0;
                    result = DrawInt(label, current, delayed);
                    break;
                }
                case TypeCode.UInt32:
                {
                    long edited = DrawLong(label, Convert.ToInt64(value));
                    const long max = uint.MaxValue;
                    if (edited < 0L)
                        edited = 0L;
                    else if (edited > max)
                        edited = max;
                    result = (uint)edited;
                    break;
                }
                case TypeCode.Int64:
                {
                    long current = value is long number ? number : 0L;
                    result = DrawLong(label, current);
                    break;
                }
                case TypeCode.UInt64:
                {
                    ulong current = value is ulong number ? number : 0UL;
                    long shown = current > long.MaxValue ? long.MaxValue : (long)current;
                    long edited = DrawLong(label, shown);
                    result = edited < 0 ? 0UL : (ulong)edited;
                    break;
                }
                case TypeCode.Single:
                {
                    float current = value is float number ? number : 0f;
                    result = delayed ? EditorGUILayout.DelayedFloatField(label, current) : EditorGUILayout.FloatField(label, current);
                    break;
                }
                case TypeCode.Double:
                {
                    double current = value is double number ? number : 0d;
                    result = delayed ? EditorGUILayout.DelayedDoubleField(label, current) : EditorGUILayout.DoubleField(label, current);
                    break;
                }
            }

            if (EditorGUI.EndChangeCheck())
                changed = true;

            result = ApplyMin(result, type, info?.Min, ref changed, value);
            return true;
        }

        private static int DrawInt(GUIContent label, int value, bool delayed)
        {
            return delayed ? EditorGUILayout.DelayedIntField(label, value) : EditorGUILayout.IntField(label, value);
        }

        private static long DrawLong(GUIContent label, long value)
        {
            return EditorGUILayout.LongField(label, value);
        }

        private static string DrawString(GUIContent label, string value, FieldDrawInfo info, ref bool changed)
        {
            EditorGUI.BeginChangeCheck();
            string edited;
            if (info?.TextArea != null)
            {
                EditorGUILayout.LabelField(label);
                float height = EditorGUIUtility.singleLineHeight * Mathf.Max(1, info.TextArea.minLines) + 6f;
                edited = EditorGUILayout.TextArea(value, GUILayout.MinHeight(height));
            }
            else if (info?.Multiline != null)
            {
                EditorGUILayout.LabelField(label);
                float height = EditorGUIUtility.singleLineHeight * Mathf.Max(1, info.Multiline.lines) + 6f;
                edited = EditorGUILayout.TextArea(value, GUILayout.MinHeight(height));
            }
            else if (info?.Delayed != null)
            {
                edited = EditorGUILayout.DelayedTextField(label, value);
            }
            else
            {
                edited = EditorGUILayout.TextField(label, value);
            }

            if (EditorGUI.EndChangeCheck())
                changed = true;
            return edited;
        }

        private static object ApplyMin(object edited, Type type, MinAttribute min, ref bool changed, object original)
        {
            if (min == null || edited == null)
                return edited;

            object clamped = edited;
            double limit = min.min;
            if (type == typeof(float))
                clamped = Mathf.Max((float)edited, (float)limit);
            else if (type == typeof(double))
                clamped = Math.Max((double)edited, limit);
            else if (type == typeof(int))
                clamped = Math.Max((int)edited, (int)limit);
            else if (type == typeof(long))
                clamped = Math.Max((long)edited, (long)limit);
            else
                return edited;

            if (!Equals(clamped, original))
                changed = true;
            return clamped;
        }

        private static object DrawUnityObject(GUIContent label, Type type, object value, ref bool changed)
        {
            EditorGUI.BeginChangeCheck();
            Object edited = EditorGUILayout.ObjectField(label, value as Object, type, true);
            if (!EditorGUI.EndChangeCheck())
                return value;

            changed = true;
            return edited;
        }

        private static bool TryDrawUnityStruct(GUIContent label, Type type, object value, string path, FieldDrawInfo info, ref bool changed, out object result)
        {
            if (type == typeof(Vector2))
            {
                Vector2 current = value is Vector2 vector ? vector : Vector2.zero;
                EditorGUI.BeginChangeCheck();
                Vector2 edited = EditorGUILayout.Vector2Field(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Vector3))
            {
                Vector3 current = value is Vector3 vector ? vector : Vector3.zero;
                EditorGUI.BeginChangeCheck();
                Vector3 edited = EditorGUILayout.Vector3Field(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Vector4))
            {
                Vector4 current = value is Vector4 vector ? vector : Vector4.zero;
                EditorGUI.BeginChangeCheck();
                Vector4 edited = EditorGUILayout.Vector4Field(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Vector2Int))
            {
                Vector2Int current = value is Vector2Int vector ? vector : Vector2Int.zero;
                EditorGUI.BeginChangeCheck();
                Vector2Int edited = EditorGUILayout.Vector2IntField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Vector3Int))
            {
                Vector3Int current = value is Vector3Int vector ? vector : Vector3Int.zero;
                EditorGUI.BeginChangeCheck();
                Vector3Int edited = EditorGUILayout.Vector3IntField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Quaternion))
            {
                result = DrawQuaternion(label, value is Quaternion rotation ? rotation : Quaternion.identity, path, ref changed);
                return true;
            }

            if (type == typeof(Color))
            {
                Color current = value is Color color ? color : Color.white;
                EditorGUI.BeginChangeCheck();
                Color edited = info?.ColorUsage != null
                    ? EditorGUILayout.ColorField(label, current, true, info.ColorUsage.showAlpha, info.ColorUsage.hdr)
                    : EditorGUILayout.ColorField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Color32))
            {
                Color32 current = value is Color32 color ? color : new Color32(255, 255, 255, 255);
                EditorGUI.BeginChangeCheck();
                Color edited = EditorGUILayout.ColorField(label, current);
                result = (Color32)edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Rect))
            {
                Rect current = value is Rect rect ? rect : default;
                EditorGUI.BeginChangeCheck();
                Rect edited = EditorGUILayout.RectField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(RectInt))
            {
                RectInt current = value is RectInt rect ? rect : default;
                EditorGUI.BeginChangeCheck();
                RectInt edited = EditorGUILayout.RectIntField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(Bounds))
            {
                Bounds current = value is Bounds bounds ? bounds : default;
                EditorGUI.BeginChangeCheck();
                Bounds edited = EditorGUILayout.BoundsField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(BoundsInt))
            {
                BoundsInt current = value is BoundsInt bounds ? bounds : default;
                EditorGUI.BeginChangeCheck();
                BoundsInt edited = EditorGUILayout.BoundsIntField(label, current);
                result = edited;
                if (EditorGUI.EndChangeCheck())
                    changed = true;
                return true;
            }

            if (type == typeof(LayerMask))
            {
                result = DrawLayerMask(label, value is LayerMask mask ? mask : default, ref changed);
                return true;
            }

            if (type == typeof(Matrix4x4))
            {
                result = DrawMatrix(label, value is Matrix4x4 matrix ? matrix : Matrix4x4.identity, ref changed);
                return true;
            }

            result = null;
            return false;
        }

        private static Quaternion DrawQuaternion(GUIContent label, Quaternion rotation, string path, ref bool changed)
        {
            if (!QuaternionEulers.TryGetValue(path, out Vector3 euler))
                euler = rotation.eulerAngles;
            else if (GUIUtility.hotControl == 0 && Quaternion.Angle(Quaternion.Euler(euler), rotation) > 0.1f)
                euler = rotation.eulerAngles;

            EditorGUI.BeginChangeCheck();
            Vector3 edited = EditorGUILayout.Vector3Field(label, euler);
            QuaternionEulers[path] = edited;
            if (!EditorGUI.EndChangeCheck())
                return rotation;

            changed = true;
            return Quaternion.Euler(edited);
        }

        private static LayerMask DrawLayerMask(GUIContent label, LayerMask mask, ref bool changed)
        {
            string[] layers = InternalEditorUtility.layers;
            int concatenated = InternalEditorUtility.LayerMaskToConcatenatedLayersMask(mask);
            EditorGUI.BeginChangeCheck();
            int edited = EditorGUILayout.MaskField(label, concatenated, layers);
            if (!EditorGUI.EndChangeCheck())
                return mask;

            changed = true;
            return InternalEditorUtility.ConcatenatedLayersMaskToLayerMask(edited);
        }

        private static Matrix4x4 DrawMatrix(GUIContent label, Matrix4x4 matrix, ref bool changed)
        {
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            Vector4 row0 = EditorGUILayout.Vector4Field("E0", matrix.GetRow(0));
            Vector4 row1 = EditorGUILayout.Vector4Field("E1", matrix.GetRow(1));
            Vector4 row2 = EditorGUILayout.Vector4Field("E2", matrix.GetRow(2));
            Vector4 row3 = EditorGUILayout.Vector4Field("E3", matrix.GetRow(3));
            if (!EditorGUI.EndChangeCheck())
                return matrix;

            changed = true;
            matrix.SetRow(0, row0);
            matrix.SetRow(1, row1);
            matrix.SetRow(2, row2);
            matrix.SetRow(3, row3);
            return matrix;
        }

        private static AnimationCurve DrawCurve(GUIContent label, AnimationCurve curve, ref bool changed)
        {
            if (curve == null)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PrefixLabel(label);
                bool create = GUILayout.Button("New", GUILayout.Width(CreateButtonWidth));
                EditorGUILayout.EndHorizontal();
                if (!create)
                    return null;

                changed = true;
                return new AnimationCurve();
            }

            EditorGUI.BeginChangeCheck();
            AnimationCurve edited = EditorGUILayout.CurveField(label, curve);
            if (!EditorGUI.EndChangeCheck())
                return curve;

            changed = true;
            return edited;
        }

        private static Gradient DrawGradient(GUIContent label, Gradient gradient, ref bool changed)
        {
            if (gradient == null)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PrefixLabel(label);
                bool create = GUILayout.Button("New", GUILayout.Width(CreateButtonWidth));
                EditorGUILayout.EndHorizontal();
                if (!create)
                    return null;

                changed = true;
                return new Gradient();
            }

            EditorGUI.BeginChangeCheck();
            Gradient edited = EditorGUILayout.GradientField(label, gradient);
            if (!EditorGUI.EndChangeCheck())
                return gradient;

            changed = true;
            return edited;
        }

        private static bool IsList(Type type)
        {
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);
        }

        private static bool CanCreate(Type type)
        {
            return !type.IsAbstract && !type.IsInterface && !type.IsGenericTypeDefinition && type.GetConstructor(Type.EmptyTypes) != null;
        }

        private static object CreateDefault(Type type)
        {
            if (type == null)
                return null;
            if (type == typeof(string))
                return string.Empty;
            if (typeof(Object).IsAssignableFrom(type))
                return null;
            if (type == typeof(AnimationCurve))
                return new AnimationCurve();
            if (type == typeof(Gradient))
                return new Gradient();
            if (type.IsArray)
                return Array.CreateInstance(type.GetElementType(), 0);
            if (IsList(type))
                try
                {
                    return Activator.CreateInstance(type);
                }
                catch (Exception)
                {
                    return null;
                }

            if (type.IsValueType)
                return Activator.CreateInstance(type);
            if (!CanCreate(type))
                return null;

            try
            {
                return Activator.CreateInstance(type);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool Foldout(string key, GUIContent label, bool defaultExpanded = true)
        {
            if (!Foldouts.TryGetValue(key, out bool expanded))
                expanded = defaultExpanded;

            bool enabled = GUI.enabled;
            GUI.enabled = true;
            expanded = EditorGUILayout.Foldout(expanded, label, true);
            GUI.enabled = enabled;
            Foldouts[key] = expanded;
            return expanded;
        }

        private static GUIContent GetElementLabel(int index)
        {
            while (ElementLabels.Count <= index)
                ElementLabels.Add(new GUIContent("Element " + ElementLabels.Count));
            return ElementLabels[index];
        }


        private sealed class DrawContext
        {
            public readonly HashSet<object> Visited = new(ReferenceComparer.Instance);
            public int ReadOnly;
        }


        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new();

            public new bool Equals(object x, object y)
            {
                return ReferenceEquals(x, y);
            }

            public int GetHashCode(object obj)
            {
                return RuntimeHelpers.GetHashCode(obj);
            }
        }


        private sealed class FieldDrawInfo
        {
            public ColorUsageAttribute ColorUsage;
            public DelayedAttribute Delayed;
            public MyCustomPropertyDrawer Drawer;
            public FieldInfo Field;
            public HeaderAttribute Header;
            public GUIContent Label;
            public MinAttribute Min;
            public MultilineAttribute Multiline;
            public PropertyInfo Property;
            public RangeAttribute Range;
            public bool ReadOnly;
            public bool SerializeReference;
            public SpaceAttribute Space;
            public TextAreaAttribute TextArea;

            public Type ValueType => Field != null ? Field.FieldType : Property.PropertyType;

            public string MemberName => Field != null ? Field.Name : Property.Name;

            public static FieldDrawInfo Create(FieldInfo field)
            {
                string name = field.Name;
                int end = name.IndexOf(">k__BackingField", StringComparison.Ordinal);
                if (name.Length > 0 && name[0] == '<' && end > 1)
                    name = name.Substring(1, end - 1);

                TooltipAttribute tooltip = field.GetCustomAttribute<TooltipAttribute>(false);
                return new FieldDrawInfo
                {
                    Field = field,
                    Label = new GUIContent(ObjectNames.NicifyVariableName(name), tooltip == null ? null : tooltip.tooltip),
                    SerializeReference = field.IsDefined(typeof(SerializeReference), false),
                    Range = field.GetCustomAttribute<RangeAttribute>(false),
                    Min = field.GetCustomAttribute<MinAttribute>(false),
                    TextArea = field.GetCustomAttribute<TextAreaAttribute>(false),
                    Multiline = field.GetCustomAttribute<MultilineAttribute>(false),
                    Header = field.GetCustomAttribute<HeaderAttribute>(false),
                    Space = field.GetCustomAttribute<SpaceAttribute>(false),
                    Delayed = field.GetCustomAttribute<DelayedAttribute>(false),
                    ColorUsage = field.GetCustomAttribute<ColorUsageAttribute>(false),
                    Drawer = MyCustomPropertyDrawer.Find(field)
                };
            }

            public static FieldDrawInfo Create(PropertyInfo property)
            {
                TooltipAttribute tooltip = property.GetCustomAttribute<TooltipAttribute>(false);
                MethodInfo setter = property.GetSetMethod(true);
                return new FieldDrawInfo
                {
                    Property = property,
                    Label = new GUIContent(ObjectNames.NicifyVariableName(property.Name), tooltip == null ? null : tooltip.tooltip),
                    SerializeReference = property.IsDefined(typeof(SerializeReference), false),
                    Range = property.GetCustomAttribute<RangeAttribute>(false),
                    Min = property.GetCustomAttribute<MinAttribute>(false),
                    TextArea = property.GetCustomAttribute<TextAreaAttribute>(false),
                    Multiline = property.GetCustomAttribute<MultilineAttribute>(false),
                    Header = property.GetCustomAttribute<HeaderAttribute>(false),
                    Space = property.GetCustomAttribute<SpaceAttribute>(false),
                    Delayed = property.GetCustomAttribute<DelayedAttribute>(false),
                    ColorUsage = property.GetCustomAttribute<ColorUsageAttribute>(false),
                    ReadOnly = setter == null || !setter.IsPublic,
                    Drawer = MyCustomPropertyDrawer.Find(property)
                };
            }
        }
    }
}