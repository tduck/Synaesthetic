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
        // Gradient along the bar, empty end to full end. Also used by StereoVolumeEffect.
        internal static readonly ColorGradient Gradient = new(
            Colors.Blue,
            ColorGradient.PureGreen,
            Colors.Yellow,
            Colors.Orange,
            Colors.Red);

        // Worked out once for the device: each lamp's gradient color and horizontal position.
        private readonly Windows.UI.Color[] m_gradientColors;
        private readonly double[] m_lampX;

        // Loudness (dBFS RMS) shown as an empty and a full bar. Music usually sits
        // around -20 to -8 dBFS, so this range leaves room to move both ways.
        internal const float FloorDb = -48f;
        internal const float CeilingDb = -6f;

        // Loudness as a bar length from 0 (empty) to 1 (full).
        internal static float NormalizeLoudness(float loudnessDb) =>
            Math.Clamp((loudnessDb - FloorDb) / (CeilingDb - FloorDb), 0f, 1f);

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
                m_gradientColors[i] = Gradient.At(position);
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

            var loudnessDb = analyzer.Latest.LoudnessDb;
            var normalizedVolume = NormalizeLoudness(loudnessDb);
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
