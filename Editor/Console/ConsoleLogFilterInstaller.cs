using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace MinimalEditor.Console.Editor
{
    // Keep the configured Editor log handlers across Play Mode transitions.
#if UNITY_6000_5_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static partial class ConsoleLogFilterInstaller
    {
        private const double SyncIntervalSeconds = 0.5d;
        private const double ConsoleRescanIntervalSeconds = 0.25d;
        // Rescans wait at least this many times as long as the previous scan took.
        private const double ConsoleRescanCostFactor = 20d;
        private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(50);

        private static readonly FilterLogHandler s_fullStackFilteringLogHandler = new();
        private static readonly FilterLogHandler s_cleanStackFilteringLogHandler = new();
        private static readonly Type s_logEntryType = typeof(EditorWindow).Assembly.GetType("UnityEditor.LogEntry");
        private static readonly Type s_logEntriesType = typeof(EditorWindow).Assembly.GetType("UnityEditor.LogEntries");
        private static readonly Type s_consoleWindowModeType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ConsoleWindow+Mode");
        private static readonly MethodInfo s_logEntriesClearMethod = GetLogEntriesMethod("Clear");
        private static readonly MethodInfo s_logEntriesGetCountsByTypeMethod = GetLogEntriesMethod("GetCountsByType",
            typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType());
        private static readonly MethodInfo s_logEntriesStartGettingEntriesMethod = GetLogEntriesMethod("StartGettingEntries");
        private static readonly MethodInfo s_logEntriesEndGettingEntriesMethod = GetLogEntriesMethod("EndGettingEntries");
        private static readonly MethodInfo s_logEntriesGetEntryInternalMethod = GetLogEntriesMethod("GetEntryInternal");
        private static readonly MethodInfo s_logEntriesAddMessageMethod = GetLogEntriesAddMessageMethod();
        private static readonly FieldInfo[] s_logEntryFields = s_logEntryType?.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) ?? Array.Empty<FieldInfo>();
        private static readonly FieldInfo s_logEntryMessageField = s_logEntryType?.GetField("message", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_logEntryConditionField = s_logEntryType?.GetField("condition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_logEntryModeField = s_logEntryType?.GetField("mode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_logEntryFileField = s_logEntryType?.GetField("file", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s_logEntryCallstackStartField = s_logEntryType?.GetField("callstackTextStartUTF16", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly int s_warningModeMask = BuildModeMask(modeName =>
            modeName.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0);
        private static readonly int s_errorModeMask = BuildModeMask(modeName =>
            modeName.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 ||
            modeName.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0 ||
            modeName.IndexOf("Assert", StringComparison.OrdinalIgnoreCase) >= 0 ||
            modeName.IndexOf("Fatal", StringComparison.OrdinalIgnoreCase) >= 0);
        private static readonly int s_logModeMask = BuildModeMask(modeName =>
            modeName.IndexOf("Log", StringComparison.OrdinalIgnoreCase) >= 0);
        // LogEntries.Clear keeps sticky rows such as compile errors, so a rewrite must leave them in place.
        private static readonly int s_stickyModeMask = BuildModeMask(modeName =>
            modeName.IndexOf("Sticky", StringComparison.OrdinalIgnoreCase) >= 0);

        private static double s_nextSyncTime;
        private static double s_nextConsoleRescanTime;
        private static bool s_isUpdatingConsoleEntries;
        private static FilterLogHandler s_activeFilteringLogHandler = s_cleanStackFilteringLogHandler;
        private static bool s_cleanStackTracesEnabled = true;
        // A replacement logger may retain our wrapper. Rewrapping it with the same
        // instance would create a cycle, so only reclaim a wrapper we still own.
        private static bool s_hasInstalledLogHandler;
        private static int s_consoleChangeVersion;

        internal static bool AutomaticConsoleEntryMaintenanceEnabled => s_activeFilteringLogHandler.FilteringEnabled;

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeInitializing]
#else
        [InitializeOnLoadMethod]
#endif
        internal static void Initialize()
        {
            ConsoleLogFilterSettings.SettingsChanged -= ApplySettings;
            ConsoleLogFilterSettings.SettingsChanged += ApplySettings;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
            ConsoleWindowUtility.consoleLogsChanged -= OnConsoleLogsChanged;
            ConsoleWindowUtility.consoleLogsChanged += OnConsoleLogsChanged;
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
            ConfigureFromSettings(forceConsoleScan: false);
        }

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeUnloading]
#endif
        internal static void Shutdown()
        {
            ConsoleLogFilterSettings.SettingsChanged -= ApplySettings;
            EditorApplication.update -= OnEditorUpdate;
            ConsoleWindowUtility.consoleLogsChanged -= OnConsoleLogsChanged;
            s_consoleEntryAccess.Invalidate();
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
#endif

            s_fullStackFilteringLogHandler.Configure(false, true, Array.Empty<CompiledRule>());
            s_cleanStackFilteringLogHandler.Configure(false, true, Array.Empty<CompiledRule>());

            var currentHandler = UnityEngine.Debug.unityLogger.logHandler;
            if (IsManagedFilteringHandler(currentHandler) &&
                currentHandler is FilterLogHandler filteringHandler &&
                filteringHandler.Inner != null && !IsManagedFilteringHandler(filteringHandler.Inner))
            {
                UnityEngine.Debug.unityLogger.logHandler = filteringHandler.Inner;
                s_hasInstalledLogHandler = false;
            }
        }

#if UNITY_6000_5_OR_NEWER
        [UnityEngine.OnEnteringPlayMode]
        [UnityEditor.Scripting.LifecycleManagement.OnEnteringEditMode]
#endif
        internal static void OnEnteringMode()
        {
            EnsureLogHandlerState();
        }

#if !UNITY_6000_5_OR_NEWER
        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.EnteredEditMode)
                OnEnteringMode();
        }
#endif

        internal static bool TryCreateRegex(string pattern, bool caseSensitive, out Regex regex, out string error)
        {
            regex = null;
            error = null;

            if (string.IsNullOrEmpty(pattern))
            {
                error = "Pattern cannot be empty.";
                return false;
            }

            try
            {
                var options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
                if (!caseSensitive)
                    options |= RegexOptions.IgnoreCase;

                regex = new Regex(pattern, options, RegexMatchTimeout);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void OnEditorUpdate()
        {
            var time = EditorApplication.timeSinceStartup;

            if (time >= s_nextSyncTime)
            {
                s_nextSyncTime = time + SyncIntervalSeconds;
                EnsureLogHandlerState();
            }

            if (time < s_nextConsoleRescanTime)
                return;

            s_nextConsoleRescanTime = time + ConsoleRescanIntervalSeconds;
            var scanStart = EditorApplication.timeSinceStartup;
            TryApplyFiltersToCurrentConsoleEntriesIfNeeded();
            s_nextConsoleRescanTime = scanStart + GetConsoleRescanDelay(EditorApplication.timeSinceStartup - scanStart);
        }

        // A large changing Console takes longer to scan. Spacing scans by their cost keeps
        // rescanning at about 5 percent of main-thread time.
        internal static double GetConsoleRescanDelay(double lastScanSeconds) =>
            Math.Max(ConsoleRescanIntervalSeconds, lastScanSeconds * ConsoleRescanCostFactor);

        private static void OnConsoleLogsChanged()
        {
            Interlocked.Increment(ref s_consoleChangeVersion);
        }

        private static void ApplySettings() => ConfigureFromSettings(forceConsoleScan: true);

        private static void ConfigureFromSettings(bool forceConsoleScan)
        {
            s_consoleEntryAccess.Invalidate();
            var snapshot = ConsoleLogFilterSettings.Snapshot;
            var compiledRules = BuildCompiledRules(snapshot.rules);
            s_cleanStackTracesEnabled = snapshot.cleanStackTraces;
            SelectActiveLogHandler(snapshot.cleanStackTraces);
            s_activeFilteringLogHandler.Configure(snapshot.enabled, snapshot.warningsOnly, compiledRules);
            EnsureLogHandlerState();
            // At code load only active rules can change rows that are already shown.
            // A settings change also rescans to clean stack traces.
            if (forceConsoleScan || AutomaticConsoleEntryMaintenanceEnabled)
                TryApplyFiltersToCurrentConsoleEntries(force: true, out _, out _);
        }

        private static CompiledRule[] BuildCompiledRules(List<ConsoleLogFilterRuleData> rules)
        {
            if (rules == null || rules.Count == 0)
                return Array.Empty<CompiledRule>();

            var compiledRules = new List<CompiledRule>(rules.Count);

            for (var i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (rule == null || !rule.enabled || string.IsNullOrWhiteSpace(rule.pattern))
                    continue;

                if (rule.matchType == ConsoleLogFilterMatchType.Contains)
                {
                    compiledRules.Add(CompiledRule.ForContains(rule.pattern, rule.caseSensitive));
                    continue;
                }

                if (rule.matchType == ConsoleLogFilterMatchType.Regex &&
                    TryCreateRegex(rule.pattern, rule.caseSensitive, out var regex, out _))
                    compiledRules.Add(CompiledRule.ForRegex(regex));
            }

            return compiledRules.Count == 0 ? Array.Empty<CompiledRule>() : compiledRules.ToArray();
        }

        private static void SelectActiveLogHandler(bool cleanStackTraces)
        {
            var selectedHandler = cleanStackTraces ? s_cleanStackFilteringLogHandler : s_fullStackFilteringLogHandler;

            if (ReferenceEquals(s_activeFilteringLogHandler, selectedHandler))
                return;

            var currentHandler = UnityEngine.Debug.unityLogger.logHandler;
            var previousHandler = s_activeFilteringLogHandler;

            previousHandler.Configure(false, true, Array.Empty<CompiledRule>());
            var previousInner = previousHandler.Inner;
            if (previousInner != null && !IsManagedFilteringHandler(previousInner))
                selectedHandler.SetInner(previousInner);

            if (ReferenceEquals(currentHandler, previousHandler))
                UnityEngine.Debug.unityLogger.logHandler = selectedHandler;

            s_activeFilteringLogHandler = selectedHandler;
        }

        private static void EnsureLogHandlerState()
        {
            var activeHandler = s_activeFilteringLogHandler;
            var currentHandler = UnityEngine.Debug.unityLogger.logHandler;

            // In clean-stack mode we avoid wrapping Unity's logger to prevent handler frames
            // from entering stack traces; filtering/cleanup is done by console-entry rescans.
            if (s_cleanStackTracesEnabled)
            {
                if (!IsManagedFilteringHandler(currentHandler))
                    return;

                if (currentHandler is FilterLogHandler filteringHandler)
                {
                    var cleanStackFallbackHandler = filteringHandler.Inner;
                    if (cleanStackFallbackHandler != null && !IsManagedFilteringHandler(cleanStackFallbackHandler))
                    {
                        UnityEngine.Debug.unityLogger.logHandler = cleanStackFallbackHandler;
                        s_hasInstalledLogHandler = false;
                    }
                }

                return;
            }

            if (activeHandler.FilteringEnabled)
            {
                if (ReferenceEquals(currentHandler, activeHandler) || s_hasInstalledLogHandler)
                    return;

                if (currentHandler != null && !ReferenceEquals(currentHandler, activeHandler))
                {
                    if (IsManagedFilteringHandler(currentHandler))
                    {
                        if (currentHandler is FilterLogHandler filteringHandler && filteringHandler.Inner != null)
                            activeHandler.SetInner(filteringHandler.Inner);
                    }
                    else
                    {
                        activeHandler.SetInner(currentHandler);
                    }
                }

                UnityEngine.Debug.unityLogger.logHandler = activeHandler;
                s_hasInstalledLogHandler = true;
                return;
            }

            if (!ReferenceEquals(currentHandler, activeHandler))
                return;

            var fallbackHandler = activeHandler.Inner;
            if (fallbackHandler != null && !IsManagedFilteringHandler(fallbackHandler))
            {
                UnityEngine.Debug.unityLogger.logHandler = fallbackHandler;
                s_hasInstalledLogHandler = false;
            }
        }

        private static bool IsManagedFilteringHandler(ILogHandler handler)
        {
            return ReferenceEquals(handler, s_fullStackFilteringLogHandler) ||
                   ReferenceEquals(handler, s_cleanStackFilteringLogHandler);
        }

        private static MethodInfo GetLogEntriesMethod(string methodName, params Type[] argumentTypes)
        {
            if (s_logEntriesType == null)
                return null;

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            if (argumentTypes.Length == 0)
                return s_logEntriesType.GetMethod(methodName, flags);

            return s_logEntriesType.GetMethod(methodName, flags, null, argumentTypes, null);
        }

        private static MethodInfo GetLogEntriesAddMessageMethod()
        {
            if (s_logEntriesType == null)
                return null;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var candidateNames = new[]
            {
                "AddMessageWithDoubleClickCallback",
                "AddMessage",
                "AddMessageWithDoubleClickCallbackInternal"
            };

            var methods = s_logEntriesType.GetMethods(flags);
            for (var nameIndex = 0; nameIndex < candidateNames.Length; nameIndex++)
            {
                var candidateName = candidateNames[nameIndex];
                for (var i = 0; i < methods.Length; i++)
                {
                    var method = methods[i];
                    if (!string.Equals(method.Name, candidateName, StringComparison.Ordinal))
                        continue;

                    var parameters = method.GetParameters();
                    if (parameters.Length != 1)
                        continue;

                    if (s_logEntryType == null)
                        return method;

                    var parameterType = parameters[0].ParameterType;
                    if (parameterType == s_logEntryType || parameterType.IsAssignableFrom(s_logEntryType))
                        return method;
                }
            }

            return null;
        }

        private static int BuildModeMask(Predicate<string> includeModeName)
        {
            if (s_consoleWindowModeType == null || includeModeName == null)
                return 0;

            var mask = 0;
            var modeFields = s_consoleWindowModeType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            for (var i = 0; i < modeFields.Length; i++)
            {
                var modeField = modeFields[i];
                if (modeField == null)
                    continue;

                if (!includeModeName(modeField.Name))
                    continue;

                try
                {
                    mask |= Convert.ToInt32(modeField.GetValue(null), CultureInfo.InvariantCulture);
                }
                catch
                {
                    // ignored
                }
            }

            return mask;
        }

        private static bool IsWarningMode(int mode) => (mode & s_warningModeMask) != 0;
        private static bool IsErrorMode(int mode) => (mode & s_errorModeMask) != 0;
        private static bool IsLogMode(int mode) => (mode & s_logModeMask) != 0;
        private static bool IsStickyMode(int mode) => (mode & s_stickyModeMask) != 0;

        private static void TryApplyFiltersToCurrentConsoleEntriesIfNeeded()
        {
            if (!AutomaticConsoleEntryMaintenanceEnabled)
                return;

            // Automatic maintenance is only needed while rules are actively suppressing
            // rows. In clean-stack mode without rules the logger is not wrapped, so
            // polling and cloning the Console every update just burns editor time.
            TryApplyFiltersToCurrentConsoleEntries(force: false, out _, out _);
        }

        private static string FormatMessage(string format, object[] args)
        {
            if (string.IsNullOrEmpty(format))
                return string.Empty;

            if (args == null || args.Length == 0)
                return format;

            try
            {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch
            {
                return format;
            }
        }
    }
}
