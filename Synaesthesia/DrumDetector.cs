using System;
using System.Collections.Generic;

namespace Synaesthesia
{
    // Spots the main parts of a drum kit in a stream of audio, as it arrives: kick, snare,
    // hi-hat and crash cymbal. Each band is watched by a BandOnsetDetector, and the bands'
    // jumps are combined by what each drum sounds like:
    //
    //   Kick:   a jump in the bass (below 150 Hz) that gains more power than the band above it.
    //   Snare:  a jump in the rattle of its wires (2-6 kHz) together with a jump in the body
    //           of the drum (150-400 Hz) that gains more power than the bass, within a hop of
    //           each other. The rattle must not be much quieter than the cymbal band above it,
    //           so a hi-hat with a kick isn't a snare.
    //   Hi-hat: a jump above 7 kHz that isn't part of a snare.
    //   Crash:  a jump above 7 kHz that's still ringing CrashCheckHops later (~250 ms), well
    //           above the band's usual level. Hats die away within a few hops, and a ride rings
    //           all the time, so its usual level is already high. A crash takes that long to tell
    //           apart, so it is reported late.
    //
    // A snare or hi-hat is only reported once it starts dying away, a hop or two after it hits:
    // drums fall away at once, while syllables of speech and swells keep rising.
    //
    // Toms are left out: they overlap the kick and snare bands too much to tell apart this way.
    internal sealed class DrumDetector
    {
        private const long Never = -1_000_000;          // a hop long before any other, safe to subtract from
        private const float BodyRiseDb = 4f;            // a snare's body must rise at least this far above its recent average...
        private const float BodyStepDb = 3f;            // ...and this far within two hops
        private const float MinRattleOverHighDb = -10f; // a snare's rattle is at least this loud relative to the band above it
        private const float MinBodyShareDb = -16f;      // a snare's body is a fair share of the whole sound
        private const float BandLeakDb = 3f;            // a kick gains at least about as much power as the snare body's band, and a snare's body as much as the bass
        private const int CrashCheckHops = 12;          // a crash is still ringing this many hops after it hit (~250 ms)...
        private const float CrashHoldDb = 12f;          // ...never having fallen more than this below its attack...
        private const float CrashOverUsualDb = 6f;      // ...and this far above the band's usual level
        private const int UsualLevelHops = 94;          // the usual level is the median over this many hops (~2 s)

        // A hit waiting to be confirmed: it must fall clearly below its peak level, after rising for at most one more hop
        private sealed class Pending
        {
            private const int MaxRisingHops = 1;
            private const float MinFallDb = 1f;         // falling less than this could be chance: noisy sound jitters from hop to hop

            public long Hop = Never;                     // when it hit, or Never if nothing is waiting
            public float Strength;
            private float m_peakDb;
            private int m_risingHops;

            public bool IsWaiting => Hop != Never;

            public void Start(long hop, float levelDb, float strength)
            {
                Hop = hop;
                Strength = strength;
                m_peakDb = levelDb;
                m_risingHops = 0;
            }

            // Follows the hit's level; true once it is dying away. Gives up on one that keeps rising.
            public bool Confirm(float levelDb)
            {
                if (levelDb <= m_peakDb - MinFallDb)
                {
                    Hop = Never;
                    return true;
                }

                m_peakDb = Math.Max(m_peakDb, levelDb);
                if (++m_risingHops > MaxRisingHops)
                {
                    Hop = Never;
                }
                return false;
            }
        }

        private readonly BandOnsetDetector m_kick;
        private readonly BandOnsetDetector m_body;
        private readonly BandOnsetDetector m_rattle;
        private readonly BandOnsetDetector m_high;

        private long m_hop;
        private long m_rattleHop = Never;       // the last hop with a snare-like jump in each band
        private long m_bodyHop = Never;
        private long m_lastSnareHop = Never;    // the last hop a snare was found in, confirmed or not
        private readonly Pending m_snare = new();
        private readonly Pending m_hat = new();
        private long m_crashCandidateHop = Never;
        private float m_crashAttackDb;
        private float m_crashLowestDb;
        private float m_crashStrength;
        private readonly Queue<float> m_highLevels = new();

