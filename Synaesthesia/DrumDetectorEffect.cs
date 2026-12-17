using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;

namespace Synaesthesia
{
    // Lights each part of the drum kit in its own place and color, as DrumDetector hears it:
    //
    //   Kick:   a warm glow rising from the bottom, fading by the time the next kick is due.
    //   Snare:  a white band across the middle that flashes and fades fast.
    //   Hi-hat: a few lamps near the top sparkle briefly in a cool blue.
    //   Crash:  the whole device washes gold, fading slowly.
    //
    // Places are measured on the device's height, so this works on keyboards, cases, mice and
    // anything else with lamps above one another. On a device with no height (a strip lying
    // flat, a headset whose lamps share a spot, a single lamp) the parts share the whole
    // device instead, each in its own color.
    class DrumDetectorEffect : CustomLightingEffect
    {
        private static readonly Vector3 KickColor = new(255, 70, 0);
        private static readonly Vector3 SnareColor = new(255, 235, 210);
        private static readonly Vector3 HiHatColor = new(0, 170, 255);
        private static readonly Vector3 CrashColor = new(255, 190, 30);

        private const float KickFadeShareOfGap = 0.85f; // a kick fades over this much of the typical gap between kicks...
        private const float MinKickFadeSeconds = 0.12f;
        private const float MaxKickFadeSeconds = 0.5f;
        private const float MinKickReach = 0.2f;        // ...its glow reaching this far up the device, and up to...
        private const float MaxKickReach = 0.6f;        // ...this far at the moment it hits
        private const float SnareFadeSeconds = 0.18f;
        private const float SnareCenter = 0.5f;         // the snare's band, as a share of the device's height
        private const float SnareHalfWidth = 0.2f;
        private const float HiHatFadeSeconds = 0.15f;
        private const float HiHatBottom = 0.6f;         // hats sparkle on lamps at least this high up
        private const float HiHatShareOfLamps = 0.15f;  // a full-strength hat lights this share of those lamps
        private const float CrashFadeSeconds = 1.5f;
        private const float CrashBrightness = 0.8f;     // leaves room for the other parts to show through
        private const float MinBrightness = 0.4f;       // the weakest hit's brightness; the hardest is at full brightness
        private static readonly TimeSpan StaleHit = TimeSpan.FromSeconds(0.2);

        private struct Sparkle
        {
            public int Lamp;
            public float Born;
            public float Peak;
        }

        private readonly LampLayout m_layout;
        private readonly bool m_regions;
        private readonly int[] m_hiHatLamps;            // lamps that hats sparkle on
        private readonly Stopwatch m_clock = Stopwatch.StartNew();
        private readonly Random m_random = new();
        private readonly List<Sparkle> m_sparkles = new();
        private readonly Vector3[] m_light;

        private DateTime m_lastKick = DateTime.MinValue;
        private DateTime m_lastSnare = DateTime.MinValue;
        private DateTime m_lastHiHat = DateTime.MinValue;
        private DateTime m_lastCrash = DateTime.MinValue;
        private float m_kickBorn = float.NegativeInfinity;
        private float m_kickPeak;
        private float m_kickFadeSeconds = MinKickFadeSeconds;
        private float m_snareBorn = float.NegativeInfinity;
        private float m_snarePeak;
        private float m_crashBorn = float.NegativeInfinity;
        private float m_crashPeak;

        public DrumDetectorEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_layout = new LampLayout(lampArray, m_lampIndices);
            m_regions = m_layout.HasHeight;
            m_light = new Vector3[m_layout.Count];

            var top = Enumerable.Range(0, m_layout.Count).Where(i => !m_regions || m_layout.Height[i] >= HiHatBottom).ToArray();
            m_hiHatLamps = top.Length > 0 ? top : Enumerable.Range(0, m_layout.Count).ToArray();
        }

