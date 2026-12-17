using SpotifyAPI.Web.Auth;
using SpotifyAPI.Web;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Synaesthesia
{
    public class SpotifyConnection
    {
        private static EmbedIOAuthServer m_server;

        // Set the SPOTIFY_CLIENT_ID environment variable to the client ID registered to your app in the
        // Spotify Developer Dashboard, or replace the fallback below. PKCE needs no client secret.
        private static readonly string m_clientId = GetSetting("SPOTIFY_CLIENT_ID", "MY_CLIENT_ID");

        private static string m_verifier = "";

        private static SpotifyClient m_spotifyClient;
        private static MainWindow m_mainWindow;

        private static CurrentlyPlaying m_currentlyPlaying;
        private static long m_fetchedAt;

        // Environment.TickCount64 when the current playback state arrived
        public long FetchedAt => m_fetchedAt;

        private static string GetSetting(string name, string fallback)
        {
            var value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        public SpotifyConnection(MainWindow mainWindow)
        {
            InitializeAuthServer();
            m_mainWindow = mainWindow;
        }

        private async void InitializeAuthServer()
        {
            // Make sure "http://127.0.0.1:5642/callback" is in your spotify application as redirect uri!
            m_server = new EmbedIOAuthServer(new Uri("http://127.0.0.1:5642/callback"), 5642);
            await m_server.Start();

            m_server.AuthorizationCodeReceived += OnAuthorizationCodeReceived;
            m_server.ErrorReceived += OnErrorReceived;

            var (verifier, challenge) = PKCEUtil.GenerateCodes();
            m_verifier = verifier;
            var request = new LoginRequest(m_server.BaseUri, m_clientId, LoginRequest.ResponseType.Code)
            {
                CodeChallengeMethod = "S256",
                CodeChallenge = challenge,
                Scope =
                [
                    Scopes.UserReadEmail,
                    Scopes.UserLibraryRead,
                    Scopes.UserReadPlaybackState,
                    Scopes.UserModifyPlaybackState,
                    Scopes.UserReadCurrentlyPlaying,
                    Scopes.UserReadPlaybackPosition
                ]
            };

            BrowserUtil.Open(request.ToUri());
        }

        private static async Task OnAuthorizationCodeReceived(object sender, AuthorizationCodeResponse response)
        {
            var initialResponse = await new OAuthClient().RequestToken(
                new PKCETokenRequest(m_clientId, response.Code, new Uri("http://127.0.0.1:5642/callback"), m_verifier));

            var authenticator = new PKCEAuthenticator(m_clientId, initialResponse);

            var config = SpotifyClientConfig.CreateDefault().WithAuthenticator(authenticator);
            m_spotifyClient = new SpotifyClient(config);

            m_mainWindow.OnNowPlayingUpdated();
        }

        private static async Task OnErrorReceived(object sender, string error, string state)
        {
            Console.WriteLine($"Aborting authorization, error received: {error}");
            await m_server.Stop();
        }

        public CurrentlyPlaying GetCurrentlyPlaying()
        {
            return m_currentlyPlaying;
        }

        public async Task<CurrentlyPlaying> RequestCurrentlyPlaying()
        {
            if (m_spotifyClient != null)
            {
                try
                {
                    m_currentlyPlaying = await m_spotifyClient.Player.GetCurrentlyPlaying(new PlayerCurrentlyPlayingRequest());
                    m_fetchedAt = Environment.TickCount64;
                    m_mainWindow.ShowStatus(m_currentlyPlaying?.Item == null ? "Spotify reports nothing playing" : "");
                    m_mainWindow.OnNowPlayingUpdated();
                }
                catch (APIException e)
                {
                    m_mainWindow.ShowStatus($"Spotify error {(int?)e.Response?.StatusCode}: {e.Message}");
                }
                catch (Exception e)
                {
                    m_mainWindow.ShowStatus($"Couldn't reach Spotify: {e.Message}");
                }
            }

            return m_currentlyPlaying;
        }

        public async Task<TrackAudioAnalysis> GetAudioAnalysis(string id)
        {
            try
            {
                if (m_spotifyClient != null)
                {
                    return await m_spotifyClient.Tracks.GetAudioAnalysis(id);
                }
            }
            catch (SpotifyAPI.Web.APIException e)
            {
                Console.WriteLine(e.Message);
            }

            return null;
        }

        public async void PlayPause()
        {
            await RunPlayerCommand(async player =>
            {
                var playing = await RequestCurrentlyPlaying();
                if (playing != null)
                {
                    if (playing.IsPlaying)
                    {
                        await player.PausePlayback();
                    }
                    else
                    {
                        await player.ResumePlayback();
                    }
                }
            });
        }

        public async void NextTrack()
        {
            await RunPlayerCommand(player => player.SkipNext());
        }

        public async void PreviousTrack()
        {
            await RunPlayerCommand(player => player.SkipPrevious());
        }

        public async void Seek(long positionMs)
        {
            await RunPlayerCommand(player => player.SeekTo(new PlayerSeekToRequest(positionMs)));
        }

        // The callers are async void, so nothing may escape from here or the app closes
        private async Task RunPlayerCommand(Func<IPlayerClient, Task> command)
        {
            if (m_spotifyClient == null)
            {
                return;
            }

            try
            {
                await command(m_spotifyClient.Player);
            }
            catch (APIException e)
            {
                m_mainWindow.ShowStatus($"Spotify error {(int?)e.Response?.StatusCode}: {e.Message}");
                return;
            }
            catch (Exception e)
            {
                m_mainWindow.ShowStatus($"Playback control failed: {e.GetType().Name}: {e.Message}");
                return;
            }

            await RequestCurrentlyPlaying();
        }

        // The active device's volume, or null if there isn't one that allows changing it
        public async Task<int?> GetVolume()
        {
            if (m_spotifyClient == null)
            {
                return null;
            }

            try
            {
                var playback = await m_spotifyClient.Player.GetCurrentPlayback();
                var device = playback?.Device;
                return device != null && device.SupportsVolume ? device.VolumePercent : null;
            }
            catch (Exception e)
            {
                m_mainWindow.ShowStatus($"Couldn't read the volume: {e.Message}");
                return null;
            }
        }

        public async void SetVolume(int percent)
        {
            await RunPlayerCommand(player => player.SetVolume(new PlayerVolumeRequest(percent)));
        }
    }
}
