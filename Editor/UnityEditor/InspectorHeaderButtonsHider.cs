using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEditor;

namespace MinimalEditor.Editor
{
    // Removes Unity's help and preset buttons from Inspector headers by editing the lists of header item
    // callbacks that Unity fills while it draws Inspector headers. Earlier Editors share one list. Unity
    // 7000.0.0a23 keeps one list per inspected type and creates each list the first time it draws that type.
    // Editor configuration persists across Play Mode sessions.
#if UNITY_6000_5_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static partial class InspectorHeaderButtonsHider
    {
        const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const double FallbackPollIntervalSeconds = 15d;

        internal enum Button
        {
            Help,
            Preset
        }

        readonly struct Removal
        {
            internal readonly Button Button;
            internal readonly IList List;
            internal readonly Delegate Callback;

            internal Removal(Button button, IList list, Delegate callback)
            {
                Button = button;
                List = list;
                Callback = callback;
            }
        }

        static readonly Assembly EditorAssembly = typeof(UnityEditor.Editor).Assembly;
        static readonly FieldInfo HeaderItemsField =
            typeof(EditorGUIUtility).GetField("s_EditorHeaderItemsMethods", AnyStatic);
        static readonly FieldInfo HeaderItemsByTypeField =
            typeof(EditorGUIUtility).GetField("s_EditorHeaderItemsByTargetType", AnyStatic);
        static readonly Type HeaderItemAttributeType = EditorAssembly.GetType("UnityEditor.EditorHeaderItemAttribute");
        // The preset button lives in a separate Editor module, so both are found through Unity's attribute scan.
        static readonly MethodInfo HelpMethod = FindHeaderItem("UnityEditor.EditorGUI", "HelpIconButton");
        static readonly MethodInfo PresetMethod = FindHeaderItem("UnityEditor.Presets.PresetSelector", "DrawPresetButton");
        static readonly MethodInfo RepaintAllInspectorsMethod =
            EditorAssembly.GetType("UnityEditor.InspectorWindow")?.GetMethod("RepaintAllInspectors", AnyStatic);

        // Callbacks removed by this hider and the list each came from, so they can be put back in Unity's order.
        static readonly List<Removal> s_Removed = new List<Removal>();
        static bool s_Active;
        static int s_KnownListCount = -1;
        static double s_LastPollTimestamp;

        internal static bool IsSupported =>
            HeaderItemsField != null && typeof(IList).IsAssignableFrom(HeaderItemsField.FieldType) ||
            HeaderItemsByTypeField != null && typeof(IDictionary).IsAssignableFrom(HeaderItemsByTypeField.FieldType);

        internal static bool IsButtonSupported(Button button) => IsSupported && GetMethod(button) != null;

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeInitializing]
#else
        [InitializeOnLoadMethod]
#endif
        static void Initialize()
        {
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
#endif
            Apply();
        }

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeUnloading]
#endif
        static void Shutdown()
        {
            EditorApplication.update -= Poll;
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
#endif
            // Unity's lists belong to the Editor. Put back what this code removed before it unloads.
            Restore(Button.Help);
            Restore(Button.Preset);
            s_Removed.Clear();
            s_Active = false;
            s_KnownListCount = -1;
            s_LastPollTimestamp = 0d;
        }

        internal static bool HideHelp
        {
            get => UnityEditorPreferences.HideInspectorHelpButton;
            set
            {
                if (HideHelp == value) return;
                UnityEditorPreferences.HideInspectorHelpButton = value;
                Apply();
            }
        }

        internal static bool HidePreset
        {
            get => UnityEditorPreferences.HideInspectorPresetButton;
            set
            {
                if (HidePreset == value) return;
                UnityEditorPreferences.HideInspectorPresetButton = value;
                Apply();
            }
        }

        internal static void Apply()
        {
            if (!IsSupported) return;

            var hideHelp = HideHelp;
            var hidePreset = HidePreset;
            s_Active = hideHelp || hidePreset;
            var changed = ApplyButton(Button.Help, hideHelp);
            changed |= ApplyButton(Button.Preset, hidePreset);
            s_KnownListCount = CountLists();
            if (changed) RepaintInspectors();
        }

        static void Poll()
        {
            // Unity fills header item lists lazily while drawing Inspector headers, so check for new lists each update.
            if (s_Active && CountLists() != s_KnownListCount)
            {
                Apply();
                return;
            }

            if (EditorApplication.timeSinceStartup - s_LastPollTimestamp < FallbackPollIntervalSeconds) return;
            s_LastPollTimestamp = EditorApplication.timeSinceStartup;
            if (HideHelp || HidePreset)
                Apply();
        }

        static bool ApplyButton(Button button, bool hide)
        {
            return hide ? Remove(button) : Restore(button);
        }

        static bool Remove(Button button)
        {
            var method = GetMethod(button);
            if (method == null) return false;

            var changed = false;
            try
            {
                foreach (var list in GetLists())
                {
                    for (var i = list.Count - 1; i >= 0; i--)
                    {
                        if (!(list[i] is Delegate callback) || GetCallbackMethod(callback) != method) continue;
                        list.RemoveAt(i);
                        s_Removed.Add(new Removal(button, list, callback));
                        changed = true;
                    }
                }
            }
            catch
            {
                // Fail silently for editor-internal layout/runtime changes.
            }
            return changed;
        }

        static bool Restore(Button button)
        {
            var changed = false;
            for (var i = s_Removed.Count - 1; i >= 0; i--)
            {
                var removal = s_Removed[i];
                if (removal.Button != button) continue;
                s_Removed.RemoveAt(i);
                changed |= Insert(removal.List, removal.Callback);
            }
            return changed;
        }

        static bool Insert(IList list, Delegate callback)
        {
            try
            {
                var method = GetCallbackMethod(callback);
                foreach (var item in list)
                {
                    if (GetCallbackMethod(item) == method)
                        return false;
                }

                var order = GetCallbackOrder(method);
                var index = list.Count;
                for (var i = 0; i < list.Count; i++)
                {
                    if (GetCallbackOrder(GetCallbackMethod(list[i])) > order)
                    {
                        index = i;
                        break;
                    }
                }
                list.Insert(index, callback);
                return true;
            }
            catch
            {
                return false;
            }
        }

        static MethodInfo FindHeaderItem(string typeName, string methodName)
        {
            if (HeaderItemAttributeType == null) return null;
            try
            {
                foreach (var method in TypeCache.GetMethodsWithAttribute(HeaderItemAttributeType))
                {
                    if (method.IsStatic && method.Name == methodName && method.DeclaringType?.FullName == typeName)
                        return method;
                }
            }
            catch
            {
                // Fail closed when Unity changes how header items are registered.
            }
            return null;
        }

        static List<IList> GetLists()
        {
            var lists = new List<IList>();
            if (HeaderItemsField?.GetValue(null) is IList list)
                lists.Add(list);
            if (HeaderItemsByTypeField?.GetValue(null) is IDictionary listsByType)
            {
                foreach (var value in listsByType.Values)
                {
                    if (value is IList typeList)
                        lists.Add(typeList);
                }
            }
            return lists;
        }

        static int CountLists()
        {
            try
            {
                var count = HeaderItemsField?.GetValue(null) is IList ? 1 : 0;
                if (HeaderItemsByTypeField?.GetValue(null) is IDictionary listsByType)
                    count += listsByType.Count;
                return count;
            }
            catch
            {
                return -1;
            }
        }

        // Unity 7000.0.0a23 wraps header items that use the older signature in a compiler-generated closure
        // that keeps the original delegate.
        static MethodInfo GetCallbackMethod(object item)
        {
            if (!(item is Delegate callback)) return null;
            var target = callback.Target;
            if (target == null || !target.GetType().IsDefined(typeof(CompilerGeneratedAttribute), false))
                return callback.Method;

            foreach (var field in target.GetType().GetFields(AnyInstance))
            {
                if (typeof(Delegate).IsAssignableFrom(field.FieldType) && field.GetValue(target) is Delegate original)
                    return original.Method;
            }
            return callback.Method;
        }

        static MethodInfo GetMethod(Button button)
        {
            return button == Button.Help ? HelpMethod : PresetMethod;
        }

        static int GetCallbackOrder(MethodInfo method)
        {
            if (HeaderItemAttributeType == null || method == null) return 0;
            var attribute = method.GetCustomAttribute(HeaderItemAttributeType);
            if (attribute == null) return 0;
            var property = HeaderItemAttributeType.GetProperty("callbackOrder", AnyInstance);
            if (property?.GetValue(attribute) is int propertyOrder) return propertyOrder;
            var field = HeaderItemAttributeType.GetField("m_CallbackOrder", AnyInstance);
            return field?.GetValue(attribute) is int fieldOrder ? fieldOrder : 0;
        }

        static void RepaintInspectors()
        {
            try
            {
                RepaintAllInspectorsMethod?.Invoke(null, null);
            }
            catch
            {
                // Repainting is cosmetic; the next Inspector repaint shows the change.
            }
        }
    }
}
