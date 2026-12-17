using Microsoft.UI;
using System;
using System.Linq;

namespace Synaesthesia
{
    // A scrolling spectrogram: time runs across the device (newest at the right edge,
    // HistorySeconds old at the left), frequency runs up it (bass at the bottom), and
    // each lamp's color shows how loud its band was at that moment.
    class SpectrogramEffect : CustomLightingEffect
    {
        private const double HistorySeconds = 2.0;
        private const int SlotCount = 24;               // time steps across the device, a little more than a keyboard's key columns
        private static readonly TimeSpan SlotDuration = TimeSpan.FromSeconds(HistorySeconds / SlotCount);

        // Band level to color, quiet to loud. Black at 0 so silence is dark.
        private static readonly ColorGradient s_intensity = new(
            Colors.Black,
            Colors.Blue,
            Colors.Magenta,
            Colors.Red,
            Colors.Yellow);

        // Worked out once for the device: each lamp's time slot (0 = newest) and band.
        private readonly int[] m_lampSlot;
        private readonly int[] m_lampBand;

        // History of band levels, a ring of SlotCount slots. Each slot holds the loudest
        // level each band reached during its SlotDuration, so short hits aren't lost.
        private readonly float[][] m_slots;
        private int m_newestSlot;
        private DateTime m_newestSlotStart = DateTime.MinValue;

        public SpectrogramEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            int lampCount = m_lampIndices.Length;
            var positions = m_lampIndices.Select(i => m_lampArray.GetLampInfo(i).Position).ToArray();

            // Span the lamps themselves, so the edge columns and top and bottom rows are used.
            float minX = lampCount > 0 ? positions.Min(p => p.X) : 0;
            float maxX = lampCount > 0 ? positions.Max(p => p.X) : 0;
            float minY = lampCount > 0 ? positions.Min(p => p.Y) : 0;
            float maxY = lampCount > 0 ? positions.Max(p => p.Y) : 0;
            float width = maxX - minX;
            float depth = maxY - minY;

            m_lampSlot = new int[lampCount];
            m_lampBand = new int[lampCount];
            for (int i = 0; i < lampCount; i++)
            {
                float across = width > 0 ? (positions[i].X - minX) / width : 1;
                m_lampSlot[i] = (int)MathF.Round((1 - across) * (SlotCount - 1));

                // Lamp Y grows toward the front of the device (the bottom row of keys), so invert it.
                float height = depth > 0 ? (maxY - positions[i].Y) / depth : 0;
                m_lampBand[i] = (int)MathF.Round(height * (AudioAnalyzer.BandCount - 1));
            }

            m_slots = new float[SlotCount][];
            for (int slot = 0; slot < SlotCount; slot++)
            {
                m_slots[slot] = new float[AudioAnalyzer.BandCount];
            }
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

            // Scroll by one slot every SlotDuration. After a long gap (the effect wasn't
            // running), it moves on just one slot; the old history fades out normally.
            var now = DateTime.Now;
            if (now - m_newestSlotStart >= SlotDuration)
            {
                m_newestSlot = (m_newestSlot + 1) % SlotCount;
                Array.Clear(m_slots[m_newestSlot]);
                m_newestSlotStart = now;
            }

            var bands = analyzer.Latest.Bands;
            var newest = m_slots[m_newestSlot];
            for (int band = 0; band < newest.Length; band++)
            {
                newest[band] = Math.Max(newest[band], bands[band]);
            }

            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                var slot = m_slots[(m_newestSlot - m_lampSlot[i] + SlotCount) % SlotCount];
                m_lampColors[i] = s_intensity.At(slot[m_lampBand[i]]);
            }
        }
    }
}
