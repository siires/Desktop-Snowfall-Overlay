using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using DesktopSnowfallOverlay.Config;
using DesktopSnowfallOverlay.Desktop;
using DesktopSnowfallOverlay.Interop;

namespace DesktopSnowfallOverlay.UI
{
    public sealed class SettingsForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action<AppSettings> _onSettingsChanged;
        private readonly Action _onResetSnow;
        private readonly Action _onExitRequested;
        private readonly Func<bool, bool> _onStartupToggle;

        private CheckBox _chkEnabled;
        private CheckBox _chkMusicEnabled;
        private CheckBox _chkStartup;
        private TrackBar _trkIntensity;
        private TrackBar _trkSize;
        private TrackBar _trkSpeed;
        private TrackBar _trkAccumulation;
        private TrackBar _trkIconMelt;
        private TrackBar _trkFps;
        private TrackBar _trkMusicVolume;

        private Label _valIntensity;
        private Label _valSize;
        private Label _valSpeed;
        private Label _valAccumulation;
        private Label _valIconMelt;
        private Label _valFps;
        private Label _valMusicVolume;

        private ComboBox _cmbDefaultAppLayer;
        private ListView _lvApps;
        private Button _btnSetBehindSnow;
        private Button _btnSetInFrontOfSnow;
        private Button _btnSetDefaultRule;
        private Label _lblIconStatus;

        private bool _suppressEvents;
        private bool _allowRealClose;

        private static readonly Color BgColor = Color.FromArgb(24, 27, 34);
        private static readonly Color CardColor = Color.FromArgb(34, 39, 49);
        private static readonly Color InputBg = Color.FromArgb(28, 32, 40);
        private static readonly Color TextPrimary = Color.FromArgb(236, 242, 248);
        private static readonly Color TextSecondary = Color.FromArgb(156, 170, 188);
        private static readonly Color AccentColor = Color.FromArgb(130, 196, 255);
        private static readonly Color FrontAppColor = Color.FromArgb(255, 198, 120);
        private static readonly Color ButtonBg = Color.FromArgb(46, 53, 66);