        public DrumDetector(int sampleRate)
        {
            m_kick = new BandOnsetDetector(sampleRate, new BandOnsetDetector.Settings { HighCutHz = 150f });
            m_body = new BandOnsetDetector(sampleRate, new BandOnsetDetector.Settings
            {
                LowCutHz = 150f, HighCutHz = 400f, GateDb = -60f, MinShareDb = -30f, MinGapSeconds = 0.1f,
            });
            m_rattle = new BandOnsetDetector(sampleRate, new BandOnsetDetector.Settings
            {
                LowCutHz = 2000f, HighCutHz = 6000f, GateDb = -65f, MinShareDb = -30f, MinGapSeconds = 0.1f,
            });

            // Hats can come every few hops, so the high band is judged against a shorter past and a lower bar
            m_high = new BandOnsetDetector(sampleRate, new BandOnsetDetector.Settings
            {
                LowCutHz = 7000f, GateDb = -70f, MinShareDb = -35f, MinGapSeconds = 0.07f, ReferenceHops = 4, ThresholdSpread = 2f,
            });
        }

        // What the last hop held. Each strength runs from about 0.3 to 1.
        public bool Kick { get; private set; }
        public bool Snare { get; private set; }
        public bool HiHat { get; private set; }
        public bool Crash { get; private set; }
        public float KickStrength => m_kick.Strength;
        public float SnareStrength { get; private set; }
        public float HiHatStrength { get; private set; }
        public float CrashStrength { get; private set; }

        // The typical gap between recent kicks, in seconds: the length of a beat for steady music
        public float KickGapSeconds => m_kick.GapSeconds;

        public void AddSample(float sample)
        {
            m_kick.AddSample(sample);
            m_body.AddSample(sample);
            m_rattle.AddSample(sample);
            m_high.AddSample(sample);
        }

        // Ends a hop of the given number of samples, setting what it held.
        public void EndHop(int samples)
        {
            m_hop++;
            bool kick = m_kick.EndHop(samples);
            bool rattle = m_rattle.EndHop(samples);
            m_body.EndHop(samples);
            bool high = m_high.EndHop(samples);

            // A snare's body leaks into the bass and a kick's attack into the body's band, so the
            // band that gained more power says which drum it was
            Kick = kick && m_kick.GainedDb >= m_body.GainedDb - BandLeakDb;

            UpdateSnare(rattle);
            UpdateHiHat(high);
            UpdateCrash(high);
        }

        private void UpdateSnare(bool rattle)
        {
            Snare = m_snare.IsWaiting && m_snare.Confirm(m_body.LevelDb);
            if (Snare)
            {
                SnareStrength = m_snare.Strength;
            }

            if (rattle && m_rattle.LevelDb - m_high.LevelDb >= MinRattleOverHighDb)
            {
                m_rattleHop = m_hop;
            }
            if (m_body.RiseDb >= BodyRiseDb && m_body.StepDb >= BodyStepDb && m_body.ShareDb >= MinBodyShareDb
                && m_body.GainedDb >= m_kick.GainedDb - BandLeakDb)
            {
                m_bodyHop = m_hop;
            }
            if (m_hop - m_rattleHop <= 1 && m_hop - m_bodyHop <= 1 && m_lastSnareHop < m_rattleHop)
            {
                m_lastSnareHop = m_hop;
                m_snare.Start(m_hop, m_body.LevelDb, m_rattle.Strength);
            }
        }

        private void UpdateHiHat(bool high)
        {
            // Not if it may have been part of a snare
            long hatHop = m_hat.Hop;
            HiHat = m_hat.IsWaiting && m_hat.Confirm(m_high.LevelDb) && Math.Abs(m_lastSnareHop - hatHop) > 1;
            if (HiHat)
            {
                HiHatStrength = m_hat.Strength;
            }

            if (high)
            {
                m_hat.Start(m_hop, m_high.LevelDb, m_high.Strength);
            }
        }

        private void UpdateCrash(bool high)
        {
            Crash = false;
            if (m_crashCandidateHop != Never)
            {
                m_crashLowestDb = Math.Min(m_crashLowestDb, m_high.LevelDb);
                if (m_hop - m_crashCandidateHop >= CrashCheckHops)
                {
                    float usualDb = BandOnsetDetector.Median(m_highLevels);
                    Crash = m_crashLowestDb >= m_crashAttackDb - CrashHoldDb && m_high.LevelDb >= usualDb + CrashOverUsualDb;
                    CrashStrength = m_crashStrength;
                    m_crashCandidateHop = Never;
                }
            }

            if (high && m_crashCandidateHop == Never)
            {
                m_crashCandidateHop = m_hop;
                m_crashAttackDb = m_high.LevelDb;
                m_crashLowestDb = m_high.LevelDb;
                m_crashStrength = m_high.Strength;
            }
            BandOnsetDetector.Remember(m_highLevels, m_high.LevelDb, UsualLevelHops);
        }
    }
}
