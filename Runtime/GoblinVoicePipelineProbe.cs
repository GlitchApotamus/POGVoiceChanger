using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace POGVoiceChanger.Runtime
{
    internal sealed class GoblinVoicePipelineProbe
    {
        private static GoblinVoicePipelineProbe? _activeProbe;

        private readonly Action<string> _log;
        private readonly Action<string> _error;
        private HarmonyLib.Harmony? _harmony;
        private bool _exceptionLoggingRegistered;

        public GoblinVoicePipelineProbe(Action<string> log, Action<string> error)
        {
            _log = log;
            _error = error;
        }

        public void Initialize()
        {
            try
            {
                Assembly? voiceAssembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(assembly => assembly.GetName().Name == "Il2CppDissonanceVoip");
                Type? managerType = voiceAssembly?.GetType(
                    "Il2CppDissonance.Audio.Capture.CapturePipelineManager");
                MethodInfo? target = managerType?.GetMethods(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(method =>
                        method.Name == "CreatePreprocessor"
                        && method.GetParameters().Length == 1);
                MethodInfo? postfix = typeof(GoblinVoicePipelineProbe).GetMethod(
                    nameof(CreatePreprocessorPostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);

                if (target == null || postfix == null)
                {
                    _error(
                        "Could not resolve Dissonance's preprocessor factory; "
                        + "voice diagnostics were not installed.");
                    return;
                }

                _activeProbe = this;
                _harmony = new HarmonyLib.Harmony("POGVoiceChanger.VoicePipelineProbe");
                _harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                RegisterUnhandledExceptionLogging();
            }
            catch (Exception exception)
            {
                _activeProbe = null;
                _harmony = null;
                _error($"Could not install the voice pipeline diagnostic: {exception}");
            }
        }

        public void Update()
        {
            // No diagnostic logging during runtime - this is handled by debug logger in processor
        }

        private void RegisterUnhandledExceptionLogging()
        {
            if (_exceptionLoggingRegistered)
            {
                return;
            }

            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            _exceptionLoggingRegistered = true;
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
        {
            string message = args.ExceptionObject is Exception exception
                ? exception.ToString()
                : args.ExceptionObject?.ToString() ?? "Unknown unhandled exception.";
            string record =
                $"{DateTimeOffset.Now:O} Fatal managed exception (IsTerminating={args.IsTerminating}):"
                + Environment.NewLine
                + message
                + Environment.NewLine;

            try
            {
                string path = GetDiagnosticLogPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, record);
            }
            catch (Exception loggingException)
            {
                _error(
                    $"Could not persist the unhandled exception to the diagnostic file: "
                    + $"{loggingException}");
            }
        }

        private static string GetDiagnosticLogPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "POGVoiceChanger",
                "diagnostics.log");
        }

        private static void CreatePreprocessorPostfix(object? __result)
        {
            GoblinVoicePipelineProbe? probe = Volatile.Read(ref _activeProbe);
            if (probe != null)
            {
                // Silently track pipeline type for internal diagnostics
            }
        }

    }
}
