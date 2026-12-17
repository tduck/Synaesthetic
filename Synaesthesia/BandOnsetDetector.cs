using NAudio.Dsp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Synaesthesia
{
    // Spots sudden jumps in the level of one frequency band in a stream of audio, as it arrives:
    // the attacks of drums, each in its own range.
    //
    // The audio is filtered to the band, and its level is measured every hop (~21 ms). An onset
    // is a sudden jump in that level above its average over the last ReferenceHops, much bigger
    // than the typical jump of the last couple of seconds, so the threshold adapts to quiet
    // songs, loud songs and busy parts. The band must also be a fair share of the sound, so a
    // burst of sound mostly in other bands doesn't count. Working on short hops of filtered
    // audio, rather than the analyzer's long FFT, keeps the delay to one hop.
    internal sealed class BandOnsetDetector
    {
        public sealed class Settings
        {
            public float LowCutHz { get; init; }                // remove sound below this; 0 for none
            public float HighCutHz { get; init; }               // remove sound above this; 0 for none
            public float GateDb { get; init; } = -55f;          // ignore jumps quieter than this (dBFS)
            public float MinRiseDb { get; init; } = 6f;         // never count a jump smaller than this
            public float ThresholdSpread { get; init; } = 3f;   // ...or one less than this many typical spreads above the typical jump
            public float MinShareDb { get; init; } = -15f;      // the band must be at least this loud relative to the whole sound
            public int ReferenceHops { get; init; } = 8;        // a jump is measured from the average of this many earlier hops...
            public float MinStepDb { get; init; } = 3f;         // ...and must be at least this big within two hops: hits are sudden, swells build up
            public float MinGapSeconds { get; init; } = 0.2f;   // so one hit isn't counted twice
        }

        private const float HistorySeconds = 2f;        // how much recent audio sets the threshold
        private const float MaxGapSeconds = 2f;         // gaps longer than this are pauses, not the beat
        private const float DefaultGapSeconds = 0.5f;   // 120 BPM until there are onsets to go on
        private const int GapsRemembered = 8;

        private readonly Settings m_settings;
        private readonly int m_sampleRate;
        private readonly BiQuadFilter[] m_filters;      // in pairs, for steeper cutoffs
        private double m_squares;
        private double m_allSquares;
        private readonly Queue<double> m_powers = new();     // the ReferenceHops hops before the previous one
        private double m_previousPower;
        private float m_previousLevelDb = AudioAnalyzer.SilenceDb;
        private float m_levelTwoHopsAgoDb = AudioAnalyzer.SilenceDb;
        private readonly Queue<float> m_rises = new();
        private readonly Queue<float> m_gaps = new();
        private double m_seconds;
        private double m_lastOnsetSeconds = double.NegativeInfinity;

        public BandOnsetDetector(int sampleRate, Settings settings)
        {
            m_sampleRate = sampleRate;
            m_settings = settings;

            var filters = new List<BiQuadFilter>();
            for (int i = 0; i < 2; i++)
            {
                if (settings.LowCutHz > 0)
                {
                    filters.Add(BiQuadFilter.HighPassFilter(sampleRate, settings.LowCutHz, 0.707f));
                }
                if (settings.HighCutHz > 0)
                {
                    filters.Add(BiQuadFilter.LowPassFilter(sampleRate, settings.HighCutHz, 0.707f));
                }
            }
            m_filters = filters.ToArray();
        }

        // The band's level over the last hop, in dBFS
        public float LevelDb { get; private set; } = AudioAnalyzer.SilenceDb;

        // How far the last hop rose above the average of the hops before it, and above the level two hops before, in dB
        public float RiseDb { get; private set; }
        public float StepDb { get; private set; }

        // How much power the band gained over the last hop, above the average of the hops before it,
        // in dBFS. Unlike the rise, this compares across bands: a band that was nearly silent rises
        // a long way from very little.
        public float GainedDb { get; private set; } = AudioAnalyzer.SilenceDb;

        // The band's level relative to the whole sound over the last hop, in dB
        public float ShareDb { get; private set; } = AudioAnalyzer.SilenceDb;

        // How hard the last onset hit, from about 0.3 (just over the threshold) to 1
        public float Strength { get; private set; }

        // The typical gap between recent onsets, in seconds: the length of a beat for a steady kick drum
        public float GapSeconds { get; private set; } = DefaultGapSeconds;

        public void AddSample(float sample)
        {
            float filtered = sample;
            foreach (var filter in m_filters)
            {
                filtered = filter.Transform(filtered);
            }
            m_squares += filtered * filtered;
            m_allSquares += sample * sample;
        }

        // Ends a hop of the given number of samples; true if it held an onset.
        public bool EndHop(int samples)
        {
            double power = m_squares / samples;
            float levelDb = ToDb(power);
            ShareDb = levelDb - ToDb(m_allSquares / samples);
            LevelDb = levelDb;
            m_squares = 0;
            m_allSquares = 0;
            m_seconds += (double)samples / m_sampleRate;
            int historyHops = (int)(HistorySeconds * m_sampleRate / samples);

            // Against the average power, not the quietest hop: a droning bass that wobbles in and out
            // rises sharply from its quietest moments, but not above its average. The previous hop is
            // left out of the average, and the step spans two hops, because an attack often
            // straddles two hops; otherwise its first half would hide its second.
            double averagePower = m_powers.Count > 0 ? m_powers.Average() : 0;
            float rise = m_powers.Count > 0 ? levelDb - ToDb(averagePower) : 0;
            GainedDb = ToDb(power - averagePower);
            float step = levelDb - m_levelTwoHopsAgoDb;
            RiseDb = rise;
            StepDb = step;
            Remember(m_powers, m_previousPower, m_settings.ReferenceHops);
            m_previousPower = power;
            m_levelTwoHopsAgoDb = m_previousLevelDb;
            m_previousLevelDb = levelDb;

            // Threshold from the recent jumps, before this one joins them. The median and the median
            // distance from it describe the typical jump; hits are the exceptions, so frequent hits
            // don't raise the bar for the next one, as an average would.
            float threshold = m_settings.MinRiseDb;
            if (m_rises.Count > 0)
            {
                float median = Median(m_rises);
                float spread = Median(m_rises.Select(r => Math.Abs(r - median)));
                threshold = Math.Max(threshold, median + m_settings.ThresholdSpread * spread);
            }
            Remember(m_rises, Math.Max(rise, 0), historyHops);

            double gap = m_seconds - m_lastOnsetSeconds;
            if (levelDb < m_settings.GateDb || ShareDb < m_settings.MinShareDb || rise < threshold
                || step < m_settings.MinStepDb || gap < m_settings.MinGapSeconds)
            {
                return false;
            }

            if (gap <= MaxGapSeconds)
            {
                Remember(m_gaps, (float)gap, GapsRemembered);
                GapSeconds = Median(m_gaps);
            }

            m_lastOnsetSeconds = m_seconds;
            Strength = Math.Clamp(0.3f + (rise - threshold) / 15f, 0.3f, 1f);
            return true;
        }

        private static float ToDb(double power) => power > 1e-10 ? (float)(10 * Math.Log10(power)) : AudioAnalyzer.SilenceDb;

        internal static float Median(IEnumerable<float> values)
        {
            var sorted = values.Order().ToArray();
            return sorted[sorted.Length / 2];
        }

        internal static void Remember<T>(Queue<T> queue, T value, int capacity)
        {
            queue.Enqueue(value);
            while (queue.Count > capacity)
            {
                queue.Dequeue();
            }
        }
    }
}
