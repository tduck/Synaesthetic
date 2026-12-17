using Microsoft.UI;
using System;
using System.Linq;

namespace Synaesthesia
{
    // A spectrum analyzer: the device is split into AudioAnalyzer.BandCount equal-width
    // columns, bass on the left, each lit from the bottom up to its band's level.
    class EqVisualizerEffect : CustomLightingEffect
    {
        // Gradient up each column, with the stops evenly spaced from bottom to top.
        private static readonly ColorGradient s_gradient = new(ColorGradient.PureGreen, Colors.Yellow, Colors.Red);

        // Worked out once for the device: each lamp's column, its height in the
        // column (0 = bottom row, 1 = top row) and its gradient color.
        private readonly int[] m_lampColumn;
        private readonly float[] m_lampHeight;
        private readonly Windows.UI.Color[] m_gradientColors;

        public EqVisualizerEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            int lampCount = m_lampIndices.Length;
            var positions = m_lampIndices.Select(i => m_lampArray.GetLampInfo(i).Position).ToArray();

            // Span the lamps themselves rather than the bounding box, so the outer
            // columns and the top and bottom rows are fully used.
            float minX = lampCount > 0 ? positions.Min(p => p.X) : 0;
            float maxX = lampCount > 0 ? positions.Max(p => p.X) : 0;
            float minY = lampCount > 0 ? positions.Min(p => p.Y) : 0;
            float maxY = lampCount > 0 ? positions.Max(p => p.Y) : 0;
            float width = maxX - minX;
            float depth = maxY - minY;

            m_lampColumn = new int[lampCount];
            m_lampHeight = new float[lampCount];
            m_gradientColors = new Windows.UI.Color[lampCount];
            for (int i = 0; i < lampCount; i++)
            {
                float across = width > 0 ? (positions[i].X - minX) / width : 0;
                m_lampColumn[i] = Math.Min((int)(across * AudioAnalyzer.BandCount), AudioAnalyzer.BandCount - 1);

                // Lamp Y grows toward the front of the device (the bottom row of keys), so invert it.
                m_lampHeight[i] = depth > 0 ? (maxY - positions[i].Y) / depth : 0;
                m_gradientColors[i] = s_gradient.At(m_lampHeight[i]);
            }
        }

        protected override bool UsesSpotifyAudioAnalysis => false;

        protected override void DoCustomEffectUpdate()
        {
            var analyzer = AudioAnalyzer.Shared;
            if (!analyzer.IsCapturing)
            {
                // Nothing to analyse (no output device, or capture failed)
                Array.Fill(m_lampColors, MainWindow.SpotifyGreenColor);
                return;
            }

            // Lamps at or below their column's level show their gradient color; the rest are off.
            var bands = analyzer.Latest.Bands;
            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                float level = bands[m_lampColumn[i]];
                m_lampColors[i] = level > 0 && m_lampHeight[i] <= level
                    ? m_gradientColors[i]
                    : Colors.Black;
            }
        }
    }
}
