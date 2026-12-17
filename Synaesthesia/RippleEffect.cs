using Microsoft.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

namespace Synaesthesia
{
    // Every kick drum sends a ring of light out across the device, timed to reach the far
    // edge about when the next kick is due. Each ring starts at a spot chosen by the note
    // being played, from C at the left to B at the right, in that note's Pitch visualizer
    // color, so the ripples follow the melody as well as the drums. Harder kicks make
    // brighter rings, and on fast songs the rings overlap.
    //
    // Works on any device: rings travel in meters across the lamps' real positions, so on a
    // strip or a headset they run along the lamps, and a single lamp simply pulses.
    class RippleEffect : CustomLightingEffect
    {
        private const float MinTravelSeconds = 0.25f;   // how long a ring takes to reach the far edge, at the fastest...
        private const float MaxTravelSeconds = 1.2f;    // ...and slowest
        private const float MinWidthMeters = 0.025f;    // rings are at least about one key wide...
        private const float WidthShareOfReach = 0.12f;  // ...and wider on bigger devices
        private const float WidthShareOfSpacing = 0.75f;// ...and on devices with widely spaced lamps (a headset), wide enough to light them
        private const float MinReachMeters = 0.01f;     // below this the device is a point, and rings just pulse
        private const float MinBrightness = 0.4f;       // the weakest kick's ring; the hardest is at full brightness
        private const int MaxRings = 8;

        private struct Ring
        {
            public Vector3 Origin;      // meters, as in LampLayout.Meters
            public Windows.UI.Color Color;
            public float Peak;
            public float Born;          // seconds on m_clock
            public float Travel;        // seconds to reach the farthest lamp
            public float Reach;         // meters from the origin to the farthest lamp
            public float Width;         // meters
        }

        private readonly LampLayout m_layout;
        private readonly Stopwatch m_clock = Stopwatch.StartNew();
        private readonly List<Ring> m_rings = new();
        private readonly Random m_random = new();
        private readonly Vector3[] m_light;     // light gathered on each lamp this frame, 0 to 255 per channel
        private readonly float m_lampSpacing;   // typical distance from a lamp to its nearest neighbor, meters
        private DateTime m_lastKick = DateTime.MinValue;

        public RippleEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_layout = new LampLayout(lampArray, m_lampIndices);
            m_light = new Vector3[m_layout.Count];
            m_lampSpacing = TypicalSpacing(m_layout.Meters);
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

            float now = (float)m_clock.Elapsed.TotalSeconds;
            var snapshot = analyzer.Latest;
            if (snapshot.KickTime > m_lastKick)
            {
                bool first = m_lastKick == DateTime.MinValue;
                m_lastKick = snapshot.KickTime;

                // An effect that has just started sees the last kick before it, which may be long gone
                if (!first || DateTime.Now - snapshot.KickTime < TimeSpan.FromSeconds(0.1))
                {
                    AddRing(snapshot, now);
                }
            }

            m_rings.RemoveAll(ring => now - ring.Born >= ring.Travel);

            Array.Clear(m_light);
            foreach (var ring in m_rings)
            {
                float progress = (now - ring.Born) / ring.Travel;
                // Stays bright for most of its travel, then fades, and moves far enough to pass the farthest lamp
                float fade = ring.Peak * (1 - progress * progress);
                float radius = (ring.Reach + ring.Width) * progress;
                var color = new Vector3(ring.Color.R, ring.Color.G, ring.Color.B);

                for (int i = 0; i < m_light.Length; i++)
                {
                    float brightness;
                    if (ring.Reach < MinReachMeters)
                    {
                        brightness = fade * (1 - progress);     // a point device just pulses
                    }
                    else
                    {
                        float offset = (Vector3.Distance(m_layout.Meters[i], ring.Origin) - radius) / ring.Width;
                        brightness = offset > -1 && offset < 1 ? fade * (1 - offset * offset) * (1 - offset * offset) : 0;
                    }

                    m_light[i] += color * brightness;
                }
            }

            for (int i = 0; i < m_light.Length; i++)
            {
                var light = Vector3.Min(m_light[i], new Vector3(255));
                m_lampColors[i] = light == Vector3.Zero
                    ? Colors.Black
                    : Windows.UI.Color.FromArgb(0xFF, (byte)light.X, (byte)light.Y, (byte)light.Z);
            }
        }

        // The median distance from each lamp to its nearest neighbor
        private static float TypicalSpacing(Vector3[] lamps)
        {
            if (lamps.Length < 2)
            {
                return 0;
            }

            var nearest = new float[lamps.Length];
            for (int i = 0; i < lamps.Length; i++)
            {
                nearest[i] = float.MaxValue;
                for (int j = 0; j < lamps.Length; j++)
                {
                    if (i != j)
                    {
                        nearest[i] = Math.Min(nearest[i], Vector3.Distance(lamps[i], lamps[j]));
                    }
                }
            }

            Array.Sort(nearest);
            return nearest[nearest.Length / 2];
        }

        private void AddRing(AudioAnalyzer.Snapshot snapshot, float now)
        {
            // The strongest note picks the spot and color; with no clear note, start mid-device in a random color
            int note = -1;
            float strongest = 0;
            for (int i = 0; i < snapshot.Pitches.Length; i++)
            {
                if (snapshot.Pitches[i] > strongest)
                {
                    strongest = snapshot.Pitches[i];
                    note = i;
                }
            }

            float across = note >= 0 ? (note + 0.5f) / 12 : 0.5f;
            var origin = new Vector3(across * m_layout.WidthMeters, m_layout.HeightMeters / 2, m_layout.DepthMeters / 2);
            var color = note >= 0 ? PitchVisualizerEffect.ColorFor(note) : ColorGradient.FromHue((float)m_random.NextDouble() * 360);

            float reach = 0;
            foreach (var lamp in m_layout.Meters)
            {
                reach = Math.Max(reach, Vector3.Distance(lamp, origin));
            }

            if (m_rings.Count >= MaxRings)
            {
                m_rings.RemoveAt(0);
            }

            m_rings.Add(new Ring
            {
                Origin = origin,
                Color = color,
                Peak = MinBrightness + (1 - MinBrightness) * snapshot.KickStrength,
                Born = now,
                Travel = Math.Clamp(snapshot.KickGapSeconds, MinTravelSeconds, MaxTravelSeconds),
                Reach = reach,
                Width = Math.Max(Math.Max(MinWidthMeters, reach * WidthShareOfReach), m_lampSpacing * WidthShareOfSpacing),
            });
        }
    }
}
