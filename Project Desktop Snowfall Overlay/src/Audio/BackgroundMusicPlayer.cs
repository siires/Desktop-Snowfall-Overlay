using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopSnowfallOverlay.Config;

namespace DesktopSnowfallOverlay.Audio
{
    public sealed class BackgroundMusicPlayer : IDisposable
    {
        private const string PreferredTrackName = "CgkCFUwWf9BPtMTZC2ph+V48HXBP41vs.m4a";
        private static readonly string[] AudioExtensions = { "*.m4a", "*.mp3", "*.wav", "*.wma" };

        private readonly string _audioFilePath;
        private readonly ManualResetEventSlim _readyEvent = new ManualResetEventSlim(false);
        private Thread _thread;
        private Dispatcher _dispatcher;
        private MediaPlayer _player;

        private bool _musicEnabled;
        private double _volume;
        private bool _isPlaying;
        private bool _disposed;

        public string AudioFilePath => _audioFilePath;
        public bool HasTrack => !string.IsNullOrEmpty(_audioFilePath) && File.Exists(_audioFilePath);

        public BackgroundMusicPlayer(AppSettings initialSettings)
        {
            _musicEnabled = initialSettings.MusicEnabled;
            _volume = ClampVolume(initialSettings.MusicVolume);
            _audioFilePath = ResolveAudioFilePath();
        }

        public void Start()
        {
            if (_disposed || _thread != null || !HasTrack)
                return;

            _thread = new Thread(AudioThreadMain)
            {
                Name = "SnowfallMusicThread",
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _readyEvent.Wait(1500);
        }

        public void UpdateSettings(bool musicEnabled, double volume)
        {
            _musicEnabled = musicEnabled;
            _volume = ClampVolume(volume);

            var disp = _dispatcher;
            if (_disposed || disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished)
                return;

            disp.BeginInvoke(new Action(ApplyPlaybackStateOnThread));
        }

        private void AudioThreadMain()
        {
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                _player = new MediaPlayer();

                _player.MediaEnded += (s, e) =>
                {
                    if (_disposed || _player == null) return;
                    _player.Position = TimeSpan.Zero;
                    if (_musicEnabled && _volume > 0.001)
                    {
                        _player.Play();
                        _isPlaying = true;
                    }
                };

                _player.MediaFailed += (s, e) =>
                {
                    AppLogger.LogError("Background music playback error.", e.ErrorException);
                };

                _player.Volume = _volume;
                _player.Open(new Uri(_audioFilePath, UriKind.Absolute));

                _readyEvent.Set();
                ApplyPlaybackStateOnThread();

                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                AppLogger.LogError("Failed to initialize background music thread.", ex);
                _readyEvent.Set();
            }
            finally
            {
                if (_player != null)
                {
                    try
                    {
                        _player.Stop();
                        _player.Close();
                    }
                    catch
                    {
                    }
                    _player = null;
                }
            }
        }

        private void ApplyPlaybackStateOnThread()
        {
            if (_disposed || _player == null) return;

            _player.Volume = _volume;
            bool shouldPlay = _musicEnabled && _volume > 0.001;

            if (shouldPlay && !_isPlaying)
            {
                _player.Play();
                _isPlaying = true;
            }
            else if (!shouldPlay && _isPlaying)
            {
                _player.Pause();
                _isPlaying = false;
            }
        }

        public static string ResolveAudioFilePath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string parentDir = null;
            try
            {
                parentDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
            }
            catch
            {
            }

            string[] searchDirs = parentDir != null ? new[] { baseDir, parentDir } : new[] { baseDir };

            // 1. Prefer the exact track placed by user
            foreach (string dir in searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                string preferred = Path.Combine(dir, PreferredTrackName);
                if (File.Exists(preferred))
                    return preferred;
            }

            // 2. Fallback to any supported audio file in build or project root
            foreach (string dir in searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                foreach (string pattern in AudioExtensions)
                {
                    string[] matches = Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly);
                    if (matches.Length > 0)
                        return matches[0];
                }
            }

            return null;
        }

        private static double ClampVolume(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.35;
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var disp = _dispatcher;
            if (disp != null && !disp.HasShutdownStarted && !disp.HasShutdownFinished)
            {
                try
                {
                    disp.InvokeShutdown();
                }
                catch
                {
                }
            }

            if (_thread != null && _thread.IsAlive)
            {
                _thread.Join(1500);
            }
            _readyEvent.Dispose();
        }
    }
}
