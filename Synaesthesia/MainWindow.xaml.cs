using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Graphics.Imaging;
using Windows.UI.ViewManagement;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Synaesthesia
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        enum LightingMode
        {
            AlbumArtwork = 0,
            PitchVisualizer = 1,
            VolumeVisualizer = 2,
            Ripple = 3,
            Flash = 4,
            EqVisualizer = 5,
            StereoVolume = 6,
            Spectrogram = 7,
            Fire = 8,
            AlbumPalette = 9,
            DrumDetector = 10
        };

        public class LightingDevice
        {
            public string m_deviceId;
            public string m_displayName;
            public LampArray m_lampArray;

            public LightingEffect m_effect;
        }

        // Shown by the audio effects when no audio can be captured (no output device, or capture failed)
        public static readonly Windows.UI.Color NoAudioColor = ColorHelper.FromArgb(0xFF, 0x40, 0x40, 0x40);

        private readonly DeviceWatcher m_deviceWatcher = DeviceInformation.CreateWatcher(LampArray.GetDeviceSelector());
        private Dictionary<string, LightingDevice> m_lightingDevices;
        private bool m_updatingDeviceList;                  // ignore selection changes while the device list is rebuilt

        private readonly UISettings m_uiSettings = new();

        private readonly DispatcherQueue m_dispatcher = DispatcherQueue.GetForCurrentThread();
        public new DispatcherQueue DispatcherQueue { get => m_dispatcher; }

        private readonly HttpClient m_httpClient = new();
        public HttpClient HttpClient { get => m_httpClient; }

        private LampArrayEffectPlaylist m_playlist;

        // Windows' "Now Playing" session: track details, artwork, position and playback controls
        private readonly SystemMediaSession m_mediaSession = new();
        internal SystemMediaSession MediaSession { get => m_mediaSession; }

        private string m_selectedMode = "";
        public string SelectedMode { get => m_selectedMode; }

        private readonly DispatcherQueueTimer m_positionTimer;
        private readonly DispatcherQueueTimer m_seekTimer;
        private bool m_updatingPosition;
        private readonly DispatcherQueueTimer m_volumeRefreshTimer;
        private readonly DispatcherQueueTimer m_volumeSendTimer;
        private bool m_updatingVolume;

        // Set once the window closes. Its controls are torn down then, and touching one throws
        // "Catastrophic failure" (E_UNEXPECTED), so timer ticks and queued updates check this first.
        private bool m_closed;

        public MainWindow()
        {
            this.InitializeComponent();

            this.Closed += (_, _) => OnClosed();

            m_lightingDevices = new Dictionary<string, LightingDevice>();

            m_uiSettings.ColorValuesChanged += Settings_ColorValuesChanged;
            EvaluateSystemTheme();

            var enumVals = Enum.GetNames(typeof(LightingMode));
            LightingModeSelector.ItemsSource = enumVals.ToList();
            LightingModeSelector.SelectedIndex = 0;

            m_deviceWatcher.Added += Watcher_Added;
            m_deviceWatcher.Removed += Watcher_Removed;
            m_deviceWatcher.Start();

            m_mediaSession.Changed += () => RunOnUIThread(UpdateNowPlayingDisplay);
            _ = m_mediaSession.StartAsync();
            Preview.Start(this);

            m_positionTimer = m_dispatcher.CreateTimer();
            m_positionTimer.Interval = TimeSpan.FromMilliseconds(250);
            m_positionTimer.Tick += (_, _) => { if (!m_closed) RefreshPosition(); };
            m_positionTimer.Start();

            m_volumeRefreshTimer = m_dispatcher.CreateTimer();
            m_volumeRefreshTimer.Interval = TimeSpan.FromSeconds(1);     // a local call now, so it can follow the mixer closely
            m_volumeRefreshTimer.Tick += (_, _) => { if (!m_closed) RefreshVolume(); };
            m_volumeRefreshTimer.Start();

            m_volumeSendTimer = m_dispatcher.CreateTimer();
            m_volumeSendTimer.Interval = TimeSpan.FromMilliseconds(300);
            m_volumeSendTimer.IsRepeating = false;
            m_volumeSendTimer.Tick += (_, _) => AppVolume.SetVolume(m_mediaSession.SourceApp, (float)VolumeSlider.Value / 100);

            // Seek once the slider stops moving, not for every step of a drag
            m_seekTimer = m_dispatcher.CreateTimer();
            m_seekTimer.Interval = TimeSpan.FromMilliseconds(400);
            m_seekTimer.IsRepeating = false;
            m_seekTimer.Tick += async (_, _) => await m_mediaSession.TrySeekAsync(TimeSpan.FromMilliseconds(PositionSlider.Value));
        }

        private void OnClosed()
        {
            m_closed = true;
            m_positionTimer.Stop();
            m_seekTimer.Stop();
            m_volumeRefreshTimer.Stop();
            m_volumeSendTimer.Stop();

            // Stop loopback capture so its thread doesn't outlive the window
            AudioAnalyzer.Shutdown();
        }

        // Runs an update on the UI thread, unless the window has closed by the time it gets there
        private void RunOnUIThread(Action update)
        {
            m_dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                if (!m_closed)
                {
                    update();
                }
            });
        }

        private bool IsColorLight(Windows.UI.Color clr)
        {
            return (((5 * clr.G) + (2 * clr.R) + clr.B) > (8 * 128));
        }

        private void EvaluateSystemTheme()
        {
            var background = m_uiSettings.GetColorValue(UIColorType.Background);
            if (IsColorLight(background))
            {
                MainGrid.RequestedTheme = ElementTheme.Light;
            }
            else
            {
                MainGrid.RequestedTheme = ElementTheme.Dark;
            }
        }

        private void Settings_ColorValuesChanged(UISettings sender, object args)
        {
            RunOnUIThread(EvaluateSystemTheme);
        }

        public void ShowStatus(string status)
        {
            RunOnUIThread(() => StatusText.Text = status);
        }

        private async void Watcher_Added(DeviceWatcher sender, DeviceInformation args)
        {
            if (m_playlist != null)
            {
                m_playlist.Stop();
            }

            try
            {
                LightingDevice device = new LightingDevice
                {
                    m_deviceId = args.Id,
                    m_displayName = args.Name,
                    m_lampArray = await LampArray.FromIdAsync(args.Id)
                };

                lock (m_lightingDevices)
                {
                    if (m_lightingDevices.TryAdd(args.Id, device))
                    {
                        UpdateConnectedDevicesSummary();
                    }
                }

                RefreshEffects();
            }
            catch (Exception e)
            {
                Console.WriteLine(e.Message);
            }
        }

        private void Watcher_Removed(DeviceWatcher sender, DeviceInformationUpdate args)
        {
            lock (m_lightingDevices)
            {
                if (m_lightingDevices.Remove(args.Id))
                {
                    UpdateConnectedDevicesSummary();
                }
            }
        }

        // Rebuilds the device list on the UI thread, keeping the selected device selected if it's
        // still connected. If it isn't, the preview falls back to the sample layout.
        private void UpdateConnectedDevicesSummary()
        {
            RunOnUIThread(() =>
            {
                List<LightingDevice> devices;
                lock (m_lightingDevices)
                {
                    devices = m_lightingDevices.Values.ToList();
                }

                AttachedDevicesText.Text = "Connected Devices (" + devices.Count + ")";

                var selectedId = (DeviceList.SelectedItem as ListViewItem)?.Tag as string;
                ListViewItem stillSelected = null;

                m_updatingDeviceList = true;
                DeviceList.Items.Clear();
                foreach (var device in devices)
                {
                    var item = new ListViewItem { Content = device.m_displayName, Tag = device.m_deviceId };
                    DeviceList.Items.Add(item);
                    if (device.m_deviceId == selectedId)
                    {
                        stillSelected = item;
                    }
                }
                DeviceList.SelectedItem = stillSelected;
                m_updatingDeviceList = false;

                if (selectedId != null && stillSelected == null)
                {
                    Preview.ShowDevice(null, null);
                }
            });
        }

        private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (m_updatingDeviceList)
            {
                return;
            }

            LightingDevice device = null;
            if ((DeviceList.SelectedItem as ListViewItem)?.Tag is string id)
            {
                lock (m_lightingDevices)
                {
                    m_lightingDevices.TryGetValue(id, out device);
                }
            }

            if (device != null)
            {
                Preview.ShowDevice(new HardwareLampDevice(device.m_lampArray), device.m_displayName);
            }
            else
            {
                Preview.ShowDevice(null, null);
            }
        }

        private SoftwareBitmap m_shownSystemArtwork;

        // Fills in the Now Playing section from Windows' media session, on the UI thread.
        private async void UpdateNowPlayingDisplay()
        {
            var info = m_mediaSession.Info;
            TrackNameText.Text = info?.Title ?? "";
            ArtistNameText.Text = info?.Artist ?? "";
            AlbumNameText.Text = info?.Album ?? "";

            var artwork = info != null ? m_mediaSession.Artwork : null;
            if (artwork == m_shownSystemArtwork)
            {
                return;
            }

            m_shownSystemArtwork = artwork;
            try
            {
                if (artwork == null)
                {
                    AlbumArtwork.Source = null;
                }
                else
                {
                    var source = new SoftwareBitmapSource();
                    AlbumArtwork.Source = source;
                    await source.SetBitmapAsync(artwork);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't show the album artwork: {ex.Message}");
                m_shownSystemArtwork = null;
                AlbumArtwork.Source = null;
            }
        }

        private void RefreshEffects()
        {
            lock (m_lightingDevices)
            {
                if (m_lightingDevices.Count > 0)
                {
                    if (m_playlist != null)
                    {
                        m_playlist.Stop();
                        m_playlist = null;
                    }

                    m_playlist = new LampArrayEffectPlaylist
                    {
                        EffectStartMode = LampArrayEffectStartMode.Simultaneous,
                        RepetitionMode = LampArrayRepetitionMode.Forever
                    };

                    foreach (var device in m_lightingDevices.Values)
                    {
                        device.m_effect = CreateEffect(new HardwareLampDevice(device.m_lampArray));
                        m_playlist.Append(device.m_effect.GetEffect());
                    }

                    m_playlist.Start();
                }
            }
        }

        public LightingEffect CreateEffect(ILampDevice device)
        {
            switch (m_selectedMode)
            {
                case "AlbumArtwork":
                    {
                        return new AlbumArtworkEffect(this, device);
                    }
                case "PitchVisualizer":
                    {
                        return new PitchVisualizerEffect(this, device);
                    }
                case "VolumeVisualizer":
                    {
                        return new VolumeVisualizerEffect(this, device);
                    }
                case "Ripple":
                    {
                        return new RippleEffect(this, device);
                    }
                case "Flash":
                    {
                        return new FlashEffect(this, device);
                    }
                case "EqVisualizer":
                    {
                        return new EqVisualizerEffect(this, device);
                    }
                case "StereoVolume":
                    {
                        return new StereoVolumeEffect(this, device);
                    }
                case "Spectrogram":
                    {
                        return new SpectrogramEffect(this, device);
                    }
                case "Fire":
                    {
                        return new FireEffect(this, device);
                    }
                case "AlbumPalette":
                    {
                        return new AlbumPaletteEffect(this, device);
                    }
                case "DrumDetector":
                    {
                        return new DrumDetectorEffect(this, device);
                    }
                default:
                    {
                        return null;
                    }
            }
        }

        private void LightingModeSelectorChanged(object sender, SelectionChangedEventArgs args)
        {
            var mode = args.AddedItems[0] as string;
            if (mode != "" && mode != m_selectedMode)
            {
                m_selectedMode = mode;
                RefreshEffects();
            }
        }

        private void RefreshPosition()
        {
            // Leave the slider alone while a seek is waiting to be sent
            if (m_seekTimer.IsRunning)
            {
                return;
            }

            var timeline = m_mediaSession.GetTimeline();
            long duration = (long)(timeline?.Duration.TotalMilliseconds ?? 0);
            long position = (long)(timeline?.Position.TotalMilliseconds ?? 0);

            m_updatingPosition = true;
            PositionSlider.IsEnabled = timeline?.CanSeek ?? false;
            PositionSlider.Maximum = duration;
            PositionSlider.Value = position;
            m_updatingPosition = false;

            ElapsedText.Text = FormatTime(position);
            DurationText.Text = FormatTime(duration);
        }

        private static string FormatTime(long ms)
        {
            var time = TimeSpan.FromMilliseconds(ms);
            return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        }

        private void PositionSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (m_updatingPosition || m_seekTimer == null)
            {
                return;
            }

            ElapsedText.Text = FormatTime((long)e.NewValue);
            m_seekTimer.Stop();
            m_seekTimer.Start();
        }

        // The volume slider shows the playing app's volume in the Windows volume mixer
        private void RefreshVolume()
        {
            // Don't overwrite a change that is still waiting to be sent
            if (m_volumeSendTimer.IsRunning)
            {
                return;
            }

            var level = AppVolume.GetVolume(m_mediaSession.SourceApp);
            int? volume = level != null ? (int)MathF.Round(level.Value * 100) : null;

            m_updatingVolume = true;
            VolumeSlider.IsEnabled = volume != null;
            VolumeSlider.Value = volume ?? 0;
            VolumeText.Text = volume?.ToString() ?? "";
            m_updatingVolume = false;
        }

        private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (m_updatingVolume || m_volumeSendTimer == null)
            {
                return;
            }

            VolumeText.Text = ((int)e.NewValue).ToString();
            m_volumeSendTimer.Stop();
            m_volumeSendTimer.Start();
        }

        // The playback buttons control the app Windows' media session is following
        private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            await m_mediaSession.TryTogglePlayPauseAsync();
        }

        private async void PrevTrackButton_Click(object sender, RoutedEventArgs e)
        {
            await m_mediaSession.TrySkipPreviousAsync();
        }

        private async void NextTrackButton_Click(object sender, RoutedEventArgs e)
        {
            await m_mediaSession.TrySkipNextAsync();
        }
    }
}
