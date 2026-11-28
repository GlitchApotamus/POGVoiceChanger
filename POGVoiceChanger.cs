using MelonLoader;
using POGVoiceChanger.Configuration;
using POGVoiceChanger.Runtime;

namespace POGVoiceChanger;

public sealed class POGVoiceChanger : MelonMod
{
    private VoiceChangerSettings? _settings;
    private GoblinVoiceProcessor? _voiceProcessor;
    private GoblinVoicePipelineProbe? _voicePipelineProbe;

    public override void OnInitializeMelon()
    {
        _settings = new VoiceChangerSettings();
        _settings.Initialize();
    }

    public override void OnLateInitializeMelon()
    {
        if (_settings == null)
        {
            LoggerInstance.Error("Voice changer settings were not initialized.");
            return;
        }

        _voicePipelineProbe = new GoblinVoicePipelineProbe(
            message => LoggerInstance.Msg(message),
            message => LoggerInstance.Error(message));
        _voicePipelineProbe.Initialize();

        _voiceProcessor = new GoblinVoiceProcessor(
            () => _settings.Intensity,
            () => _settings.LocalVoiceMonitorEnabled,
            () => _settings.DebugLoggingEnabled,
            message => LoggerInstance.Msg(message),
            message => LoggerInstance.Error(message));
        _voiceProcessor.Initialize();
    }

    public override void OnUpdate()
    {
        _settings?.SavePendingChangesThrottled();
        _voicePipelineProbe?.Update();
        _voiceProcessor?.Update();
    }

    public override void OnApplicationQuit()
    {
        _settings?.SavePendingChanges();
        _voiceProcessor?.Dispose();
    }

    public override void OnDeinitializeMelon()
    {
        _settings?.SavePendingChanges();
        _voiceProcessor?.Dispose();
    }
}
