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

        // A fully saturated, full-brightness color at the given hue in degrees (0 = red, 120 = green, 240 = blue)
        public static Windows.UI.Color FromHue(float hue)
        {
            float sector = (hue % 360 + 360) % 360 / 60;
            float fraction = sector - MathF.Floor(sector);
            byte rising = (byte)(255 * fraction);
            byte falling = (byte)(255 * (1 - fraction));
            return ((int)sector % 6) switch
            {
                0 => ColorHelper.FromArgb(0xFF, 255, rising, 0),
                1 => ColorHelper.FromArgb(0xFF, falling, 255, 0),
                2 => ColorHelper.FromArgb(0xFF, 0, 255, rising),
                3 => ColorHelper.FromArgb(0xFF, 0, falling, 255),
                4 => ColorHelper.FromArgb(0xFF, rising, 0, 255),
                _ => ColorHelper.FromArgb(0xFF, 255, 0, falling),
            };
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
