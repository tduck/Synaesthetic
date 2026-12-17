using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using SpotifyAPI.Web;
using Swan;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.Core;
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
            Pinwheel = 3,
            Ripple = 4,
            Flash = 5,
            EqVisualizer = 6,
            StereoVolume = 7
        };

        public class LightingDevice
        {
            public string m_deviceId;
            public string m_displayName;
            public LampArray m_lampArray;

            public LightingEffect m_effect;
        }

        public static Windows.UI.Color SpotifyGreenColor = ColorHelper.FromArgb(0xFF, 0x1E, 0xD7, 0x60);

        private readonly DeviceWatcher m_deviceWatcher = DeviceInformation.CreateWatcher(LampArray.GetDeviceSelector());
        private Dictionary<string, LightingDevice> m_lightingDevices;
        private bool m_updatingDeviceList;                  // ignore selection changes while the device list is rebuilt

        private readonly UISettings m_uiSettings = new();

        private readonly DispatcherQueue m_dispatcher = DispatcherQueue.GetForCurrentThread();
        public new DispatcherQueue DispatcherQueue { get => m_dispatcher; }

        private readonly HttpClient m_httpClient = new();
        public HttpClient HttpClient { get => m_httpClient; }

        private LampArrayEffectPlaylist m_playlist;

        private SpotifyConnection m_spotifyConnection;
        public SpotifyConnection SpotifyConnection { get => m_spotifyConnection; }

        private CurrentlyPlaying m_currentlyPlaying;
        public CurrentlyPlaying CurrentlyPlaying { get => m_currentlyPlaying; }

        private long m_lastCurrentlyPlayingRequestedTimestamp = 0;

        private long m_currentlyPlayingTimestamp = 0;
        public long CurrentlyPlayingTimestamp { get => m_currentlyPlayingTimestamp; }

        public bool IsCurrentlyPlayingTrack
        {
            get
            {
                if (m_currentlyPlaying != null && m_currentlyPlaying.Item != null)
                {
                    return m_currentlyPlaying.Item.Type == ItemType.Track;
                }
                else
                {
                    // Don't assume we're dealing with a track that will have audio data
                    return false;
                }
            }
        }


        private string m_currentlyPlayingId = "";
        public string CurrentlyPlayingId { get => m_currentlyPlayingId; }

        // Album artwork mode
        private string m_currentArtworkUrl = "";
        public string CurrentArtworkUrl { get => m_currentArtworkUrl; }

        private string m_selectedMode = "";
        public string SelectedMode { get => m_selectedMode; }

        private readonly DispatcherQueueTimer m_nowPlayingTimer;
        private readonly DispatcherQueueTimer m_positionTimer;
        private readonly DispatcherQueueTimer m_seekTimer;
        private bool m_updatingPosition;
        private readonly DispatcherQueueTimer m_volumeRefreshTimer;
        private readonly DispatcherQueueTimer m_volumeSendTimer;
        private bool m_updatingVolume;

        public MainWindow()
        {
            this.InitializeComponent();

            // Stop loopback capture so its thread doesn't outlive the window
            this.Closed += (_, _) => AudioAnalyzer.Shutdown();

            m_lightingDevices = new Dictionary<string, LightingDevice>();

            m_uiSettings.ColorValuesChanged += Settings_ColorValuesChanged;
            EvaluateSystemTheme();

            var enumVals = Enum.GetNames(typeof(LightingMode));
            LightingModeSelector.ItemsSource = enumVals.ToList();
            LightingModeSelector.SelectedIndex = 0;

            m_deviceWatcher.Added += Watcher_Added;
            m_deviceWatcher.Removed += Watcher_Removed;
            m_deviceWatcher.Start();

            m_spotifyConnection = new SpotifyConnection(this);
            Preview.Start(this);

            // Poll even when no lighting effect is running
            m_nowPlayingTimer = m_dispatcher.CreateTimer();
            m_nowPlayingTimer.Interval = TimeSpan.FromSeconds(1);
            m_nowPlayingTimer.Tick += (_, _) => LightingEffect.RefreshNowPlayingIfNeeded(this);
            m_nowPlayingTimer.Start();

            m_positionTimer = m_dispatcher.CreateTimer();
            m_positionTimer.Interval = TimeSpan.FromMilliseconds(250);
            m_positionTimer.Tick += (_, _) => RefreshPosition();
            m_positionTimer.Start();

            m_volumeRefreshTimer = m_dispatcher.CreateTimer();
            m_volumeRefreshTimer.Interval = TimeSpan.FromSeconds(5);
            m_volumeRefreshTimer.Tick += (_, _) => RefreshVolume();
            m_volumeRefreshTimer.Start();

            m_volumeSendTimer = m_dispatcher.CreateTimer();
            m_volumeSendTimer.Interval = TimeSpan.FromMilliseconds(300);
            m_volumeSendTimer.IsRepeating = false;
            m_volumeSendTimer.Tick += (_, _) => m_spotifyConnection.SetVolume((int)VolumeSlider.Value);

            // Seek once the slider stops moving, not for every step of a drag
            m_seekTimer = m_dispatcher.CreateTimer();
            m_seekTimer.Interval = TimeSpan.FromMilliseconds(400);
            m_seekTimer.IsRepeating = false;
            m_seekTimer.Tick += (_, _) => m_spotifyConnection.Seek((long)PositionSlider.Value);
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
            m_dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                EvaluateSystemTheme();
            });
        }

        public void ShowStatus(string status)
        {
            m_dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () => StatusText.Text = status);
        }

        public void OnNowPlayingUpdated()
        {
            m_dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                RefreshNowPlayingUI();
            });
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
            m_dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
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

        public void NotifyNowPlayingRequested()
        {
            if (m_spotifyConnection != null)
            {
                _ = m_spotifyConnection.RequestCurrentlyPlaying();
            }
        }

        public void RefreshNowPlayingUI()
        {
            var lastTrackId = m_currentlyPlayingId;

            // Save the current timestamp along with this call to help us know where we are in the track
            // (will help us not peg the Spotify servers for a constant progress report -- we can infer it
            // based on how many milliseconds we are beyond the last time we queried this)
            var currentlyPlaying = m_spotifyConnection.GetCurrentlyPlaying();

            lock (m_currentlyPlayingId)
            {
                if (currentlyPlaying == null)
                {
                    return;
                }

                if (currentlyPlaying.Timestamp > m_lastCurrentlyPlayingRequestedTimestamp)
                {
                    m_lastCurrentlyPlayingRequestedTimestamp = currentlyPlaying.Timestamp;

                    m_currentlyPlaying = currentlyPlaying;
                    m_currentlyPlayingTimestamp = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                }

                if (m_currentlyPlaying != null)
                {
                    // Have we changed tracks? If so, update the UI.
                    var currentlyPlayingId = GetCurrentlyPlayingId();
                    if (lastTrackId != currentlyPlayingId)
                    {
                        m_currentlyPlayingId = currentlyPlayingId;

                        var currentTrackName = "";
                        var currentArtistName = "";
                        var currentAlbumName = "";
                        var currentArtwork = "";

                        switch (m_currentlyPlaying.CurrentlyPlayingType)
                        {
                            case "episode":
                                {
                                    var episode = m_currentlyPlaying.Item as FullEpisode;
                                    currentTrackName = episode.Name;
                                    currentArtistName = episode.Show.Name;
                                    // currentAlbumName = episode.Show.;

                                    if (episode.Images.Count > 0)
                                    {
                                        currentArtwork = episode.Images[0].Url;
                                    }

                                    break;
                                }
                            case "track":
                                {
                                    var track = m_currentlyPlaying.Item as FullTrack;
                                    currentTrackName = track.Name;

                                    foreach (var artist in track.Artists)
                                    {
                                        if (currentArtistName != "")
                                        {
                                            currentArtistName += ", ";
                                        }

                                        currentArtistName += artist.Name;
                                    }

                                    currentAlbumName = track.Album.Name;

                                    if (track.Album.Images.Count > 0)
                                    {
                                        currentArtwork = track.Album.Images[0].Url;
                                    }

                                    break;
                                }
                            default:
                                break;
                        }

                        TrackNameText.Text = currentTrackName;
                        ArtistNameText.Text = currentArtistName;
                        AlbumNameText.Text = currentAlbumName;

                        if (currentArtwork != "")
                        {
                            try
                            {
                                if (m_currentArtworkUrl != currentArtwork)
                                {
                                    m_currentArtworkUrl = currentArtwork;
                                    AlbumArtwork.Source = new BitmapImage(new Uri(currentArtwork));
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine(ex.Message);
                                m_currentArtworkUrl = "";
                                AlbumArtwork.Source = null;
                            }
                        }
                    }
                }
                else
                {
                    AlbumArtwork.Source = null;
                }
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
                case "Pinwheel":
                    {
                        return new TempoAndMeterEffect(this, device, TempoAndMeterEffect.TempoAndMeterEffectStyle.Pinwheel);
                    }
                case "Ripple":
                    {
                        return new TempoAndMeterEffect(this, device, TempoAndMeterEffect.TempoAndMeterEffectStyle.Ripple);
                    }
                case "Flash":
                    {
                        return new TempoAndMeterEffect(this, device, TempoAndMeterEffect.TempoAndMeterEffectStyle.Flash);
                    }
                case "EqVisualizer":
                    {
                        return new EqVisualizerEffect(this, device);
                    }
                case "StereoVolume":
                    {
                        return new StereoVolumeEffect(this, device);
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

        private string GetCurrentlyPlayingId()
        {
            if (m_currentlyPlaying != null)
            {
                switch (m_currentlyPlaying.CurrentlyPlayingType)
                {
                    case "episode":
                        {
                            var episode = m_currentlyPlaying.Item as FullEpisode;
                            return episode.Id;
                        }
                    case "track":
                        {
                            var track = m_currentlyPlaying.Item as FullTrack;
                            return track.Id;
                        }
                    default:
                        break;
                }
            }

            return "";
        }

        private void RefreshPosition()
        {
            // Leave the slider alone while a seek is waiting to be sent
            if (m_seekTimer.IsRunning)
            {
                return;
            }

            var playing = m_spotifyConnection.GetCurrentlyPlaying();
            long duration = playing?.Item switch
            {
                FullTrack track => track.DurationMs,
                FullEpisode episode => episode.DurationMs,
                _ => 0
            };

            long position = 0;
            if (duration > 0)
            {
                // Spotify is asked once a second, so fill in the time since its last answer
                position = playing.ProgressMs ?? 0;
                if (playing.IsPlaying)
                {
                    position += Environment.TickCount64 - m_spotifyConnection.FetchedAt;
                }

                position = Math.Clamp(position, 0, duration);
            }

            m_updatingPosition = true;
            PositionSlider.IsEnabled = duration > 0;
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

        private async void RefreshVolume()
        {
            var volume = await m_spotifyConnection.GetVolume();

            // Don't overwrite a change that is still waiting to be sent
            if (m_volumeSendTimer.IsRunning)
            {
                return;
            }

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

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            m_spotifyConnection.PlayPause();
        }

        private void PrevTrackButton_Click(object sender, RoutedEventArgs e)
        {
            m_spotifyConnection.PreviousTrack();
        }

        private void NextTrackButton_Click(object sender, RoutedEventArgs e)
        {
            m_spotifyConnection.NextTrack();
        }
    }
}
