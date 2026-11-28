using System;

namespace POGVoiceChanger.Runtime
{
    internal sealed class DebugLogger
    {
        private readonly Action<string> _logger;
        private bool _debugEnabled;

        public DebugLogger(Action<string> logger)
        {
            _logger = logger;
        }

        public void SetDebugEnabled(bool enabled)
        {
            _debugEnabled = enabled;
        }

        public void Log(string message)
        {
            if (_debugEnabled)
            {
                _logger($"[DEBUG] {message}");
            }
        }

        public void LogFormat(string format, params object?[] args)
        {
            if (_debugEnabled)
            {
                _logger($"[DEBUG] {string.Format(format, args)}");
            }
        }
    }
}
