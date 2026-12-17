using System;

namespace Synaesthesia
{
    // Flashes the whole device on every kick drum, in a new vivid color each time. Harder
    // hits flash brighter, and each flash fades out just before the next kick is due, so the
    // lights breathe with the beat whatever its tempo. Between kicks, and in music with no
    // kick at all, the device stays dark.
    class FlashEffect : CustomLightingEffect
    {
        private const float FadeShareOfGap = 0.85f;     // fade over this much of the typical gap between kicks
        private const float MinFadeSeconds = 0.12f;
        private const float MaxFadeSeconds = 0.6f;
        private const float MinBrightness = 0.4f;       // the weakest kick's flash; the hardest flashes at full brightness
        private const float MinHueStep = 60f;           // each color differs from the last by at least this much hue

        private readonly Random m_random = new();
        private DateTime m_lastKick = DateTime.MinValue;
        private float m_hue;
        private Windows.UI.Color m_color;
        private float m_peak;
        private float m_fadeSeconds = MinFadeSeconds;

        public FlashEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_hue = (float)(m_random.NextDouble() * 360);
        }

        protected override void DoCustomEffectUpdate()
        {
            var analyzer = AudioAnalyzer.Shared;
            if (!analyzer.IsCapturing)
            {
                // Nothing to analyze (no output device, or capture failed)
                Array.Fill(m_lampColors, MainWindow.SpotifyGreenColor);
                return;
            }

            var snapshot = analyzer.Latest;
            if (snapshot.KickTime > m_lastKick)
            {
                m_lastKick = snapshot.KickTime;
                m_hue = (m_hue + MinHueStep + (float)m_random.NextDouble() * (360 - 2 * MinHueStep)) % 360;
                m_color = ColorGradient.FromHue(m_hue);
                m_peak = MinBrightness + (1 - MinBrightness) * snapshot.KickStrength;
                m_fadeSeconds = Math.Clamp(snapshot.KickGapSeconds * FadeShareOfGap, MinFadeSeconds, MaxFadeSeconds);
            }

            // Bright at the kick, easing off quickly then trailing away
            float age = (float)(DateTime.Now - m_lastKick).TotalSeconds;
            float remaining = Math.Clamp(1 - age / m_fadeSeconds, 0, 1);
            float brightness = m_peak * remaining * remaining;

            var color = Windows.UI.Color.FromArgb(0xFF,
                (byte)(m_color.R * brightness), (byte)(m_color.G * brightness), (byte)(m_color.B * brightness));
            Array.Fill(m_lampColors, color);
        }

    }
}
