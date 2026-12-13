using System;
using System.Drawing;
using System.Windows.Forms;
using DesktopSnowfallOverlay.Audio;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Overlay;

namespace DesktopSnowfallOverlay.UI
{
    public sealed class TrayAndSettingsController : IDisposable
    {
        private readonly AppSettings _settings;
        private readonly OverlayHost _overlayHost;
        private readonly BackgroundMusicPlayer _musicPlayer;
        private readonly Icon _appIcon;
        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _toggleSnowMenuItem;
        private readonly ToolStripMenuItem _toggleMusicMenuItem;
        private readonly SettingsForm _settingsForm;
        private readonly Timer _statusTimer;
        private readonly string _exePath;

        public TrayAndSettingsController(
            AppSettings settings,
            OverlayHost overlayHost,
            BackgroundMusicPlayer musicPlayer,
            string exePath)
        {
            _settings = settings.Clone();
            _overlayHost = overlayHost;
            _musicPlayer = musicPlayer;
            _exePath = exePath;
            _appIcon = TrayIconFactory.CreateSnowflakeIcon(32);

            _toggleSnowMenuItem = new ToolStripMenuItem();
            _toggleMusicMenuItem = new ToolStripMenuItem();
            UpdateToggleLabel();
            _toggleSnowMenuItem.Click += (s, e) => ToggleSnowfall();
            _toggleMusicMenuItem.Click += (s, e) => ToggleMusic();

            var openSettingsItem = new ToolStripMenuItem("Settings...");
            openSettingsItem.Font = new Font(openSettingsItem.Font, FontStyle.Bold);
            openSettingsItem.Click += (s, e) => ShowSettings();

            var resetItem = new ToolStripMenuItem("Reset accumulated snow");
            resetItem.Click += (s, e) => _overlayHost.ResetAccumulatedSnow();

            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += (s, e) => ExitApplication();

            var menu = new ContextMenuStrip();
            menu.Items.Add(openSettingsItem);
            menu.Items.Add(_toggleSnowMenuItem);
            menu.Items.Add(_toggleMusicMenuItem);
            menu.Items.Add(resetItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "Desktop Snowfall Overlay",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (s, e) => ShowSettings();

            _settingsForm = new SettingsForm(
                _settings,
                _appIcon,
                OnSettingsChangedFromForm,
                () => _overlayHost.ResetAccumulatedSnow(),
                ExitApplication,
                enable => AppSettings.ApplyStartupSetting(enable, _exePath));

            _statusTimer = new Timer { Interval = 600 };
            _statusTimer.Tick += (s, e) =>
            {
                if (_settingsForm.Visible && !_settingsForm.IsDisposed)
                {
                    _settingsForm.UpdateIconStatus(_overlayHost.IconDiagnostics);
                }
            };
            _statusTimer.Start();
        }

        public void ShowSettings()
        {
            if (_settingsForm.IsDisposed) return;

            _settingsForm.RefreshAppsList();
            _settingsForm.UpdateIconStatus(_overlayHost.IconDiagnostics);
            if (!_settingsForm.Visible)
            {
                _settingsForm.Show();
            }
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }
            _settingsForm.Activate();
        }

        private void ToggleSnowfall()
        {
            _settings.Enabled = !_settings.Enabled;
            _settings.Save();
            _overlayHost.UpdateSettings(_settings);
            UpdateToggleLabel();
            _settingsForm.SyncExternalSettings(_settings);
        }

        private void ToggleMusic()
        {
            _settings.MusicEnabled = !_settings.MusicEnabled;
            _settings.Save();
            _musicPlayer?.UpdateSettings(_settings.MusicEnabled, _settings.MusicVolume);
            UpdateToggleLabel();
            _settingsForm.SyncExternalSettings(_settings);
        }

        private void OnSettingsChangedFromForm(AppSettings updated)
        {
            _settings.Enabled = updated.Enabled;
            _settings.MusicEnabled = updated.MusicEnabled;
            _settings.MusicVolume = updated.MusicVolume;
            _settings.SnowIntensity = updated.SnowIntensity;
            _settings.ParticleSize = updated.ParticleSize;
            _settings.FallingSpeed = updated.FallingSpeed;
            _settings.AccumulationRate = updated.AccumulationRate;
            _settings.IconMeltIntervalSeconds = updated.IconMeltIntervalSeconds;
            _settings.FpsLimit = updated.FpsLimit;
            _settings.StartWithWindows = updated.StartWithWindows;
            _settings.DefaultAppsBehindSnow = updated.DefaultAppsBehindSnow;
            _settings.AppsInFrontOfSnow = updated.AppsInFrontOfSnow;
            _settings.AppsBehindSnow = updated.AppsBehindSnow;

            _overlayHost.UpdateSettings(_settings);
            _musicPlayer?.UpdateSettings(_settings.MusicEnabled, _settings.MusicVolume);
            UpdateToggleLabel();
        }

        private void UpdateToggleLabel()
        {
            _toggleSnowMenuItem.Text = _settings.Enabled ? "Disable snowfall" : "Enable snowfall";
            _toggleMusicMenuItem.Text = _settings.MusicEnabled ? "Mute music" : "Unmute music";
        }

        private void ExitApplication()
        {
            _notifyIcon.Visible = false;
            _settingsForm.ForceClose();
            Application.ExitThread();
        }

        public void Dispose()
        {
            _statusTimer.Stop();
            _statusTimer.Dispose();
            _notifyIcon.Visible = false;
            if (_notifyIcon.ContextMenuStrip != null)
            {
                _notifyIcon.ContextMenuStrip.Dispose();
                _notifyIcon.ContextMenuStrip = null;
            }
            _notifyIcon.Dispose();
            if (!_settingsForm.IsDisposed)
            {
                _settingsForm.ForceClose();
                _settingsForm.Dispose();
            }
            _appIcon.Dispose();
        }
    }
}
