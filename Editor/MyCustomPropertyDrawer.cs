using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace UniScript.Editor
{
    /// <summary>
    /// 自定义特性的绘制器，对应 Unity 的 PropertyDrawer。
    /// OnGUI 返回 true 时，调用方会把修改后的 value 写回字段。
    /// </summary>
    public abstract class MyCustomPropertyDrawer
    {
        private static readonly Dictionary<string, bool> Foldouts = new();
        private static Dictionary<Type, MyCustomPropertyDrawer> _drawers;

        public abstract Type AttributeType { get; }

        public abstract bool OnGUI(GUIContent label, ref object value, string path);

        public static MyCustomPropertyDrawer Find(MemberInfo member)
        {
            if (member == null)
                return null;

            EnsureDrawers();
            object[] attributes = member.GetCustomAttributes(typeof(MyCustomDrawerAttribute), false);
            for (int i = 0; i < attributes.Length; i++)
                if (_drawers.TryGetValue(attributes[i].GetType(), out MyCustomPropertyDrawer drawer))
                    return drawer;

            return null;
        }

        protected static bool Foldout(string path, GUIContent label, bool defaultExpanded = false)
        {
            if (!Foldouts.TryGetValue(path, out bool expanded))
                expanded = defaultExpanded;

            expanded = EditorGUILayout.Foldout(expanded, label, true);
            Foldouts[path] = expanded;
            return expanded;
        }

        private static void EnsureDrawers()
        {
            if (_drawers != null)
                return;

            _drawers = new Dictionary<Type, MyCustomPropertyDrawer>();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<MyCustomPropertyDrawer>())
            {
                if (type.IsAbstract || type.IsGenericTypeDefinition)
                    continue;

                MyCustomPropertyDrawer drawer = (MyCustomPropertyDrawer)Activator.CreateInstance(type);
                if (drawer.AttributeType == null || _drawers.ContainsKey(drawer.AttributeType))
                    continue;

                _drawers.Add(drawer.AttributeType, drawer);
            }
        }
    }
}