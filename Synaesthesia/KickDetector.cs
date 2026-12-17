using NAudio.Dsp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Synaesthesia
{
    // Spots kick drums (and other sudden bass hits) in a stream of audio, as it arrives.
    //
    // The audio is low-passed to the kick's range, and its level is measured every hop
    // (~21 ms). A kick is a sudden jump in that level above its average over the last
    // ReferenceHops, much bigger than the typical jump of the last couple of seconds, so the
    // threshold adapts to quiet songs, loud songs and busy bass lines. Bass must also be a fair
    // share of the sound, so speech and noise bursts, whose energy is mostly higher up, don't count. Working on short hops of filtered audio, rather than the analyzer's long FFT,
    // keeps the delay to one hop.
    internal sealed class KickDetector
    {
        private const float CutoffHz = 150f;
        private const float GateDb = -55f;              // ignore jumps in bass quieter than this (dBFS)
        private const float MinRiseDb = 6f;             // never count a jump smaller than this as a kick
        private const float ThresholdSpread = 3f;       // ...or one less than this many typical spreads above the typical jump
        private const float MinBassShareDb = -15f;      // bass must be at least this loud relative to the whole sound (about 3%)
        private const float HistorySeconds = 2f;        // how much recent audio sets the threshold
        private const int ReferenceHops = 8;            // a jump is measured from the average of this many earlier hops (~170 ms)...
        private const float MinStepDb = 3f;             // ...and must be at least this big within two hops: kicks hit at once, swells build up
        private const float MinGapSeconds = 0.2f;       // at most 300 kicks a minute, so one kick isn't counted twice
        private const float MaxGapSeconds = 2f;         // gaps longer than this are pauses, not the beat
        private const float DefaultGapSeconds = 0.5f;   // 120 BPM until there are kicks to go on
        private const int GapsRemembered = 8;

        private readonly int m_sampleRate;
        private readonly BiQuadFilter m_lowPass1;
        private readonly BiQuadFilter m_lowPass2;       // two in a row for a steeper cutoff, so hi-hats and vocals stay out
        private double m_squares;
        private double m_allSquares;
        private readonly Queue<double> m_powers = new();     // the ReferenceHops hops before the previous one
        private double m_previousPower;
        private float m_previousLevelDb = AudioAnalyzer.SilenceDb;
        private float m_levelTwoHopsAgoDb = AudioAnalyzer.SilenceDb;
        private readonly Queue<float> m_rises = new();
        private readonly Queue<float> m_gaps = new();
        private double m_seconds;
        private double m_lastKickSeconds = double.NegativeInfinity;

        public KickDetector(int sampleRate)
        {
            m_sampleRate = sampleRate;
            m_lowPass1 = BiQuadFilter.LowPassFilter(sampleRate, CutoffHz, 0.707f);
            m_lowPass2 = BiQuadFilter.LowPassFilter(sampleRate, CutoffHz, 0.707f);
        }

        // How hard the last kick hit, from about 0.3 (just over the threshold) to 1
        public float Strength { get; private set; }

        // The typical gap between recent kicks, in seconds: the length of a beat for steady music
        public float GapSeconds { get; private set; } = DefaultGapSeconds;

        public void AddSample(float sample)
        {
            float bass = m_lowPass2.Transform(m_lowPass1.Transform(sample));
            m_squares += bass * bass;
            m_allSquares += sample * sample;
        }

        // Ends a hop of the given number of samples; true if it held a kick.
        public bool EndHop(int samples)
        {
            double power = m_squares / samples;
            float levelDb = ToDb(power);
            float bassShareDb = levelDb - ToDb(m_allSquares / samples);
            m_squares = 0;
            m_allSquares = 0;
            m_seconds += (double)samples / m_sampleRate;
            int historyHops = (int)(HistorySeconds * m_sampleRate / samples);

            // Against the average power, not the quietest hop: a droning bass that wobbles in and out
            // rises sharply from its quietest moments, but not above its average. The previous hop is
            // left out of the average, and the step spans two hops, because a kick's attack often
            // straddles two hops; otherwise its first half would hide its second.
            float rise = m_powers.Count > 0 ? levelDb - ToDb(m_powers.Average()) : 0;
            float step = levelDb - m_levelTwoHopsAgoDb;
            Remember(m_powers, m_previousPower, ReferenceHops);
            m_previousPower = power;
            m_levelTwoHopsAgoDb = m_previousLevelDb;
            m_previousLevelDb = levelDb;

            // Threshold from the recent jumps, before this one joins them. The median and the median
            // distance from it describe the typical jump; kicks are the exceptions, so frequent kicks
            // don't raise the bar for the next one, as an average would.
            float threshold = MinRiseDb;
            if (m_rises.Count > 0)
            {
                float median = Median(m_rises);
                float spread = Median(m_rises.Select(r => Math.Abs(r - median)));
                threshold = Math.Max(threshold, median + ThresholdSpread * spread);
            }
            Remember(m_rises, Math.Max(rise, 0), historyHops);

            double gap = m_seconds - m_lastKickSeconds;
            if (levelDb < GateDb || bassShareDb < MinBassShareDb || rise < threshold || step < MinStepDb || gap < MinGapSeconds)
            {
                return false;
            }

            if (gap <= MaxGapSeconds)
            {
                Remember(m_gaps, (float)gap, GapsRemembered);
                GapSeconds = Median(m_gaps);
            }

            m_lastKickSeconds = m_seconds;
            Strength = Math.Clamp(0.3f + (rise - threshold) / 15f, 0.3f, 1f);
            return true;
        }

        private static float ToDb(double power) => power > 1e-10 ? (float)(10 * Math.Log10(power)) : AudioAnalyzer.SilenceDb;

        private static float Median(IEnumerable<float> values)
        {
            var sorted = values.Order().ToArray();
            return sorted[sorted.Length / 2];
        }

        private static void Remember<T>(Queue<T> queue, T value, int capacity)
        {
            queue.Enqueue(value);
            while (queue.Count > capacity)
            {
                queue.Dequeue();
            }
        }
    }
}
