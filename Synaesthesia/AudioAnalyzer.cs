using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Synaesthesia
{
    // Analyzes whatever the default output device is playing, for the audio-reactive effects.
    internal sealed class AudioAnalyzer : IDisposable
    {
        // An immutable result, so effects can read it from any thread.
        public sealed class Snapshot
        {
            // Strength of each pitch class C..B, scaled so the strongest is 1. All zero when the
            // audio is too quiet to judge.
            public float[] Pitches { get; init; } = new float[12];

            // Level in dBFS, with fast attack and slower release: roughly -60 (quiet) to 0 (full scale).
            public float LoudnessDb { get; init; } = SilenceDb;

            // The same for the front left and right channels on their own (both equal on a mono device).
            public float LeftLoudnessDb { get; init; } = SilenceDb;
            public float RightLoudnessDb { get; init; } = SilenceDb;

            // Level of each frequency band, bass first, from 0 (BandFloorDb or quieter) to
            // 1 (BandCeilingDb or louder). Bands are log-spaced from MinBandHz to MaxBandHz.
            public float[] Bands { get; init; } = new float[BandCount];

            // When the last kick drum (or other sudden bass hit) was heard, how hard it hit (about 0.3
            // to 1), and the typical gap between recent kicks in seconds. Effects watch for KickTime
            // moving on; it is DateTime.MinValue in silence and before any kick.
            public DateTime KickTime { get; init; } = DateTime.MinValue;
            public float KickStrength { get; init; }
            public float KickGapSeconds { get; init; } = 0.5f;

            // The same for the other parts of the drum kit (see DrumDetector). A snare or hi-hat is
            // reported a hop or two after it hits, and a crash about a quarter of a second after.
            public DateTime SnareTime { get; init; } = DateTime.MinValue;
            public float SnareStrength { get; init; }
            public DateTime HiHatTime { get; init; } = DateTime.MinValue;
            public float HiHatStrength { get; init; }
            public DateTime CrashTime { get; init; } = DateTime.MinValue;
            public float CrashStrength { get; init; }

            public DateTime Time { get; init; } = DateTime.MinValue;
        }

        public const float SilenceDb = -100f;

        public const int BandCount = 8;
        private const float MinBandHz = 40f;
        private const float MaxBandHz = 16000f;
        private const float BandFloorDb = -70f;
        private const float BandCeilingDb = -20f;

        private static readonly Lazy<AudioAnalyzer> s_shared = new(() =>
        {
            var analyzer = new AudioAnalyzer();
            analyzer.Start();
            return analyzer;
        });

        // One analyzer for the whole app, started the first time an effect asks for it.
        public static AudioAnalyzer Shared => s_shared.Value;

        // Stops the shared analyzer, if anything ever started it.
        public static void Shutdown()
        {
            if (s_shared.IsValueCreated)
            {
                s_shared.Value.Dispose();
            }
        }

        private const int FftExponent = 13;                 // 8192 points: ~6 Hz resolution at 48 kHz, fine enough to tell bass notes apart
        private const int FftSize = 1 << FftExponent;
        private const int HopSize = 1024;                   // analyze every ~21 ms at 48 kHz, quicker than the 33 ms effect frame
        private const float MinPitchHz = 80f;
        private const float MaxPitchHz = 5000f;
        private const float PitchGateDb = -50f;             // below this, report no pitches instead of amplifying noise
        private const float LoudnessReleaseDbPerSecond = 40f;
        private const float PitchSmoothing = 0.5f;          // weight of the previous chroma; damps flicker between hops

        private readonly object m_lock = new();
        private readonly float[] m_ring = new float[FftSize];
        private readonly Complex[] m_fftBuffer = new Complex[FftSize];
        private readonly float[] m_window = new float[FftSize];
        private readonly float[] m_chroma = new float[12];
        private readonly float[] m_smoothedChroma = new float[12];
        private int[] m_binPitchClass = Array.Empty<int>();  // pitch class of each FFT bin, or -1 if out of range
        private int[] m_binBand = Array.Empty<int>();        // EQ band of each FFT bin, or -1 if out of range
        private readonly float[] m_bandPower = new float[BandCount];
        private readonly float[] m_bandDb = new float[BandCount];
        private float m_windowPower;                         // mean square of the window, to undo its effect on band levels
        private int m_ringPosition;
        private int m_samplesSinceAnalysis;
        private int m_sampleRate;
        private float m_loudnessDb = SilenceDb;
        private float m_leftDb = SilenceDb;
        private float m_rightDb = SilenceDb;
        private double m_leftSquares;                        // sums of squares since the last analysis
        private double m_rightSquares;
        private DrumDetector m_drums = new(48000);          // replaced with one for the real sample rate when capture starts
        private DateTime m_kickTime = DateTime.MinValue;
        private DateTime m_snareTime = DateTime.MinValue;
        private DateTime m_hiHatTime = DateTime.MinValue;
        private DateTime m_crashTime = DateTime.MinValue;

        private MMDeviceEnumerator m_enumerator;
        private MMDeviceNotificationClient m_deviceNotifications;
        private WasapiRecorder m_capture;
        private int m_restartPending;
        private bool m_disposed;

        private volatile Snapshot m_latest = new();

        private static readonly TimeSpan StaleAfter = TimeSpan.FromMilliseconds(150);
        private static readonly Snapshot s_silence = new();

        // The latest analysis, or silence if none has arrived lately. Loopback capture
        // delivers no data at all while nothing is playing, so an old result means quiet.
        public Snapshot Latest
        {
            get
            {
                var latest = m_latest;
                return DateTime.Now - latest.Time > StaleAfter ? s_silence : latest;
            }
        }

        // True while audio is being captured. Effects show a fallback when it is false.
        public bool IsCapturing { get; private set; }

        private AudioAnalyzer()
        {
            double windowSquares = 0;
            for (int i = 0; i < FftSize; i++)
            {
                m_window[i] = (float)FastFourierTransform.HannWindow(i, FftSize);
                windowSquares += m_window[i] * m_window[i];
            }
            m_windowPower = (float)(windowSquares / FftSize);
        }

        private void Start()
        {
            try
            {
                m_enumerator = new MMDeviceEnumerator();
                m_deviceNotifications = m_enumerator.CreateNotificationClient(useSynchronizationContext: false);
                m_deviceNotifications.DefaultDeviceChanged += OnDefaultDeviceChanged;
            }
            catch (Exception e)
            {
                Debug.WriteLine($"AudioAnalyzer: couldn't watch for device changes: {e.Message}");
            }

            StartCapture();
        }

        private void StartCapture()
        {
            WasapiRecorder previous;
            lock (m_lock)
            {
                previous = DetachCaptureLocked();
            }

            // Outside the lock: disposing waits for the capture thread, which takes the lock.
            DisposeCapture(previous);

            lock (m_lock)
            {
                if (m_disposed || m_capture != null)
                {
                    return;
                }

                WasapiRecorder capture = null;
                try
                {
                    // Loopback of the default render device: whatever the speakers are playing
                    capture = new WasapiRecorderBuilder()
                        .WithLoopbackCapture()
                        .WithSharedMode()
                        .Build();
                    var format = capture.WaveFormat;
                    // Shared-mode loopback is 32-bit float in practice; 16-bit PCM is handled just in case.
                    bool isFloat = format.BitsPerSample == 32 && (format.Encoding == WaveFormatEncoding.IeeeFloat || format.Encoding == WaveFormatEncoding.Extensible);
                    bool isPcm16 = format.BitsPerSample == 16 && (format.Encoding == WaveFormatEncoding.Pcm || format.Encoding == WaveFormatEncoding.Extensible);
                    if (!isFloat && !isPcm16)
                    {
                        Debug.WriteLine($"AudioAnalyzer: unsupported capture format {format}");
                        capture.Dispose();
                        return;
                    }

                    ResetAnalysisLocked(format.SampleRate);
                    // The data callback carries no sender, so each recorder's handler names its recorder,
                    // letting a late callback from a replaced recorder be ignored.
                    var recorder = capture;
                    capture.DataAvailable += (buffer, flags, _, _) => OnDataAvailable(recorder, buffer, flags);
                    capture.RecordingStopped += OnRecordingStopped;
                    m_capture = capture;
                    capture.StartRecording();
                    IsCapturing = true;
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"AudioAnalyzer: couldn't start loopback capture: {e.Message}");
                    m_capture = null;
                    IsCapturing = false;
                    capture?.Dispose();
                }
            }
        }

        // Unhooks the current capture and returns it, for DisposeCapture to finish once the lock is released.
        private WasapiRecorder DetachCaptureLocked()
        {
            IsCapturing = false;
            var capture = m_capture;
            m_capture = null;
            if (capture != null)
            {
                // Its data handler stays attached but is ignored now that m_capture has moved on.
                capture.RecordingStopped -= OnRecordingStopped;
            }

            m_latest = new Snapshot { Time = DateTime.Now };
            return capture;
        }

        private static void DisposeCapture(WasapiRecorder capture)
        {
            if (capture == null)
            {
                return;
            }

            try
            {
                capture.StopRecording();
                capture.Dispose();
            }
            catch (Exception e)
            {
                Debug.WriteLine($"AudioAnalyzer: error stopping capture: {e.Message}");
            }
        }

        private void ResetAnalysisLocked(int sampleRate)
        {
            m_sampleRate = sampleRate;
            Array.Clear(m_ring);
            Array.Clear(m_smoothedChroma);
            m_ringPosition = 0;
            m_samplesSinceAnalysis = 0;
            m_loudnessDb = SilenceDb;
            m_leftDb = SilenceDb;
            m_rightDb = SilenceDb;
            m_leftSquares = 0;
            m_rightSquares = 0;
            Array.Fill(m_bandDb, SilenceDb);
            m_drums = new DrumDetector(sampleRate);

            // Map each FFT bin to its EQ band: band b covers MinBandHz * r^b to MinBandHz * r^(b+1),
            // where r is chosen so the last band ends at MaxBandHz.
            float bandsPerOctave = BandCount / MathF.Log2(MaxBandHz / MinBandHz);
            m_binBand = new int[FftSize / 2];
            for (int bin = 0; bin < m_binBand.Length; bin++)
            {
                float frequency = (float)bin * sampleRate / FftSize;
                m_binBand[bin] = frequency >= MinBandHz && frequency < MaxBandHz
                    ? Math.Min((int)(MathF.Log2(frequency / MinBandHz) * bandsPerOctave), BandCount - 1)
                    : -1;
            }

            // Map each FFT bin to the pitch class (C = 0) of the nearest equal-tempered note.
            m_binPitchClass = new int[FftSize / 2];
            for (int bin = 0; bin < m_binPitchClass.Length; bin++)
            {
                float frequency = (float)bin * sampleRate / FftSize;
                if (frequency < MinPitchHz || frequency > MaxPitchHz)
                {
                    m_binPitchClass[bin] = -1;
                    continue;
                }

                int midiNote = (int)MathF.Round(69f + 12f * MathF.Log2(frequency / 440f));
                m_binPitchClass[bin] = ((midiNote % 12) + 12) % 12;
            }
        }

        // Restart after the device goes away or the default device changes, debounced
        // because Windows sends several notifications for one change.
        private void ScheduleRestart()
        {
            if (m_disposed || Interlocked.Exchange(ref m_restartPending, 1) == 1)
            {
                return;
            }

            Task.Run(async () =>
            {
                await Task.Delay(500);
                Interlocked.Exchange(ref m_restartPending, 0);
                StartCapture();
            });
        }

        private void OnRecordingStopped(object sender, StoppedEventArgs e)
        {
            if (e.Exception != null)
            {
                Debug.WriteLine($"AudioAnalyzer: capture stopped: {e.Exception.Message}");
            }

            if (sender == m_capture)
            {
                IsCapturing = false;
                ScheduleRestart();
            }
        }

        private void OnDataAvailable(WasapiRecorder recorder, ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags)
        {
            lock (m_lock)
            {
                if (recorder != m_capture)
                {
                    return;
                }

                var format = recorder.WaveFormat;
                int channels = format.Channels;
                int bytesPerSample = format.BitsPerSample / 8;
                int frameSize = bytesPerSample * channels;
                int frames = buffer.Length / frameSize;

                // WASAPI may flag a packet as silent instead of zeroing it; its bytes are then meaningless.
                bool silent = (flags & AudioClientBufferFlags.Silent) != 0;

                for (int frame = 0; frame < frames; frame++)
                {
                    // Mix all channels down to mono, and keep the front left and right (the first
                    // two channels) apart for stereo levels. A mono device feeds both sides.
                    float sum = 0, left = 0, right = 0;
                    if (!silent)
                    {
                        int offset = frame * frameSize;
                        for (int channel = 0; channel < channels; channel++)
                        {
                            var bytes = buffer.Slice(offset + channel * bytesPerSample, bytesPerSample);
                            float sample = bytesPerSample == 4
                                ? BitConverter.ToSingle(bytes)
                                : BitConverter.ToInt16(bytes) / 32768f;
                            sum += sample;
                            if (channel == 0)
                            {
                                left = sample;
                            }
                            if (channel == 1 || channels == 1)
                            {
                                right = sample;
                            }
                        }
                    }

                    AddFrameLocked(sum / channels, left, right);
                }
            }
        }

        // Takes one frame of audio, and runs the analysis every HopSize frames.
        private void AddFrameLocked(float mono, float left, float right)
        {
            m_ring[m_ringPosition] = mono;
            m_ringPosition = (m_ringPosition + 1) % FftSize;
            m_leftSquares += left * left;
            m_rightSquares += right * right;
            m_drums.AddSample(mono);

            if (++m_samplesSinceAnalysis >= HopSize)
            {
                AnalyzeLocked(m_samplesSinceAnalysis);
                m_samplesSinceAnalysis = 0;
                m_leftSquares = 0;
                m_rightSquares = 0;
            }
        }

        private static float ToDb(double meanSquare) =>
            meanSquare > 1e-10 ? (float)(10 * Math.Log10(meanSquare)) : SilenceDb;

        // Fast attack, slower release: rises to a louder level at once, falls back at LoudnessReleaseDbPerSecond.
        private static float FollowLevel(float currentDb, float targetDb, float elapsedSeconds) =>
            targetDb >= currentDb
                ? targetDb
                : Math.Max(targetDb, currentDb - LoudnessReleaseDbPerSecond * elapsedSeconds);

        private void AnalyzeLocked(int newSamples)
        {
            float elapsedSeconds = (float)newSamples / m_sampleRate;
            m_drums.EndHop(newSamples);
            var now = DateTime.Now;
            if (m_drums.Kick)
            {
                m_kickTime = now;
            }
            if (m_drums.Snare)
            {
                m_snareTime = now;
            }
            if (m_drums.HiHat)
            {
                m_hiHatTime = now;
            }
            if (m_drums.Crash)
            {
                m_crashTime = now;
            }

            m_leftDb = FollowLevel(m_leftDb, ToDb(m_leftSquares / newSamples), elapsedSeconds);
            m_rightDb = FollowLevel(m_rightDb, ToDb(m_rightSquares / newSamples), elapsedSeconds);

            // Loudness of the samples that arrived since the last analysis.
            double sumOfSquares = 0;
            for (int i = 1; i <= newSamples; i++)
            {
                float sample = m_ring[(m_ringPosition - i + FftSize) % FftSize];
                sumOfSquares += sample * sample;
            }

            float blockDb = ToDb(sumOfSquares / newSamples);
            m_loudnessDb = FollowLevel(m_loudnessDb, blockDb, elapsedSeconds);

            // Spectrum of the last FftSize samples, oldest first, whenever there's any sound at all.
            bool hasSound = blockDb > SilenceDb;
            if (hasSound)
            {
                for (int i = 0; i < FftSize; i++)
                {
                    m_fftBuffer[i].X = m_ring[(m_ringPosition + i) % FftSize] * m_window[i];
                    m_fftBuffer[i].Y = 0;
                }

                FastFourierTransform.FFT(true, FftExponent, m_fftBuffer);
            }

            // EQ bands. NAudio's forward FFT scales by 1/N, so by Parseval the power in the positive
            // bins is half the windowed signal's mean square; doubling it and dividing out the window
            // gives each band's own mean square, so a sine reads at its RMS level, like LoudnessDb.
            var bands = new float[BandCount];
            Array.Clear(m_bandPower);
            if (hasSound)
            {
                for (int bin = 0; bin < m_binBand.Length; bin++)
                {
                    int band = m_binBand[bin];
                    if (band >= 0)
                    {
                        var c = m_fftBuffer[bin];
                        m_bandPower[band] += c.X * c.X + c.Y * c.Y;
                    }
                }
            }

            for (int band = 0; band < BandCount; band++)
            {
                // Same fast attack and slower release as the overall loudness, so bars don't flicker.
                float bandDb = ToDb(2 * m_bandPower[band] / m_windowPower);
                m_bandDb[band] = FollowLevel(m_bandDb[band], bandDb, elapsedSeconds);

                bands[band] = Math.Clamp((m_bandDb[band] - BandFloorDb) / (BandCeilingDb - BandFloorDb), 0f, 1f);
            }

            // Pitch classes, only when the audio is loud enough to judge.
            var pitches = new float[12];
            if (blockDb > PitchGateDb)
            {
                Array.Clear(m_chroma);
                for (int bin = 0; bin < m_binPitchClass.Length; bin++)
                {
                    int pitchClass = m_binPitchClass[bin];
                    if (pitchClass >= 0)
                    {
                        var c = m_fftBuffer[bin];
                        m_chroma[pitchClass] += c.X * c.X + c.Y * c.Y;
                    }
                }

                for (int i = 0; i < 12; i++)
                {
                    m_smoothedChroma[i] = PitchSmoothing * m_smoothedChroma[i] + (1 - PitchSmoothing) * m_chroma[i];
                }

                float max = 0;
                foreach (var value in m_smoothedChroma)
                {
                    max = Math.Max(max, value);
                }

                if (max > 0)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        pitches[i] = m_smoothedChroma[i] / max;
                    }
                }
            }
            else
            {
                Array.Clear(m_smoothedChroma);
            }

            m_latest = new Snapshot
            {
                Pitches = pitches,
                LoudnessDb = m_loudnessDb,
                LeftLoudnessDb = m_leftDb,
                RightLoudnessDb = m_rightDb,
                Bands = bands,
                KickTime = m_kickTime,
                KickStrength = m_drums.KickStrength,
                KickGapSeconds = m_drums.KickGapSeconds,
                SnareTime = m_snareTime,
                SnareStrength = m_drums.SnareStrength,
                HiHatTime = m_hiHatTime,
                HiHatStrength = m_drums.HiHatStrength,
                CrashTime = m_crashTime,
                CrashStrength = m_drums.CrashStrength,
                Time = DateTime.Now,
            };
        }

        public void Dispose()
        {
            WasapiRecorder capture;
            lock (m_lock)
            {
                m_disposed = true;
                capture = DetachCaptureLocked();
            }

            DisposeCapture(capture);

            m_deviceNotifications?.Dispose();
            m_enumerator?.Dispose();
        }

        // Follow the default output device when the user switches it. Called on a Windows
        // audio thread, so it only schedules the restart and returns.
        private void OnDefaultDeviceChanged(object sender, DefaultDeviceChangedEventArgs e)
        {
            if (e.Flow == DataFlow.Render && e.Role == Role.Console)
            {
                ScheduleRestart();
            }
        }
    }
}
