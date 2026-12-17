using Microsoft.UI;
using System;
using System.Linq;

namespace Synaesthesia
{
    // A volume meter mirrored from the middle of the device: the left channel's level
    // grows a bar out to the left edge, the right channel's out to the right edge.
    class StereoVolumeEffect : CustomLightingEffect
    {
        // Worked out once for the device: which side each lamp is on, how far it is from
        // the middle (0) toward its edge (1), and its gradient color.
        private readonly bool[] m_lampIsLeft;
        private readonly float[] m_lampDistance;
        private readonly Windows.UI.Color[] m_gradientColors;

        public StereoVolumeEffect(MainWindow mainWindow, ILampDevice lampArray) : base(mainWindow, lampArray)
        {
            int lampCount = m_lampIndices.Length;
            var xs = m_lampIndices.Select(i => m_lampArray.GetLampInfo(i).Position.X).ToArray();

            // Span the lamps themselves, so the outermost lamp on each side is pure red.
            float minX = lampCount > 0 ? xs.Min() : 0;
            float maxX = lampCount > 0 ? xs.Max() : 0;
            float middle = (minX + maxX) / 2;
            float halfWidth = (maxX - minX) / 2;

            m_lampIsLeft = new bool[lampCount];
            m_lampDistance = new float[lampCount];
            m_gradientColors = new Windows.UI.Color[lampCount];
            for (int i = 0; i < lampCount; i++)
            {
                m_lampIsLeft[i] = xs[i] < middle;
                m_lampDistance[i] = halfWidth > 0 ? Math.Abs(xs[i] - middle) / halfWidth : 0;
                m_gradientColors[i] = VolumeVisualizerEffect.Gradient.At(m_lampDistance[i]);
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

            var latest = analyzer.Latest;
            float left = VolumeVisualizerEffect.NormalizeLoudness(latest.LeftLoudnessDb);
            float right = VolumeVisualizerEffect.NormalizeLoudness(latest.RightLoudnessDb);

            // Lamps under their side's bar show their gradient color; the rest are off.
            for (int i = 0; i < m_lampIndices.Length; i++)
            {
                float level = m_lampIsLeft[i] ? left : right;
                m_lampColors[i] = level > 0 && m_lampDistance[i] <= level
                    ? m_gradientColors[i]
                    : Colors.Black;
            }
        }
    }
}
