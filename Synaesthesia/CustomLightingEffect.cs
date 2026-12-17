using SpotifyAPI.Web;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;

namespace Synaesthesia
{
    internal abstract class CustomLightingEffect : LightingEffect
    {
        private static readonly DateTime m_unixStart = new DateTime(1970, 1, 1);
        private LampArrayCustomEffect m_effect;

        // This value represents 30 FPS refresh rate for Custom effects
        private const int m_callbackIntervalMs = 33;

        protected struct LampFadeout
        {
            public Windows.UI.Color Color;
            public int FramesLeft;
        }

        protected Dictionary<int, LampFadeout> m_lampFadeouts = new();
        protected int m_fadeoutFrameCount = 10;

        // Spotify playback state and audio analysis, used by the Tempo effects. Nothing fetches them
        // any more (Spotify's audio analysis returns 403), so those effects stay idle until they get
        // local beat detection.
        protected CurrentlyPlaying m_currentlyPlaying;
        protected TrackAudioAnalysis m_audioAnalysis;
        protected bool m_currentlyPlayingIsDirty = true;

        protected Windows.UI.Color[] m_lampColors;

        protected float GetCurrentSpot()
        {
            if (m_currentlyPlaying != null && m_currentlyPlaying.ProgressMs != null)
            {
                // Spotify's Timestamp is when it measured ProgressMs, in Unix milliseconds
                long msNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var currentSpot = (msNow - m_currentlyPlaying.Timestamp) + m_currentlyPlaying.ProgressMs.Value;
                return (float)currentSpot / 1000.0f;
            }
            else
            {
                return 0;
            }
        }

#nullable enable

        protected Section? GetCurrentSection(float currentSpot)
        {
            if (m_audioAnalysis != null)
            {
                for (int i = 0; i < m_audioAnalysis.Sections.Count; i++)
                {
                    var section = m_audioAnalysis.Sections[i];
                    if (section.Start <= currentSpot && (section.Start + section.Duration) >= currentSpot)
                    {
                        return section;
                    }
                }
            }

            return null;
        }

        protected Segment? GetCurrentSegment(float currentSpot)
        {
            if (m_audioAnalysis != null)
            {
                for (int i = 0; i < m_audioAnalysis.Segments.Count; i++)
                {
                    var segment = m_audioAnalysis.Segments[i];
                    if (segment.Start <= currentSpot && (segment.Start + segment.Duration) >= currentSpot)
                    {
                        return segment;
                    }
                }
            }

            return null;
        }

        protected TimeInterval? GetCurrentBar(float currentSpot)
        {
            if (m_audioAnalysis != null && m_audioAnalysis.Bars != null)
            {
                for (int i = 0; i < m_audioAnalysis.Bars.Count; i++)
                {
                    var bar = m_audioAnalysis.Bars[i];
                    if (bar.Start <= currentSpot && (bar.Start + bar.Duration) >= currentSpot)
                    {
                        return bar;
                    }
                }
            }

            return null;
        }

#nullable disable

        public CustomLightingEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_lampColors = new Windows.UI.Color[lampArray.LampCount];
        }

        public override ILampArrayEffect GetEffect()
        {
            if (m_effect == null)
            {
                m_effect = new LampArrayCustomEffect(HardwareLampArray, m_lampIndices);
                m_effect.UpdateRequested += CustomEffectUpdateRequested;
                m_effect.UpdateInterval = TimeSpan.FromMilliseconds(m_callbackIntervalMs);
            }

            return m_effect;
        }

        private void CustomEffectUpdateRequested(LampArrayCustomEffect sender, LampArrayUpdateRequestedEventArgs args)
        {
            if (sender == m_effect)
            {
                args.SetColorsForIndices(RenderFrame(), m_lampIndices);
            }
        }

        public override Windows.UI.Color[] RenderFrame()
        {
            DoCustomEffectUpdate();
            return m_lampColors;
        }

        protected abstract void DoCustomEffectUpdate();
    }
}
