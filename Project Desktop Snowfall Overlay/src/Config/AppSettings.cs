using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace DesktopSnowfallOverlay.Config
{
    public enum AppLayerRule
    {
        Default = 0,
        BehindSnow = 1,   // Snow falls in front of this app
        InFrontOfSnow = 2 // App is in front of snow (snow falls behind this app)
    }

    [DataContract]
    public sealed class AppSettings
    {
        private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupAppName = "DesktopSnowfallOverlay";

        [DataMember]
        public double SnowIntensity { get; set; } = 0.65;      // 0.05 .. 2.0

        [DataMember]
        public double ParticleSize { get; set; } = 1.0;        // 0.4 .. 2.2

        [DataMember]
        public double FallingSpeed { get; set; } = 1.0;        // 0.3 .. 2.5

        [DataMember]
        public double AccumulationRate { get; set; } = 1.0;    // 0.0 .. 2.5

        [DataMember]
        public int IconMeltIntervalSeconds { get; set; } = 40; // 0 = off, or 10 .. 180 sec

        [DataMember]
        public int FpsLimit { get; set; } = 45;                // 15 .. 120

        [DataMember]
        public bool Enabled { get; set; } = true;

        [DataMember]
        public bool MusicEnabled { get; set; } = true;

        [DataMember]
        public double MusicVolume { get; set; } = 0.35;       // 0.0 .. 1.0

        [DataMember]
        public bool StartWithWindows { get; set; } = false;

        /// <summary>
        /// When true (default), unlisted windows stay behind snow (snow falls on top).
        /// When false, unlisted windows sit in front of snow (snow falls behind them).
        /// </summary>
        [DataMember]
        public bool DefaultAppsBehindSnow { get; set; } = true;

        [DataMember]
        public List<string> AppsInFrontOfSnow { get; set; } = new List<string>();

        [DataMember]
        public List<string> AppsBehindSnow { get; set; } = new List<string>();

        public static string SettingsDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopSnowfallOverlay");

        public static string SettingsFilePath =>
            Path.Combine(SettingsDirectory, "settings.json");

        public void Clamp()
        {
            SnowIntensity = ClampDouble(SnowIntensity, 0.05, 2.0);
            ParticleSize = ClampDouble(ParticleSize, 0.4, 2.2);
            FallingSpeed = ClampDouble(FallingSpeed, 0.3, 2.5);
            AccumulationRate = ClampDouble(AccumulationRate, 0.0, 2.5);
            MusicVolume = ClampDouble(MusicVolume, 0.0, 1.0);
            if (IconMeltIntervalSeconds < 0) IconMeltIntervalSeconds = 0;
            if (IconMeltIntervalSeconds > 0 && IconMeltIntervalSeconds < 10) IconMeltIntervalSeconds = 10;
            if (IconMeltIntervalSeconds > 180) IconMeltIntervalSeconds = 180;
            if (FpsLimit < 15) FpsLimit = 15;
            if (FpsLimit > 120) FpsLimit = 120;

            if (AppsInFrontOfSnow == null) AppsInFrontOfSnow = new List<string>();
            if (AppsBehindSnow == null) AppsBehindSnow = new List<string>();
            NormalizeList(AppsInFrontOfSnow);
            NormalizeList(AppsBehindSnow);
        }

        public AppLayerRule GetRuleForProcess(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return AppLayerRule.Default;
            string norm = NormalizeProcessName(processName);
            if (ContainsIgnoreCase(AppsInFrontOfSnow, norm)) return AppLayerRule.InFrontOfSnow;
            if (ContainsIgnoreCase(AppsBehindSnow, norm)) return AppLayerRule.BehindSnow;
            return AppLayerRule.Default;
        }

        public bool IsProcessInFrontOfSnow(string processName)
        {
            var rule = GetRuleForProcess(processName);
            if (rule == AppLayerRule.InFrontOfSnow) return true;
            if (rule == AppLayerRule.BehindSnow) return false;
            return !DefaultAppsBehindSnow;
        }

        public void SetRuleForProcess(string processName, AppLayerRule rule)
        {
            if (string.IsNullOrWhiteSpace(processName)) return;
            string norm = NormalizeProcessName(processName);
            RemoveIgnoreCase(AppsInFrontOfSnow, norm);
            RemoveIgnoreCase(AppsBehindSnow, norm);

            if (rule == AppLayerRule.InFrontOfSnow)
                AppsInFrontOfSnow.Add(norm);
            else if (rule == AppLayerRule.BehindSnow)
                AppsBehindSnow.Add(norm);
        }

        public AppSettings Clone()
        {
            var clone = new AppSettings
            {
                SnowIntensity = SnowIntensity,
                ParticleSize = ParticleSize,
                FallingSpeed = FallingSpeed,
                AccumulationRate = AccumulationRate,
                IconMeltIntervalSeconds = IconMeltIntervalSeconds,
                FpsLimit = FpsLimit,
                Enabled = Enabled,
                MusicEnabled = MusicEnabled,
                MusicVolume = MusicVolume,
                StartWithWindows = StartWithWindows,
                DefaultAppsBehindSnow = DefaultAppsBehindSnow,
                AppsInFrontOfSnow = AppsInFrontOfSnow != null ? new List<string>(AppsInFrontOfSnow) : new List<string>(),
                AppsBehindSnow = AppsBehindSnow != null ? new List<string>(AppsBehindSnow) : new List<string>()
            };
            return clone;
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    var serializer = new DataContractJsonSerializer(typeof(AppSettings));
                    using (var fs = File.OpenRead(SettingsFilePath))
                    {
                        var loaded = serializer.ReadObject(fs) as AppSettings;
                        if (loaded != null)
                        {
                            loaded.Clamp();
                            loaded.StartWithWindows = IsStartupEnabledInRegistry();
                            return loaded;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Failed to load settings, using defaults.", ex);
            }

            var defaults = new AppSettings();
            defaults.StartWithWindows = IsStartupEnabledInRegistry();
            defaults.Clamp();
            return defaults;
        }

        public void Save()
        {
            try
            {
                Clamp();
                Directory.CreateDirectory(SettingsDirectory);
                string tempPath = SettingsFilePath + ".tmp";
                var serializer = new DataContractJsonSerializer(typeof(AppSettings));
                using (var fs = File.Create(tempPath))
                {
                    serializer.WriteObject(fs, this);
                }

                if (File.Exists(SettingsFilePath))
                {
                    File.Replace(tempPath, SettingsFilePath, null);
                }
                else
                {
                    File.Move(tempPath, SettingsFilePath);
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Failed to save settings.", ex);
            }
        }

        public static bool IsStartupEnabledInRegistry()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, false))
                {
                    object val = key?.GetValue(StartupAppName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool ApplyStartupSetting(bool enable, string executablePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, true))
                {
                    if (key == null)
                        return false;

                    if (enable)
                    {
                        string quoted = "\"" + executablePath + "\" --minimized";
                        key.SetValue(StartupAppName, quoted, RegistryValueKind.String);
                    }
                    else
                    {
                        if (key.GetValue(StartupAppName) != null)
                            key.DeleteValue(StartupAppName, false);
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Failed to update Windows startup registry key.", ex);
                return false;
            }
        }

        public static string NormalizeProcessName(string name)
        {
            string s = (name ?? string.Empty).Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s;
        }

        private static void NormalizeList(List<string> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                string norm = NormalizeProcessName(list[i]);
                if (string.IsNullOrEmpty(norm) || !seen.Add(norm))
                {
                    list.RemoveAt(i);
                }
                else
                {
                    list[i] = norm;
                }
            }
        }

        private static bool ContainsIgnoreCase(List<string> list, string item)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], item, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void RemoveIgnoreCase(List<string> list, string item)
        {
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i], item, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }
        }

        private static double ClampDouble(double v, double min, double max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return min;
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }

    internal static class AppLogger
    {
        private static readonly object Sync = new object();

        public static void LogError(string message, Exception ex = null)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(AppSettings.SettingsDirectory);
                    string logPath = Path.Combine(AppSettings.SettingsDirectory, "error.log");
                    string entry = string.Format(
                        "[{0:yyyy-MM-dd HH:mm:ss}] {1}{2}{3}{4}",
                        DateTime.Now,
                        message,
                        ex != null ? Environment.NewLine + ex : string.Empty,
                        Environment.NewLine,
                        new string('-', 40) + Environment.NewLine);
                    File.AppendAllText(logPath, entry);
                }
            }
            catch
            {
                // Ignore logging failures to avoid cascading crashes.
            }
        }
    }
}
