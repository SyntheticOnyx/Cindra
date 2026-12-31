using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Cindra.Core
{
    public class AppConfig
    {
        public string LastUsername { get; set; } = "Guest";
        public string LastIp { get; set; } = "127.0.0.1";
        public int InputDeviceIndex { get; set; } = 0;
        public int OutputDeviceIndex { get; set; } = 0;
        public double VoiceVolume { get; set; } = 1.0;
        public double ShareVolume { get; set; } = 1.0;
        public Dictionary<string, double> StreamVolumes { get; set; } = new();
        public Dictionary<string, double> VoiceVolumes { get; set; } = new();
        public bool MicMuted { get; set; }
        public bool OutputMuted { get; set; }
        public bool HideAddress { get; set; }
        public bool StreamerMode { get; set; }
        public bool PushToTalk { get; set; }
        public Hotkey? TalkKey { get; set; }
        public Hotkey? MuteMicKey { get; set; }
        public Hotkey? MuteAudioKey { get; set; }
        public Hotkey? PauseStreamKey { get; set; }
        public double ChatFontSize { get; set; } = 13.0;
        public int ResolutionIndex { get; set; } = 2;
        public int UploadLimitMbps { get; set; } = 10;
        public bool ShareStreamAudio { get; set; } = true;
        public bool NoiseSuppression { get; set; } = true;
        public bool EchoCancellation { get; set; } = true;
        public string Language { get; set; } = "en-US";
        public bool SafetyNoticeAccepted { get; set; }
        public bool NotifyMessages { get; set; } = true;
        public bool NotifyStreams { get; set; } = true;
        public bool FlashTaskbar { get; set; } = true;
        public bool SoundMessages { get; set; } = true;
        public bool SoundMembers { get; set; } = true;
        public bool SoundWhenFocused { get; set; }
        public double NotificationVolume { get; set; } = 0.6;
        public int MaxFileSizeMb { get; set; } = 250;
        public bool MinimizeToTray { get; set; }
        public bool CheckForUpdates { get; set; } = true;
        public bool ShareHistory { get; set; }
        public int MicThreshold { get; set; } = 150;
        public bool SpeakerOverlay { get; set; }
        public int[]? WindowBounds { get; set; }
        public bool WindowMaximized { get; set; }
        public List<string> EmojiHistory { get; set; } = new();

        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cindra");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");
        public static string Folder => ConfigDir;

        public static string AvatarPath => Path.Combine(ConfigDir, "avatar.png");

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"[AppConfig] Load failed: {ex.Message}");
            }
            return new AppConfig();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigPath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"[AppConfig] Save failed: {ex.Message}");
            }
        }
    }
}
