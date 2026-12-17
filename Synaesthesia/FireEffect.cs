using Microsoft.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

namespace Synaesthesia
{
    // Flames rising from the bottom of the device. Loudness sets how high they reach, bass
    // makes their base glow hotter, and treble hits (hi-hats, snares) throw off sparks.
    // Quiet music leaves glowing embers.
    //
    // Works on any device: flame tongues and sparks are sized in meters, so a mouse gets a
    // small fire rather than a squashed keyboard one, and a device with no height (a strip,
    // a headset, a single lamp) is treated as the base of the fire, flickering in place.
    class FireEffect : CustomLightingEffect
    {
        // Heat to color: cold to hot
        private static readonly ColorGradient s_heat = new(
            Colors.Black,
            ColorHelper.FromArgb(0xFF, 80, 0, 0),
            ColorHelper.FromArgb(0xFF, 200, 16, 0),
            ColorHelper.FromArgb(0xFF, 255, 80, 0),
            ColorHelper.FromArgb(0xFF, 255, 160, 0),
            ColorHelper.FromArgb(0xFF, 255, 230, 90));

        private const float TongueMeters = 0.04f;           // spacing of flame tongues across the device
        private const float TurbulenceMeters = 0.025f;      // size of the flicker detail
        private const float RiseMetersPerSecond = 0.12f;    // how fast the flicker detail moves up
        private const float FlatDeviceHeight = 0.45f;       // where a device with no height sits in the fire: midway, so it flickers between red and yellow

        private const float LevelAttackSeconds = 0.06f;
        private const float LevelReleaseSeconds = 0.5f;
        private const float BassAttackSeconds = 0.03f;
        private const float BassReleaseSeconds = 0.25f;

        private const float SparkThreshold = 0.08f;         // jump in treble above its recent average that throws sparks
        private const float SparkRadiusMeters = 0.02f;
        private const float SparkLifeSeconds = 0.9f;
        private const float SparkRiseMetersPerSecond = 0.15f;
        private const int MaxSparks = 24;
        private const int LampsForEverySpark = 20;          // devices with fewer lamps get proportionally fewer sparks, so they aren't constantly lit
        private const float FlatSparkLifeSeconds = 0.35f;   // sparks can't rise away on a flat device, so they flash briefly instead

        private struct Spark
        {
            public Vector3 Position;    // meters, as in LampLayout.Meters (Y is up)
            public float Sway;          // sideways drift, meters per second
            public float Age;           // seconds
            public float Life;          // seconds
        }

        private readonly LampLayout m_layout;
        private readonly float[] m_height;
        private readonly Stopwatch m_clock = Stopwatch.StartNew();
        private readonly List<Spark> m_sparks = new();
        private readonly Random m_random = new();
        private float m_lastTime;
        private float m_level;
        private float m_bass;
        private float m_trebleAverage;

        public FireEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_layout = new LampLayout(lampArray, m_lampIndices);
            m_height = new float[m_layout.Count];
            for (int i = 0; i < m_height.Length; i++)
            {
                m_height[i] = m_layout.HasHeight ? m_layout.Height[i] : FlatDeviceHeight;
            }
        }