        public SettingsForm(
            AppSettings settings,
            Icon appIcon,
            Action<AppSettings> onSettingsChanged,
            Action onResetSnow,
            Action onExitRequested,
            Func<bool, bool> onStartupToggle)
        {
            _settings = settings.Clone();
            _onSettingsChanged = onSettingsChanged;
            _onResetSnow = onResetSnow;
            _onExitRequested = onExitRequested;
            _onStartupToggle = onStartupToggle;

            Icon = appIcon;
            Text = "Desktop Snowfall Overlay";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(786, 594);
            BackColor = BgColor;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            BuildLayout();
            LoadFromSettings(_settings);
            RefreshAppsList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int useDark = 1;
            DwmSetWindowAttribute(Handle, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public void SyncExternalSettings(AppSettings updated)
        {
            _suppressEvents = true;
            try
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
                _settings.AppsInFrontOfSnow = new List<string>(updated.AppsInFrontOfSnow);
                _settings.AppsBehindSnow = new List<string>(updated.AppsBehindSnow);
                LoadFromSettings(_settings);
                RefreshAppsList();
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        public void RefreshAppsList()
        {
            if (_lvApps == null || _lvApps.IsDisposed) return;

            string selectedProc = _lvApps.SelectedItems.Count > 0
                ? (_lvApps.SelectedItems[0].Tag as string)
                : null;

            var running = DesktopMonitorService.GetRunningWindowedApps();
            var runningSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            _lvApps.BeginUpdate();
            try
            {
                _lvApps.Items.Clear();

                for (int i = 0; i < running.Count; i++)
                {
                    var app = running[i];
                    runningSet.Add(app.ProcessName);
                    AddAppRow(app.ProcessName, app.SampleTitle, true);
                }

                // Include saved custom rules for apps not currently running
                foreach (string proc in _settings.AppsInFrontOfSnow)
                {
                    if (!runningSet.Contains(proc))
                    {
                        runningSet.Add(proc);
                        AddAppRow(proc, "(not running)", false);
                    }
                }
                foreach (string proc in _settings.AppsBehindSnow)
                {
                    if (!runningSet.Contains(proc))
                    {
                        runningSet.Add(proc);
                        AddAppRow(proc, "(not running)", false);
                    }
                }

                if (!string.IsNullOrEmpty(selectedProc))
                {
                    foreach (ListViewItem item in _lvApps.Items)
                    {
                        if (string.Equals(item.Tag as string, selectedProc, StringComparison.OrdinalIgnoreCase))
                        {
                            item.Selected = true;
                            item.EnsureVisible();
                            break;
                        }
                    }
                }
            }
            finally
            {
                _lvApps.EndUpdate();
            }

            UpdateLayerButtonsState();
        }

        private void AddAppRow(string processName, string title, bool isRunning)
        {
            AppLayerRule rule = _settings.GetRuleForProcess(processName);
            bool effectiveInFront = _settings.IsProcessInFrontOfSnow(processName);

            string layerLabel;
            if (rule == AppLayerRule.InFrontOfSnow)
                layerLabel = "App in front (snow behind)";
            else if (rule == AppLayerRule.BehindSnow)
                layerLabel = "Behind snow (snow on top)";
            else
                layerLabel = effectiveInFront ? "Default: App in front" : "Default: Behind snow";

            var item = new ListViewItem(processName);
            item.Tag = processName;
            item.SubItems.Add(layerLabel);
            item.SubItems.Add(title ?? string.Empty);

            if (effectiveInFront)
                item.ForeColor = FrontAppColor;
            else if (!isRunning)
                item.ForeColor = TextSecondary;
            else
                item.ForeColor = TextPrimary;

            _lvApps.Items.Add(item);
        }

        public void ForceClose()
        {
            _allowRealClose = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowRealClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        private void BuildLayout()
        {
            var titleLabel = new Label
            {
                Text = "Desktop Snowfall",
                Font = new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold),
                ForeColor = TextPrimary,
                Location = new Point(20, 14),
                AutoSize = true
            };

            var subtitleLabel = new Label
            {
                Text = "Real-time desktop snow overlay, icon accumulation & window layers",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = TextSecondary,
                Location = new Point(21, 41),
                AutoSize = true
            };

            _chkEnabled = new CheckBox
            {
                Text = "Enable snowfall",
                ForeColor = AccentColor,
                Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
                Location = new Point(628, 20),
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkEnabled.CheckedChanged += (s, e) => EmitSettingsChanged();

            // Left card: Snow physics, accumulation & music
            var leftCard = new Panel
            {
                BackColor = CardColor,
                Location = new Point(18, 72),
                Size = new Size(370, 418)
            };

            int y = 14;
            _trkIntensity = AddSliderRow(leftCard, "Snow intensity", 5, 200, ref y, out _valIntensity);
            _trkSize = AddSliderRow(leftCard, "Particle size", 40, 220, ref y, out _valSize);
            _trkSpeed = AddSliderRow(leftCard, "Falling speed", 30, 250, ref y, out _valSpeed);
            _trkAccumulation = AddSliderRow(leftCard, "Accumulation", 0, 250, ref y, out _valAccumulation);
            _trkIconMelt = AddSliderRow(leftCard, "Icon snow melt interval", 0, 18, ref y, out _valIconMelt);
            _trkFps = AddSliderRow(leftCard, "FPS limit", 15, 120, ref y, out _valFps);

            _chkMusicEnabled = new CheckBox
            {
                Text = "Background music",
                ForeColor = TextPrimary,
                Location = new Point(14, y + 2),
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkMusicEnabled.CheckedChanged += (s, e) => EmitSettingsChanged();

            _valMusicVolume = new Label
            {
                Text = "",
                ForeColor = AccentColor,
                Location = new Point(268, y + 2),
                Size = new Size(88, 18),
                TextAlign = ContentAlignment.MiddleRight
            };

            _trkMusicVolume = new TrackBar
            {
                Minimum = 0,
                Maximum = 100,
                TickStyle = TickStyle.None,
                AutoSize = false,
                BackColor = CardColor,
                Location = new Point(12, y + 24),
                Size = new Size(344, 28)
            };
            _trkMusicVolume.ValueChanged += (s, e) =>
            {
                UpdateValueLabels();
                EmitSettingsChanged();
            };

            leftCard.Controls.Add(_chkMusicEnabled);
            leftCard.Controls.Add(_valMusicVolume);
            leftCard.Controls.Add(_trkMusicVolume);

            // Right card: Per-app Z-order layers (Behind snow / In front of snow)
            var rightCard = new Panel
            {
                BackColor = CardColor,
                Location = new Point(402, 72),
                Size = new Size(366, 418)
            };

            var layersHeader = new Label
            {
                Text = "Window Layers (Snow vs Apps)",
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                ForeColor = TextPrimary,
                Location = new Point(14, 12),
                AutoSize = true
            };

            var defaultLbl = new Label
            {
                Text = "Default for unlisted windows:",
                ForeColor = TextSecondary,
                Location = new Point(14, 40),
                AutoSize = true
            };

            _cmbDefaultAppLayer = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = InputBg,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Location = new Point(14, 60),
                Size = new Size(244, 24)
            };
            _cmbDefaultAppLayer.Items.Add("Snow in front of apps (default)");
            _cmbDefaultAppLayer.Items.Add("Apps in front of snow");
            _cmbDefaultAppLayer.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressEvents) return;
                _settings.DefaultAppsBehindSnow = (_cmbDefaultAppLayer.SelectedIndex == 0);
                EmitSettingsChanged();
                RefreshAppsList();
            };

            var btnRefreshApps = CreateActionButton("Refresh", new Point(268, 58), new Size(84, 27));
            btnRefreshApps.Click += (s, e) => RefreshAppsList();

            _lvApps = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BackColor = InputBg,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Location = new Point(14, 94),
                Size = new Size(338, 256)
            };
            _lvApps.Columns.Add("App", 96);
            _lvApps.Columns.Add("Layer", 150);
            _lvApps.Columns.Add("Title", 86);
            _lvApps.SelectedIndexChanged += (s, e) => UpdateLayerButtonsState();
            _lvApps.DoubleClick += (s, e) => CycleSelectedAppRule();

            var hintLbl = new Label
            {
                Text = "Double-click an app or use buttons below:",
                Font = new Font("Segoe UI", 8f),
                ForeColor = TextSecondary,
                Location = new Point(14, 355),
                AutoSize = true
            };

            _btnSetBehindSnow = CreateActionButton("Behind snow", new Point(14, 376), new Size(106, 30));
            _btnSetBehindSnow.Click += (s, e) => ApplyRuleToSelectedApp(AppLayerRule.BehindSnow);

            _btnSetInFrontOfSnow = CreateActionButton("In front of snow", new Point(126, 376), new Size(124, 30));
            _btnSetInFrontOfSnow.ForeColor = FrontAppColor;
            _btnSetInFrontOfSnow.Click += (s, e) => ApplyRuleToSelectedApp(AppLayerRule.InFrontOfSnow);

            _btnSetDefaultRule = CreateActionButton("Default", new Point(256, 376), new Size(96, 30));
            _btnSetDefaultRule.Click += (s, e) => ApplyRuleToSelectedApp(AppLayerRule.Default);

            rightCard.Controls.Add(layersHeader);
            rightCard.Controls.Add(defaultLbl);
            rightCard.Controls.Add(_cmbDefaultAppLayer);
            rightCard.Controls.Add(btnRefreshApps);
            rightCard.Controls.Add(_lvApps);
            rightCard.Controls.Add(hintLbl);
            rightCard.Controls.Add(_btnSetBehindSnow);
            rightCard.Controls.Add(_btnSetInFrontOfSnow);
            rightCard.Controls.Add(_btnSetDefaultRule);

            _chkStartup = new CheckBox
            {
                Text = "Start with Windows",
                ForeColor = TextPrimary,
                Location = new Point(20, 504),
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkStartup.CheckedChanged += (s, e) =>
            {
                if (_suppressEvents) return;
                bool desired = _chkStartup.Checked;
                bool ok = _onStartupToggle(desired);
                if (!ok)
                {
                    _suppressEvents = true;
                    _chkStartup.Checked = !desired;
                    _suppressEvents = false;
                    MessageBox.Show(this, "Could not update Windows startup entry.", "Desktop Snowfall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _settings.StartWithWindows = desired;
                _settings.Save();
            };

            var btnReset = CreateActionButton("Reset accumulated snow", new Point(18, 540), new Size(190, 34));
            btnReset.Click += (s, e) => _onResetSnow?.Invoke();

            _lblIconStatus = new Label
            {
                Text = "Desktop icons: scanning...",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = TextSecondary,
                Location = new Point(220, 549),
                Size = new Size(326, 20),
                TextAlign = ContentAlignment.MiddleLeft
            };

            var btnHide = CreateActionButton("Minimize to tray", new Point(558, 540), new Size(120, 34));
            btnHide.Click += (s, e) => Hide();

            var btnExit = CreateActionButton("Exit", new Point(686, 540), new Size(82, 34));
            btnExit.ForeColor = Color.FromArgb(255, 165, 165);
            btnExit.Click += (s, e) => _onExitRequested?.Invoke();

            Controls.Add(titleLabel);
            Controls.Add(subtitleLabel);
            Controls.Add(_chkEnabled);
            Controls.Add(leftCard);
            Controls.Add(rightCard);
            Controls.Add(_chkStartup);
            Controls.Add(btnReset);
            Controls.Add(_lblIconStatus);
            Controls.Add(btnHide);
            Controls.Add(btnExit);
        }

        public void UpdateIconStatus(string statusText)
        {
            if (_lblIconStatus != null && !_lblIconStatus.IsDisposed)
            {
                _lblIconStatus.Text = "Desktop: " + (statusText ?? "");
            }
        }

        private void ApplyRuleToSelectedApp(AppLayerRule rule)
        {
            if (_lvApps.SelectedItems.Count == 0) return;
            string proc = _lvApps.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(proc)) return;

            _settings.SetRuleForProcess(proc, rule);
            EmitSettingsChanged();
            RefreshAppsList();
        }

        private void CycleSelectedAppRule()
        {
            if (_lvApps.SelectedItems.Count == 0) return;
            string proc = _lvApps.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(proc)) return;

            bool currentlyInFront = _settings.IsProcessInFrontOfSnow(proc);
            _settings.SetRuleForProcess(proc, currentlyInFront ? AppLayerRule.BehindSnow : AppLayerRule.InFrontOfSnow);
            EmitSettingsChanged();
            RefreshAppsList();
        }

        private void UpdateLayerButtonsState()
        {
            bool hasSel = _lvApps != null && _lvApps.SelectedItems.Count > 0;
            if (_btnSetBehindSnow != null) _btnSetBehindSnow.Enabled = hasSel;
            if (_btnSetInFrontOfSnow != null) _btnSetInFrontOfSnow.Enabled = hasSel;
            if (_btnSetDefaultRule != null) _btnSetDefaultRule.Enabled = hasSel;
        }

        private TrackBar AddSliderRow(Panel parent, string labelText, int min, int max, ref int y, out Label valueLabel)
        {
            var nameLbl = new Label
            {
                Text = labelText,
                ForeColor = TextPrimary,
                Location = new Point(14, y),
                AutoSize = true
            };

            valueLabel = new Label
            {
                Text = "",
                ForeColor = AccentColor,
                Location = new Point(268, y),
                Size = new Size(88, 18),
                TextAlign = ContentAlignment.MiddleRight
            };

            var trk = new TrackBar
            {
                Minimum = min,
                Maximum = max,
                TickStyle = TickStyle.None,
                AutoSize = false,
                BackColor = CardColor,
                Location = new Point(12, y + 18),
                Size = new Size(344, 28)
            };
            trk.ValueChanged += (s, e) =>
            {
                UpdateValueLabels();
                EmitSettingsChanged();
            };

            parent.Controls.Add(nameLbl);
            parent.Controls.Add(valueLabel);
            parent.Controls.Add(trk);

            y += 54;
            return trk;
        }

        private Button CreateActionButton(string text, Point location, Size size)
        {
            var btn = new Button
            {
                Text = text,
                Location = location,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = ButtonBg,
                ForeColor = TextPrimary,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(68, 78, 96);
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 67, 84);
            return btn;
        }

        private void LoadFromSettings(AppSettings s)
        {
            _suppressEvents = true;
            try
            {
                _chkEnabled.Checked = s.Enabled;
                _chkMusicEnabled.Checked = s.MusicEnabled;
                _chkStartup.Checked = s.StartWithWindows;
                _trkIntensity.Value = ClampInt((int)Math.Round(s.SnowIntensity * 100.0), _trkIntensity.Minimum, _trkIntensity.Maximum);
                _trkSize.Value = ClampInt((int)Math.Round(s.ParticleSize * 100.0), _trkSize.Minimum, _trkSize.Maximum);
                _trkSpeed.Value = ClampInt((int)Math.Round(s.FallingSpeed * 100.0), _trkSpeed.Minimum, _trkSpeed.Maximum);
                _trkAccumulation.Value = ClampInt((int)Math.Round(s.AccumulationRate * 100.0), _trkAccumulation.Minimum, _trkAccumulation.Maximum);
                _trkIconMelt.Value = ClampInt(s.IconMeltIntervalSeconds / 10, _trkIconMelt.Minimum, _trkIconMelt.Maximum);
                _trkFps.Value = ClampInt(s.FpsLimit, _trkFps.Minimum, _trkFps.Maximum);
                _trkMusicVolume.Value = ClampInt((int)Math.Round(s.MusicVolume * 100.0), _trkMusicVolume.Minimum, _trkMusicVolume.Maximum);
                _cmbDefaultAppLayer.SelectedIndex = s.DefaultAppsBehindSnow ? 0 : 1;
                UpdateValueLabels();
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void UpdateValueLabels()
        {
            _valIntensity.Text = _trkIntensity.Value + "%";
            _valSize.Text = _trkSize.Value + "%";
            _valSpeed.Text = _trkSpeed.Value + "%";
            _valAccumulation.Text = _trkAccumulation.Value + "%";
            _valIconMelt.Text = _trkIconMelt.Value == 0 ? "Off" : (_trkIconMelt.Value * 10) + "s";
            _valFps.Text = _trkFps.Value + " FPS";
            _valMusicVolume.Text = _trkMusicVolume.Value + "%";
        }

        private void EmitSettingsChanged()
        {
            if (_suppressEvents) return;

            _settings.Enabled = _chkEnabled.Checked;
            _settings.MusicEnabled = _chkMusicEnabled.Checked;
            _settings.MusicVolume = _trkMusicVolume.Value / 100.0;
            _settings.SnowIntensity = _trkIntensity.Value / 100.0;
            _settings.ParticleSize = _trkSize.Value / 100.0;
            _settings.FallingSpeed = _trkSpeed.Value / 100.0;
            _settings.AccumulationRate = _trkAccumulation.Value / 100.0;
            _settings.IconMeltIntervalSeconds = _trkIconMelt.Value * 10;
            _settings.FpsLimit = _trkFps.Value;
            _settings.DefaultAppsBehindSnow = (_cmbDefaultAppLayer.SelectedIndex == 0);
            _settings.Clamp();
            _settings.Save();

            _onSettingsChanged?.Invoke(_settings.Clone());
        }

        private static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
