using Microsoft.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;

namespace Synaesthesia
{
    class VolumeVisualizerEffect : CustomLightingEffect
    {
        // Gradient across the device, left to right, with the stops evenly spaced.
        private static readonly Windows.UI.Color[] s_gradientStops =
        [
            Colors.Blue,                                    // 0, 0, 255
            ColorHelper.FromArgb(0xFF, 0x00, 0xFF, 0x00),   // pure green (Colors.Green is a dim 0, 128, 0)
            Colors.Yellow,                                  // 255, 255, 0
            Colors.Orange,                                  // 255, 165, 0
            Colors.Red,                                     // 255, 0, 0
        ];

        // Worked out once for the device: each lamp's gradient color and horizontal position.
        private readonly Windows.UI.Color[] m_gradientColors;
        private readonly double[] m_lampX;

        // Loudness (dBFS RMS) shown as an empty and a full bar. Music usually sits
        // around -20 to -8 dBFS, so this range leaves room to move both ways.
        private const float m_floorDb = -48f;
        private const float m_ceilingDb = -6f;

        public VolumeVisualizerEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            m_lampX = new double[m_lampIndices.Length];
            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                m_lampX[i] = m_lampArray.GetLampInfo(m_lampIndices[i]).Position.X;
            }

            // Span the gradient over the lamps themselves, so the leftmost lamp is pure
            // blue and the rightmost pure red, whatever margin the bounding box has.
            double minX = m_lampX.Length > 0 ? m_lampX.Min() : 0;
            double maxX = m_lampX.Length > 0 ? m_lampX.Max() : 0;
            double width = maxX - minX;

            m_gradientColors = new Windows.UI.Color[m_lampIndices.Length];
            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                double position = width > 0 ? (m_lampX[i] - minX) / width : 0;
                m_gradientColors[i] = GradientColorAt(position);
            }
        }

        // Linear blend between the two gradient stops either side of position (0 = left, 1 = right).
        private static Windows.UI.Color GradientColorAt(double position)
        {
            double scaled = Math.Clamp(position, 0, 1) * (s_gradientStops.Length - 1);
            int lower = Math.Min((int)scaled, s_gradientStops.Length - 2);
            double t = scaled - lower;

            var from = s_gradientStops[lower];
            var to = s_gradientStops[lower + 1];
            return ColorHelper.FromArgb(0xFF,
                (byte)Math.Round(from.R + (to.R - from.R) * t),
                (byte)Math.Round(from.G + (to.G - from.G) * t),
                (byte)Math.Round(from.B + (to.B - from.B) * t));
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

            var loudnessDb = analyzer.Latest.LoudnessDb;
            var normalizedVolume = Math.Clamp((loudnessDb - m_floorDb) / (m_ceilingDb - m_floorDb), 0f, 1f);
            var horizontalThreshold = normalizedVolume * m_lampArray.BoundingBox.X;

            // Lamps under the bar show their own gradient color; the rest are off.
            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                m_lampColors[i] = normalizedVolume > 0 && m_lampX[i] <= horizontalThreshold
                    ? m_gradientColors[i]
                    : Colors.Black;
            }
        }
    }
}
