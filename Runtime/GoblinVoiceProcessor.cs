using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace POGVoiceChanger.Runtime
{
    internal sealed class GoblinVoiceProcessor : IDisposable
    {
        private const int MaximumFrameSamples = 8192;
        private static GoblinVoiceProcessor? _activeProcessor;

        private readonly Func<float> _getIntensity;
        private readonly Func<bool> _getLocalMonitor;
        private readonly Func<bool> _getDebugEnabled;
        private readonly Action<string> _log;
        private readonly Action<string> _error;
        private readonly DebugLogger _debugLogger;
        private readonly GoblinVoiceDsp _dsp = new GoblinVoiceDsp();
        private readonly LocalVoiceMonitor _monitor = new LocalVoiceMonitor();
        private float[] _sampleBuffer = Array.Empty<float>();
        private MethodInfo? _target;
        private HarmonyLib.Harmony? _harmony;
        private int _faulted;
        private int _frameLogState;
        private int _processedFrameCount;
        private bool _monitorWasEnabled;
        private string? _pendingError;
        private int _dspVerificationCounter;

        public GoblinVoiceProcessor(
            Func<float> getIntensity,
            Func<bool> getLocalMonitor,
            Func<bool> getDebugEnabled,
            Action<string> log,
            Action<string> error)
        {
            _getIntensity = getIntensity;
            _getLocalMonitor = getLocalMonitor;
            _getDebugEnabled = getDebugEnabled;
            _log = log;
            _error = error;
            _debugLogger = new DebugLogger(log);
        }

        public void Initialize()
        {
            try
            {
                Assembly? voiceAssembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(assembly => assembly.GetName().Name == "Il2CppDissonanceVoip");
                
                if (voiceAssembly == null)
                {
                    _error("Il2CppDissonanceVoip assembly not found.");
                    return;
                }

                var allTypes = voiceAssembly.GetTypes();
                
                // Find voice-related classes
                var relevantClasses = allTypes
                    .Where(t => t.FullName != null && (
                        t.FullName.Contains("Audio") ||
                        t.FullName.Contains("Voice") ||
                        t.FullName.Contains("Microphone") ||
                        t.FullName.Contains("Encoder") ||
                        t.FullName.Contains("Pipeline") ||
                        t.FullName.Contains("Capture") ||
                        t.FullName.Contains("Stream") ||
                        t.FullName.Contains("Send") ||
                        t.FullName.Contains("Transmit") ||
                        t.FullName.Contains("Network")))
                    .OrderBy(t => t.FullName)
                    .ToList();

                var allMethods = new List<(Type, MethodInfo)>();
                foreach (var type in relevantClasses)
                {
                    var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Where(m => m.GetParameters().Any(p =>
                            typeof(Il2CppStructArray<float>).IsAssignableFrom(p.ParameterType) ||
                            (p.ParameterType.Name == "Il2CppStructArray`1" && 
                             p.ParameterType.GenericTypeArguments.FirstOrDefault()?.Name == "Single")) &&
                              !m.Name.StartsWith("set_", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    
                    foreach (var method in methods)
                    {
                        allMethods.Add((type, method));
                    }
                }

                if (allMethods.Count == 0)
                {
                    _error("Could not find audio processing methods in Dissonance.");
                    
                    // Final fallback
                    Type? pipelineType = voiceAssembly.GetType("Il2CppDissonance.Audio.Capture.WebRtcPreprocessingPipeline");
                    if (pipelineType != null)
                    {
                        _target = pipelineType.GetMethod(
                            "PreprocessAudioFrame",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                            null,
                            new[] { typeof(Il2CppStructArray<float>) },
                            null);
                        
                        if (_target != null)
                        {
                            return;
                        }
                    }
                    
                    _error("Could not find any methods to hook!");
                    return;
                }

                // Select the most promising method
                // Priority: We MUST hook WebRtcPreprocessingPipeline.PreprocessAudioFrame (the real implementation)
                _target = allMethods
                    .OrderByDescending(m => 
                    {
                        string methodName = m.Item2.Name;
                        string className = m.Item1.Name;
                        
                        // HIGHEST: WebRtcPreprocessingPipeline.PreprocessAudioFrame (not BeforePreprocessAudioFrame)
                        if (className == "WebRtcPreprocessingPipeline" && methodName == "PreprocessAudioFrame")
                        {
                            return 100000;
                        }
                        
                        // High: WebRtcPreprocessingPipeline.BeforePreprocessAudioFrame as backup
                        if (className == "WebRtcPreprocessingPipeline" && methodName == "BeforePreprocessAudioFrame")
                        {
                            return 90000;
                        }
                        
                        // Medium: Any WebRtc-related preprocessing method
                        if (className.Contains("WebRtc") && methodName.Contains("PreprocessAudioFrame"))
                        {
                            return 50000;
                        }
                        
                        // Lower: Base implementations
                        if (className == "BasePreprocessingPipeline" && methodName == "BeforePreprocessAudioFrame")
                        {
                            return 1000;
                        }
                        
                        if (className == "BasePreprocessingPipeline" && methodName == "SendSamplesToSubscribers")
                        {
                            return 500;
                        }
                        
                        // Fallback for any other preprocessing methods
                        int priority = methodName switch
                        {
                            string s when s.Contains("PreprocessAudioFrame") => 100,
                            string s when s.Contains("SendSamples") => 50,
                            string s when s.Contains("CaptureAudio") => 40,
                            string s when s.Contains("Encode") => 30,
                            _ => 1
                        };
                        
                        // Boost WebRtc classes
                        if (className.Contains("WebRtc"))
                            priority *= 100;
                        
                        return priority;
                    })
                    .First()
                    .Item2;
            }
            catch (Exception exception)
            {
                _error($"Goblin voice processor initialization failed: {exception}");
            }
        }

        public void Update()
        {
            string? monitorError = _monitor.TakeError();
            if (monitorError != null)
            {
                _error(monitorError);
            }

            if (Interlocked.Exchange(ref _pendingError, null) is string error)
            {
                _error(error);
            }

            bool monitorEnabled = Volatile.Read(ref _faulted) == 0
                && _getIntensity() > 0f
                && _getLocalMonitor();
            if (monitorEnabled != _monitorWasEnabled)
            {
                _monitorWasEnabled = monitorEnabled;
                _log(monitorEnabled
                    ? "Local voice monitor enabled; use headphones to avoid microphone feedback."
                    : "Local voice monitor disabled.");
            }

            _monitor.SetEnabled(monitorEnabled);

            // Update debug logger state
            _debugLogger.SetDebugEnabled(_getDebugEnabled());

            if (Volatile.Read(ref _faulted) != 0 || _getIntensity() <= 0f)
            {
                RemovePatch();
                return;
            }

            if (_harmony != null)
            {
                int processedFrames = Interlocked.Exchange(ref _processedFrameCount, 0);
                if (processedFrames > 0 && Interlocked.CompareExchange(ref _frameLogState, 2, 1) == 1)
                {
                    _debugLogger.LogFormat("Processed {0} audio frames for transmission to other players.", processedFrames);
                }
                return;
            }

            InstallPatch();
        }

        private void InstallPatch()
        {
            try
            {
                MethodInfo? prefix = typeof(GoblinVoiceProcessor).GetMethod(
                    nameof(ProcessFramePrefix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo? postfix = typeof(GoblinVoiceProcessor).GetMethod(
                    nameof(ProcessFramePostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                    
                if (_target == null || prefix == null || postfix == null)
                {
                    _error("Goblin voice effect hook is unavailable; your voice will not be modified.");
                    return;
                }

                _activeProcessor = this;
                _harmony = new HarmonyLib.Harmony("POGVoiceChanger.GoblinVoiceEffect");
                _harmony.Patch(_target, 
                    prefix: new HarmonyMethod(prefix),
                    postfix: new HarmonyMethod(postfix));
                _log(
                    $"[✓] Installed goblin voice processing at "
                    + $"{_getIntensity():P0} intensity on {_target.DeclaringType?.Name}.{_target.Name}()");
            }
            catch (Exception exception)
            {
                _activeProcessor = null;
                _harmony = null;
                _error($"Could not install the goblin voice effect: {exception}");
            }
        }

        public void Dispose()
        {
            RemovePatch();
            _monitor.SetEnabled(false);
        }

        private void RemovePatch()
        {
            if (_harmony == null)
            {
                return;
            }

            try
            {
                _harmony.UnpatchSelf();
                _harmony = null;
                if (_activeProcessor == this)
                {
                    _activeProcessor = null;
                }

                _dsp.Reset();
            }
            catch (Exception exception)
            {
                _error($"Could not remove the WebRTC goblin voice effect hook: {exception}");
            }
        }

        private static void ProcessFramePrefix(object __instance, ref Il2CppStructArray<float>? __0)
        {
            GoblinVoiceProcessor? processor = Volatile.Read(ref _activeProcessor);
            
            if (processor == null || __0 == null)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref processor._frameLogState, 2, 0) == 0)
            {
                string hookClass = __instance?.GetType().Name ?? "Unknown";
                processor._debugLogger.LogFormat("PREFIX hook is active on {0}", hookClass);
            }

            if (Volatile.Read(ref processor._faulted) != 0)
            {
                return;
            }

            float intensity = processor._getIntensity();
            if (intensity <= 0f)
            {
                return;
            }

            try
            {
                int sampleCount = __0.Length;
                if (sampleCount <= 0 || sampleCount > MaximumFrameSamples)
                {
                    return;
                }

                // Resize buffer if needed
                if (processor._sampleBuffer.Length < sampleCount)
                {
                    Array.Resize(ref processor._sampleBuffer, sampleCount);
                }

                // Copy samples from Il2Cpp array to managed array
                for (int index = 0; index < sampleCount; index++)
                {
                    processor._sampleBuffer[index] = __0[index];
                }

                // Log BEFORE DSP
                float beforeFirst = processor._sampleBuffer.Length > 0 ? processor._sampleBuffer[0] : 0f;
                float beforePeak = 0f;
                for (int i = 0; i < Math.Min(sampleCount, 100); i++)
                {
                    beforePeak = Math.Max(beforePeak, Math.Abs(processor._sampleBuffer[i]));
                }

                // Apply goblin voice DSP to the buffer in PREFIX (before the method body runs)
                processor._dsp.Process(processor._sampleBuffer, sampleCount, intensity);

                // Log AFTER DSP to verify it was modified
                float afterFirst = processor._sampleBuffer.Length > 0 ? processor._sampleBuffer[0] : 0f;
                float afterPeak = 0f;
                for (int i = 0; i < Math.Min(sampleCount, 100); i++)
                {
                    afterPeak = Math.Max(afterPeak, Math.Abs(processor._sampleBuffer[i]));
                }
                
                if (Interlocked.Increment(ref processor._dspVerificationCounter) == 1)
                {
                    processor._debugLogger.LogFormat("DSP Applied @ {0:P0}: Before[0]={1:F6} After[0]={2:F6} | PeakBefore={3:F6} PeakAfter={4:F6}", 
                        intensity, beforeFirst, afterFirst, beforePeak, afterPeak);
                }

                // Copy modified samples back to Il2Cpp array before the method body runs
                for (int index = 0; index < sampleCount; index++)
                {
                    __0[index] = processor._sampleBuffer[index];
                }

                // Send to local monitor for local voice testing
                processor._monitor.Enqueue(processor._sampleBuffer, sampleCount);

                // Increment frame count
                Interlocked.Increment(ref processor._processedFrameCount);
            }
            catch (Exception exception)
            {
                if (Interlocked.Exchange(ref processor._faulted, 1) == 0)
                {
                    Interlocked.Exchange(
                        ref processor._pendingError,
                        "Goblin voice effect prefix failed; your voice will not be modified: "
                        + exception);
                }
            }
        }

        private static void ProcessFramePostfix(object __instance, ref Il2CppStructArray<float>? __0)
        {
            // The PREFIX does all the DSP work. POSTFIX is kept for backward compatibility but is minimal.
            // This ensures modifications happen BEFORE the method body runs.
        }

        private sealed class GoblinVoiceDsp
        {
            private const int PitchBufferSize = 4096;
            private const int PitchBufferMask = PitchBufferSize - 1;
            private const int PitchWindowSamples = 2048;
            private const int MinimumPitchDelay = 32;

            private readonly float[] _pitchBuffer = new float[PitchBufferSize];
            private float _pitchPhase;
            private float _vibratoPhase;
            private float _lowPassState;
            private int _pitchWriteIndex;

            public void Reset()
            {
                Array.Clear(_pitchBuffer, 0, _pitchBuffer.Length);
                _pitchPhase = 0f;
                _vibratoPhase = 0f;
                _lowPassState = 0f;
                _pitchWriteIndex = 0;
            }

            public void Process(float[] samples, int sampleCount, float intensity)
            {
                const float sampleRate = 48000f;
                intensity = Math.Clamp(intensity, 0f, 1f);
                
                if (intensity <= 0f)
                {
                    return;
                }
                
                float vibratoRate = 6f + (2f * intensity);
                float vibratoPhaseStep = (2f * MathF.PI * vibratoRate) / sampleRate;
                float filterAmount = 0.55f - (0.15f * intensity);
                float drive = 1f + (3f * intensity);
                float asymmetry = 0.08f * intensity;
                float tanhInput = drive + asymmetry;
                float normalization = tanhInput > 0.001f ? 1f / MathF.Tanh(tanhInput) : 1f;
                
                if (!float.IsFinite(normalization))
                {
                    normalization = 1f;
                }
                
                float mix = intensity;

                for (int index = 0; index < sampleCount; index++)
                {
                    float dry = samples[index];
                    
                    if (!float.IsFinite(dry))
                    {
                        samples[index] = 0f;
                        continue;
                    }
                    
                    _pitchBuffer[_pitchWriteIndex] = dry;

                    float vibratoSemitones =
                        2f * intensity * MathF.Sin(_vibratoPhase);
                    float pitchSemitones = (4f * intensity) + vibratoSemitones;
                    float pitchRatio = MathF.Pow(2f, pitchSemitones / 12f);
                    float phaseStep = (1f - pitchRatio) / PitchWindowSamples;
                    float secondPhase = _pitchPhase + 0.5f;
                    if (secondPhase >= 1f)
                    {
                        secondPhase -= 1f;
                    }

                    float firstDelay = MinimumPitchDelay + (_pitchPhase * PitchWindowSamples);
                    float secondDelay = MinimumPitchDelay + (secondPhase * PitchWindowSamples);
                    float firstWeight = 0.5f - (0.5f * MathF.Cos(2f * MathF.PI * _pitchPhase));
                    float secondWeight = 1f - firstWeight;
                    float pitched =
                        (ReadDelayedSample(firstDelay) * firstWeight)
                        + (ReadDelayedSample(secondDelay) * secondWeight);

                    _pitchPhase += phaseStep;
                    if (_pitchPhase >= 1f)
                    {
                        _pitchPhase -= 1f;
                    }
                    else if (_pitchPhase < 0f)
                    {
                        _pitchPhase += 1f;
                    }

                    _vibratoPhase += vibratoPhaseStep;
                    if (_vibratoPhase >= 2f * MathF.PI)
                    {
                        _vibratoPhase -= 2f * MathF.PI;
                    }

                    _pitchWriteIndex = (_pitchWriteIndex + 1) & PitchBufferMask;
                    _lowPassState += (pitched - _lowPassState) * filterAmount;
                    float brightComponent = pitched - _lowPassState;
                    float distorted = MathF.Tanh(
                        (pitched * drive) + asymmetry);
                    float raspy = (distorted * normalization)
                        + (brightComponent * (0.35f * intensity));
                    
                    float output = dry + ((raspy - dry) * mix);
                    
                    if (!float.IsFinite(output))
                    {
                        output = 0f;
                    }
                    
                    samples[index] = Math.Clamp(output, -1f, 1f);
                }
            }

            private float ReadDelayedSample(float delay)
            {
                float readPosition = _pitchWriteIndex - delay;
                while (readPosition < 0f)
                {
                    readPosition += PitchBufferSize;
                }

                int firstIndex = (int)readPosition;
                int secondIndex = (firstIndex + 1) & PitchBufferMask;
                float fraction = readPosition - firstIndex;
                float firstSample = _pitchBuffer[firstIndex & PitchBufferMask];
                float secondSample = _pitchBuffer[secondIndex];
                return firstSample + ((secondSample - firstSample) * fraction);
            }
        }
    }
}
