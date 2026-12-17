using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Control;

using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Synaesthesia
{
    // Follows a media session through Windows' "Now Playing" API (system media transport
    // controls): the same information as the volume flyout's media controls. It follows
    // whatever is playing, preferring the Spotify desktop app; when nothing is playing it
    // stays with Spotify, or whichever session Windows treats as current. Needs no Spotify
    // login, but only sees apps playing on this PC.
    internal sealed class SystemMediaSession
    {
        // What the session is playing. Any field may be empty; podcasts and videos often have no album.
        public sealed record MediaInfo(string Title, string Artist, string Album, string SourceApp);

        private readonly object m_lock = new();
        private GlobalSystemMediaTransportControlsSessionManager m_manager;
        private MediaSession m_session;
        private readonly List<MediaSession> m_watchedSessions = new();
        private int m_propertiesRequest;
        private volatile MediaInfo m_info;
        private volatile SoftwareBitmap m_artwork;

        // The followed session's track, or null if there's no session or it reports no title.
        public MediaInfo Info => m_info;

        // The session's artwork (Bgra8, premultiplied), or null if it has none or there's no
        // session. Spotify supplies 300x300. A new bitmap replaces it whenever the track changes.
        public SoftwareBitmap Artwork => m_artwork;

        // Raised, on a background thread, when Info or Artwork changes.
        public event Action Changed;

        public async Task StartAsync()
        {
            try
            {
                m_manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                m_manager.SessionsChanged += (_, _) => WatchSessions();
                m_manager.CurrentSessionChanged += (_, _) => SelectSession();
                WatchSessions();
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: couldn't reach the Windows media sessions: {e.Message}");
            }
        }

        // Spotify's AUMID is "SpotifyAB.SpotifyMusic_...!Spotify" for the Store app and "Spotify.exe" otherwise.
        private static bool IsSpotify(MediaSession session) =>
            session.SourceAppUserModelId.Contains("Spotify", StringComparison.OrdinalIgnoreCase);

        private static bool IsPlaying(MediaSession session) =>
            session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        // Watch every session's play state, since the one to follow changes when another starts playing.
        private void WatchSessions()
        {
            IReadOnlyList<MediaSession> sessions;
            try
            {
                sessions = m_manager.GetSessions();
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: couldn't list media sessions: {e.Message}");
                return;
            }

            lock (m_lock)
            {
                foreach (var session in m_watchedSessions)
                {
                    session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                }

                m_watchedSessions.Clear();
                foreach (var session in sessions)
                {
                    session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                    m_watchedSessions.Add(session);
                }
            }

            SelectSession();
        }

        private void OnPlaybackInfoChanged(MediaSession sender, PlaybackInfoChangedEventArgs args) => SelectSession();

        private void SelectSession()
        {
            MediaSession chosen;
            try
            {
                var sessions = m_manager.GetSessions();
                var current = m_manager.GetCurrentSession();
                var playing = sessions.Where(IsPlaying).ToList();

                chosen = playing.FirstOrDefault(IsSpotify)
                    ?? (current != null && IsPlaying(current) ? current : null)
                    ?? playing.FirstOrDefault()
                    ?? sessions.FirstOrDefault(IsSpotify)
                    ?? current;
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: couldn't choose a media session: {e.Message}");
                return;
            }

            lock (m_lock)
            {
                if (chosen?.SourceAppUserModelId == m_session?.SourceAppUserModelId)
                {
                    return;
                }

                if (m_session != null)
                {
                    m_session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                }

                m_session = chosen;
                if (m_session != null)
                {
                    m_session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                }
            }

            _ = LoadMediaPropertiesAsync();
        }

        private void OnMediaPropertiesChanged(MediaSession sender, MediaPropertiesChangedEventArgs args)
        {
            _ = LoadMediaPropertiesAsync();
        }

        private async Task LoadMediaPropertiesAsync()
        {
            // A track change can fire several notifications; only the newest load gets to set the result.
            int request = Interlocked.Increment(ref m_propertiesRequest);
            var session = m_session;
            MediaInfo info = null;
            SoftwareBitmap bitmap = null;

            try
            {
                var properties = session != null ? await session.TryGetMediaPropertiesAsync() : null;
                if (properties != null && !string.IsNullOrEmpty(properties.Title))
                {
                    info = new MediaInfo(properties.Title, properties.Artist ?? "", properties.AlbumTitle ?? "", session.SourceAppUserModelId);
                }

                if (properties?.Thumbnail != null)
                {
                    using var stream = await properties.Thumbnail.OpenReadAsync();
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: couldn't load the media properties: {e.Message}");
            }

            if (request == Volatile.Read(ref m_propertiesRequest))
            {
                m_info = info;
                m_artwork = bitmap;
                Changed?.Invoke();
            }
        }

        // The followed session's app ID, for finding its volume (see AppVolume), or null if there's no session.
        public string SourceApp => m_session?.SourceAppUserModelId;

        public sealed record Timeline(TimeSpan Position, TimeSpan Duration, bool CanSeek);

        // Where the followed session is in its track, or null if there's no session or it reports no
        // length. Apps report the position only now and then, so while playing this adds the time
        // since the last report.
        public Timeline GetTimeline()
        {
            var session = m_session;
            if (session == null)
            {
                return null;
            }

            try
            {
                var timeline = session.GetTimelineProperties();
                var playback = session.GetPlaybackInfo();

                var duration = timeline.EndTime - timeline.StartTime;
                if (duration <= TimeSpan.Zero)
                {
                    return null;
                }

                var position = timeline.Position - timeline.StartTime;
                if (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    position += (DateTimeOffset.Now - timeline.LastUpdatedTime) * (playback.PlaybackRate ?? 1.0);
                }

                position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));
                return new Timeline(position, duration, playback.Controls.IsPlaybackPositionEnabled);
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: couldn't read the timeline: {e.Message}");
                return null;
            }
        }

        // Playback controls for the followed session. Each returns false if there's no session or the app refused.
        public Task<bool> TryTogglePlayPauseAsync() => RunCommandAsync(session => session.TryTogglePlayPauseAsync());
        public Task<bool> TrySkipNextAsync() => RunCommandAsync(session => session.TrySkipNextAsync());
        public Task<bool> TrySkipPreviousAsync() => RunCommandAsync(session => session.TrySkipPreviousAsync());

        // Seeks to position, measured from the start of the track. The API takes 100 ns ticks.
        public Task<bool> TrySeekAsync(TimeSpan position) =>
            RunCommandAsync(session => session.TryChangePlaybackPositionAsync((session.GetTimelineProperties().StartTime + position).Ticks));

        private async Task<bool> RunCommandAsync(Func<MediaSession, IAsyncOperation<bool>> command)
        {
            var session = m_session;
            if (session == null)
            {
                return false;
            }

            try
            {
                return await command(session);
            }
            catch (Exception e)
            {
                Debug.WriteLine($"SystemMediaSession: playback command failed: {e.Message}");
                return false;
            }
        }
    }
}
