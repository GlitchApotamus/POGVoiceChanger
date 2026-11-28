using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using MelonLoader;
using MelonLoader.Utils;
using POGMods.Config;

namespace POGVoiceChanger.Configuration
{
    internal sealed class VoiceChangerSettings
    {
        private const float DefaultIntensity = 0.4f;
        private const float MinIntensity = 0f;
        private const float MaxIntensity = 1f;
        private const bool DefaultLocalVoiceMonitor = false;
        private const bool DefaultDebugLogging = false;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            IncludeFields = false
        };

        private string _configPath = string.Empty;
        private bool _preferencesDirty;
        private DateTime _nextSaveTime;
        private float _localIntensity = DefaultIntensity;
        private bool _localVoiceMonitor = DefaultLocalVoiceMonitor;
        private bool _debugLogging = DefaultDebugLogging;

        public float Intensity => _localIntensity;
        public bool LocalVoiceMonitorEnabled => _localVoiceMonitor;
        public bool DebugLoggingEnabled => _debugLogging;

        public void Initialize()
        {
            _configPath = Path.Combine(
                MelonEnvironment.UserDataDirectory,
                "ModManager",
                "POGVoiceChanger",
                "config.json");

            ConfigData data = File.Exists(_configPath) ? LoadConfig() : new ConfigData();

            _localIntensity = ValidateIntensity(data.Intensity);
            _localVoiceMonitor = data.LocalVoiceMonitor;
            _debugLogging = data.DebugLogging;
            _preferencesDirty = true;
            SavePendingChanges();

            RegisterSettingsPanel();
            MelonLogger.Msg(
                $"POGVoiceChanger loaded: intensity {_localIntensity:P0}, "
                + $"local monitor {(_localVoiceMonitor ? "on" : "off")}, "
                + $"debug logging {(_debugLogging ? "on" : "off")}.");
        }

        public void SavePendingChangesThrottled()
        {
            if (!_preferencesDirty || DateTime.UtcNow < _nextSaveTime)
            {
                return;
            }

            _nextSaveTime = DateTime.UtcNow.AddSeconds(2);
            SavePendingChanges();
        }

        public void SavePendingChanges()
        {
            if (!_preferencesDirty || string.IsNullOrEmpty(_configPath))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
                var data = new ConfigData
                {
                    Intensity = _localIntensity,
                    LocalVoiceMonitor = _localVoiceMonitor,
                    DebugLogging = _debugLogging
                };
                string temporaryPath = _configPath + ".tmp";
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(data, JsonOptions));
                File.Move(temporaryPath, _configPath, true);
                _preferencesDirty = false;
            }
            catch (Exception exception)
            {
                MelonLogger.Error($"Could not save {_configPath}: {exception.Message}");
            }
        }

        private ConfigData LoadConfig()
        {
            try
            {
                return JsonSerializer.Deserialize<ConfigData>(File.ReadAllText(_configPath), JsonOptions)
                    ?? new ConfigData();
            }
            catch (Exception exception)
            {
                MelonLogger.Warning(
                    $"Could not read {_configPath} ({exception.Message}); using defaults.");
                return new ConfigData();
            }
        }

        private sealed class ConfigData
        {
            public float Intensity { get; set; } = DefaultIntensity;
            public bool LocalVoiceMonitor { get; set; } = DefaultLocalVoiceMonitor;
            public bool DebugLogging { get; set; } = DefaultDebugLogging;
        }

        private void RegisterSettingsPanel()
        {
            POGConfig.Register(
                "POGVoiceChanger",
                new List<ConfigEntry>
                {
                    new SliderEntry(
                        "Voice Intensity",
                        () => Intensity,
                        SetIntensity,
                        MinIntensity,
                        MaxIntensity,
                        value => $"{value:P0}",
                        null,
                        DefaultIntensity,
                        true,
                        false),
                        // .Info("Adjust the intensity of the goblin voice effect."),
                    new ToggleEntry(
                        "Local Voice Monitor",
                        () => LocalVoiceMonitorEnabled,
                        SetLocalVoiceMonitor,
                        "Play processed voice locally for testing (use headphones)"),
                        // .Info("Enable or disable local monitoring of your processed voice."),
                    new ToggleEntry(
                        "Debug Logging",
                        () => DebugLoggingEnabled,
                        SetDebugLogging,
                        "Enable detailed diagnostic logs in MelonLoader console"),
                        // .Info("Toggle detailed debug logging for the voice changer."),
                });
        }

        private static float ValidateIntensity(float value)
        {
            if (!IsFinite(value))
            {
                MelonLogger.Warning(
                    $"Configured intensity {value} is invalid; using {DefaultIntensity}.");
                return DefaultIntensity;
            }

            float validated = Math.Clamp(value, MinIntensity, MaxIntensity);
            if (validated != value)
            {
                MelonLogger.Warning(
                    $"Configured intensity {value} is out of range; using {validated}.");
            }

            return validated;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private void SetIntensity(float value)
        {
            _localIntensity = ValidateIntensity(value);
            _preferencesDirty = true;
        }

        private void SetLocalVoiceMonitor(bool enabled)
        {
            _localVoiceMonitor = enabled;
            _preferencesDirty = true;
        }

        private void SetDebugLogging(bool enabled)
        {
            _debugLogging = enabled;
            _preferencesDirty = true;
        }
    }
}
