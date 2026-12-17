using System;
using Microsoft.UI;

namespace Synaesthesia
{
    // A color gradient through evenly spaced stops, for effects that color lamps by position or level.
    internal sealed class ColorGradient
    {
        // Full-brightness green; Colors.Green is a dim 0, 128, 0.
        public static readonly Windows.UI.Color PureGreen = ColorHelper.FromArgb(0xFF, 0x00, 0xFF, 0x00);

        private readonly Windows.UI.Color[] m_stops;

        public ColorGradient(params Windows.UI.Color[] stops)
        {
            if (stops.Length < 2)
            {
                throw new ArgumentException("A gradient needs at least two stops", nameof(stops));
            }

            m_stops = stops;
        }

        // Linear blend between the two stops either side of position (0 = first stop, 1 = last).
        public Windows.UI.Color At(double position)
        {
            double scaled = Math.Clamp(position, 0, 1) * (m_stops.Length - 1);
            int lower = Math.Min((int)scaled, m_stops.Length - 2);
            double t = scaled - lower;

            var from = m_stops[lower];
            var to = m_stops[lower + 1];
            return ColorHelper.FromArgb(0xFF,
                (byte)Math.Round(from.R + (to.R - from.R) * t),
                (byte)Math.Round(from.G + (to.G - from.G) * t),
                (byte)Math.Round(from.B + (to.B - from.B) * t));
        }
    }
}
