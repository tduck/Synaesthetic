using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Synaesthesia
{
    // The current album artwork's standout colors, flowing slowly across the device in soft
    // blobs. Louder music makes the colors brighter and the flow quicker. When the track
    // changes, the new palette fades in.
    //
    // Works on any device: blobs are sized from the device's real size (a mouse shows one or
    // two colors at a time, a keyboard several), and they drift over time too, so a device
    // with a single lamp still cycles through the palette.
    class AlbumPaletteEffect : CustomLightingEffect
    {
        // Shown until artwork arrives, or when the playing app has none
        private static readonly Windows.UI.Color[] s_defaultPalette =
        [
            Windows.UI.Color.FromArgb(0xFF, 0, 180, 255),
            Windows.UI.Color.FromArgb(0xFF, 120, 60, 255),
            Windows.UI.Color.FromArgb(0xFF, 255, 40, 170),
            Windows.UI.Color.FromArgb(0xFF, 0, 220, 160),
        ];

        private const float BlobsAcross = 2.5f;             // blobs along the device's longest side
        private const float MinBlobSizeMeters = 0.15f / BlobsAcross;  // so small devices show broad color rather than speckles
        private const float CrossfadeSeconds = 1.5f;
        private const float QuietBrightness = 0.55f;        // brightness in silence; full brightness when loud

        private readonly LampLayout m_layout;
        private readonly float m_blobMeters;
        private readonly Stopwatch m_clock = Stopwatch.StartNew();
        private float m_lastTime;
        private float m_level;
        private float m_flow;

        private Windows.UI.Color[] m_palette = s_defaultPalette;
        private Windows.UI.Color[] m_previousPalette = s_defaultPalette;
        private float m_paletteChangedAt = float.NegativeInfinity;

        // Palettes are extracted off the lighting thread, then picked up on the next frame
        private SoftwareBitmap m_requestedArtwork;
        private Windows.UI.Color[] m_extractedPalette;

        public AlbumPaletteEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_layout = new LampLayout(lampArray, m_lampIndices);
            m_blobMeters = Math.Max(m_layout.SizeMeters / BlobsAcross, MinBlobSizeMeters);
        }

        protected override void DoCustomEffectUpdate()
        {
            float time = (float)m_clock.Elapsed.TotalSeconds;
            float dt = Math.Clamp(time - m_lastTime, 0, 0.2f);
            m_lastTime = time;

            UpdatePalette(time);

            var analyzer = AudioAnalyzer.Shared;
            float loudness = analyzer.IsCapturing ? VolumeVisualizerEffect.NormalizeLoudness(analyzer.Latest.LoudnessDb) : 0;
            m_level += (loudness - m_level) * (1 - MathF.Exp(-dt / 0.3f));
            m_flow += dt * (0.25f + 0.75f * m_level);

            float brightness = QuietBrightness + (1 - QuietBrightness) * m_level;
            float fade = Math.Clamp((time - m_paletteChangedAt) / CrossfadeSeconds, 0, 1);

            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                var m = m_layout.Meters[i];
                float noise = SmoothNoise.Layered((m.X + 0.5f * m.Z) / m_blobMeters, m.Y / m_blobMeters, m_flow * 0.35f);

                // Position in the palette, wrapping around: the noise spreads about one pass
                // of the palette across the device, and it creeps forward over time.
                float position = noise * 1.6f + m_flow * 0.04f;
                var color = Sample(m_palette, position);
                if (fade < 1)
                {
                    color = Blend(Sample(m_previousPalette, position), color, fade);
                }

                m_lampColors[i] = Windows.UI.Color.FromArgb(0xFF,
                    (byte)(color.R * brightness), (byte)(color.G * brightness), (byte)(color.B * brightness));
            }
        }

        private void UpdatePalette(float time)
        {
            var artwork = m_mainWindow.MediaSession.Artwork;
            if (artwork != m_requestedArtwork)
            {
                m_requestedArtwork = artwork;
                if (artwork == null)
                {
                    SetPalette(s_defaultPalette, time);
                }
                else
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            // All-black or blank artwork has no colors to show, so fall back to the default
                            var palette = ArtworkPalette.Extract(artwork);
                            if (Volatile.Read(ref m_requestedArtwork) == artwork)   // skip it if the track has moved on
                            {
                                Volatile.Write(ref m_extractedPalette, palette.Length > 0 ? palette : s_defaultPalette);
                            }
                        }
                        catch (Exception e)
                        {
                            Debug.WriteLine($"Couldn't read the artwork's colors: {e.Message}");
                        }
                    });
                }
            }

            var extracted = Interlocked.Exchange(ref m_extractedPalette, null);
            if (extracted != null)
            {
                SetPalette(extracted, time);
            }
        }

        private void SetPalette(Windows.UI.Color[] palette, float time)
        {
            if (palette != m_palette)
            {
                m_previousPalette = m_palette;
                m_palette = palette;
                m_paletteChangedAt = time;
            }
        }

        // The palette as a loop. Each color holds for a while, then blends quickly into the next,
        // so blobs stay vivid rather than passing through the muddy mix of two opposite colors.
        private static Windows.UI.Color Sample(Windows.UI.Color[] palette, float position)
        {
            float scaled = (position - MathF.Floor(position)) * palette.Length;
            int index = Math.Min((int)scaled, palette.Length - 1);
            float t = Math.Clamp((scaled - index - 0.3f) / 0.4f, 0, 1);
            return Blend(palette[index], palette[(index + 1) % palette.Length], t * t * (3 - 2 * t));
        }

        private static Windows.UI.Color Blend(Windows.UI.Color from, Windows.UI.Color to, float t) =>
            Windows.UI.Color.FromArgb(0xFF,
                (byte)(from.R + (to.R - from.R) * t),
                (byte)(from.G + (to.G - from.G) * t),
                (byte)(from.B + (to.B - from.B) * t));
    }
}