        protected override void DoCustomEffectUpdate()
        {
            var analyzer = AudioAnalyzer.Shared;
            if (!analyzer.IsCapturing)
            {
                // Nothing to analyze (no output device, or capture failed)
                Array.Fill(m_lampColors, MainWindow.NoAudioColor);
                return;
            }

            float now = (float)m_clock.Elapsed.TotalSeconds;
            var snapshot = analyzer.Latest;

            if (IsNewHit(snapshot.KickTime, ref m_lastKick))
            {
                m_kickBorn = now;
                m_kickPeak = Peak(snapshot.KickStrength);
                m_kickFadeSeconds = Math.Clamp(snapshot.KickGapSeconds * KickFadeShareOfGap, MinKickFadeSeconds, MaxKickFadeSeconds);
            }
            if (IsNewHit(snapshot.SnareTime, ref m_lastSnare))
            {
                m_snareBorn = now;
                m_snarePeak = Peak(snapshot.SnareStrength);
            }
            if (IsNewHit(snapshot.HiHatTime, ref m_lastHiHat))
            {
                AddSparkles(snapshot.HiHatStrength, now);
            }
            if (IsNewHit(snapshot.CrashTime, ref m_lastCrash))
            {
                m_crashBorn = now;
                m_crashPeak = Peak(snapshot.CrashStrength) * CrashBrightness;
            }

            float kick = Fade(now - m_kickBorn, m_kickFadeSeconds) * m_kickPeak;
            float snare = Fade(now - m_snareBorn, SnareFadeSeconds) * m_snarePeak;
            float crash = Fade(now - m_crashBorn, CrashFadeSeconds) * m_crashPeak;
            float kickReach = MinKickReach + (MaxKickReach - MinKickReach) * kick;

            for (int i = 0; i < m_light.Length; i++)
            {
                float kickHere = kick;
                float snareHere = snare;
                if (m_regions)
                {
                    float height = m_layout.Height[i];
                    kickHere *= Smooth(1 - height / kickReach);
                    snareHere *= Smooth(1 - Math.Abs(height - SnareCenter) / SnareHalfWidth);
                }
                m_light[i] = KickColor * kickHere + SnareColor * snareHere + CrashColor * crash;
            }

            m_sparkles.RemoveAll(sparkle => now - sparkle.Born >= HiHatFadeSeconds);
            foreach (var sparkle in m_sparkles)
            {
                // Sparkles stand out over the rest rather than mixing with it, which would muddy the blue
                float amount = Fade(now - sparkle.Born, HiHatFadeSeconds) * sparkle.Peak;
                m_light[sparkle.Lamp] = Vector3.Lerp(m_light[sparkle.Lamp], HiHatColor, amount);
            }

            for (int i = 0; i < m_light.Length; i++)
            {
                var light = Vector3.Min(m_light[i], new Vector3(255));
                m_lampColors[i] = Windows.UI.Color.FromArgb(0xFF, (byte)light.X, (byte)light.Y, (byte)light.Z);
            }
        }

        // True for a hit not seen before. An effect that has just started sees the last hit
        // before it, which may be long gone, so old hits are passed over.
        private static bool IsNewHit(DateTime time, ref DateTime lastSeen)
        {
            if (time <= lastSeen)
            {
                return false;
            }

            lastSeen = time;
            return DateTime.Now - time < StaleHit;
        }

        // A few lamps near the top, more for harder hats and on devices with more lamps there
        private void AddSparkles(float strength, float now)
        {
            int count = Math.Max(1, (int)Math.Round(m_hiHatLamps.Length * HiHatShareOfLamps * strength));
            float peak = Peak(strength);
            for (int n = 0; n < count; n++)
            {
                int lamp = m_hiHatLamps[m_random.Next(m_hiHatLamps.Length)];
                m_sparkles.Add(new Sparkle { Lamp = lamp, Born = now, Peak = peak });
            }
        }

        private static float Peak(float strength) => MinBrightness + (1 - MinBrightness) * strength;

        // Bright at the hit, easing off quickly then trailing away
        private static float Fade(float age, float seconds)
        {
            float remaining = Math.Clamp(1 - age / seconds, 0, 1);
            return remaining * remaining;
        }

        // 0 below 0, 1 above 1, and a smooth S between
        private static float Smooth(float x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }
}