        protected override void DoCustomEffectUpdate()
        {
            float time = (float)m_clock.Elapsed.TotalSeconds;
            float dt = Math.Clamp(time - m_lastTime, 0, 0.2f);
            m_lastTime = time;

            // With no capture (no output device), burn down to embers as if it were silent
            var analyzer = AudioAnalyzer.Shared;
            var snapshot = analyzer.IsCapturing ? analyzer.Latest : null;
            float loudness = snapshot != null ? VolumeVisualizerEffect.NormalizeLoudness(snapshot.LoudnessDb) : 0;
            float bass = snapshot != null ? (snapshot.Bands[0] + snapshot.Bands[1]) / 2 : 0;
            float treble = snapshot != null ? (snapshot.Bands[6] + snapshot.Bands[7]) / 2 : 0;

            m_level = Follow(m_level, loudness, dt, LevelAttackSeconds, LevelReleaseSeconds);
            m_bass = Follow(m_bass, bass, dt, BassAttackSeconds, BassReleaseSeconds);
            float trebleJump = treble - m_trebleAverage;
            m_trebleAverage = Follow(m_trebleAverage, treble, dt, 0.3f, 0.3f);

            float flameHeight = 0.1f + 0.9f * m_level;
            UpdateSparks(dt, trebleJump, flameHeight);

            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                var m = m_layout.Meters[i];
                float height = m_height[i];
                float across = m.X + m.Z;   // lamps that differ only in depth still get their own tongues

                // Each tongue of flame reaches its own, wavering height
                float tongue = SmoothNoise.Layered(across / TongueMeters, time * 0.9f, 0);
                float top = flameHeight * (0.55f + 0.9f * tongue);
                float turbulence = SmoothNoise.Layered(across / TurbulenceMeters, (m.Y - time * RiseMetersPerSecond) / TurbulenceMeters, time * 0.8f + 50);

                // Hottest at the base, fading out toward the tongue's tip, with flicker. Quiet
                // flames burn cooler as well as lower.
                float heat = top > 0 ? Math.Clamp(1 - height / top, 0, 1) : 0;
                heat *= (0.7f + 0.6f * turbulence) * (0.3f + 0.7f * m_level);
                heat += 0.35f * m_bass * (1 - height);

                // Embers keep the bottom glowing when it's quiet
                float ember = (0.08f + 0.17f * turbulence) * (1 - 0.7f * height);
                heat = Math.Clamp(Math.Max(heat, ember), 0, 1);

                // Sparks burn white-hot
                float spark = SparkBrightness(m);
                heat += (1 - heat) * spark;

                m_lampColors[i] = s_heat.At(heat);
            }
        }

        private void UpdateSparks(float dt, float trebleJump, float flameHeight)
        {
            float rise = m_layout.HasHeight ? SparkRiseMetersPerSecond : 0;   // on a flat device, sparks just flash and fade
            for (int s = m_sparks.Count - 1; s >= 0; s--)
            {
                var spark = m_sparks[s];
                spark.Age += dt;
                spark.Position += new Vector3(spark.Sway * dt, rise * dt, 0);
                if (spark.Age >= spark.Life)
                {
                    m_sparks.RemoveAt(s);
                }
                else
                {
                    m_sparks[s] = spark;
                }
            }

            float sparkChance = Math.Min(1f, m_lampIndices.Length / (float)LampsForEverySpark);
            if (trebleJump > SparkThreshold && m_lampIndices.Length > 0 && m_random.NextDouble() < sparkChance)
            {
                int count = Math.Min(1 + (int)(trebleJump * 10), 3);
                for (int n = 0; n < count && m_sparks.Count < MaxSparks; n++)
                {
                    // Start above a random lamp, at the top of the flames
                    var lamp = m_layout.Meters[m_random.Next(m_lampIndices.Length)];
                    m_sparks.Add(new Spark
                    {
                        Position = new Vector3(lamp.X, flameHeight * m_layout.HeightMeters, lamp.Z),
                        Sway = (float)(m_random.NextDouble() - 0.5) * 0.06f,
                        Life = m_layout.HasHeight ? SparkLifeSeconds : FlatSparkLifeSeconds,
                    });
                }
            }
        }

        // How brightly the nearest sparks light a lamp, 0 to 1
        private float SparkBrightness(Vector3 lamp)
        {
            float brightest = 0;
            foreach (var spark in m_sparks)
            {
                float distance = Vector3.Distance(lamp, spark.Position) / SparkRadiusMeters;
                if (distance < 1)
                {
                    float brightness = (1 - distance * distance) * (1 - spark.Age / spark.Life);
                    brightest = Math.Max(brightest, brightness);
                }
            }

            return brightest;
        }

        // Moves value toward target, quickly when rising and slowly when falling
        private static float Follow(float value, float target, float dt, float attackSeconds, float releaseSeconds)
        {
            float seconds = target > value ? attackSeconds : releaseSeconds;
            return value + (target - value) * (1 - MathF.Exp(-dt / seconds));
        }
    }
}
