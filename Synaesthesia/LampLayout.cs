using System;
using System.Linq;
using System.Numerics;

namespace Synaesthesia
{
    // Where each lamp sits on a device, worked out once for effects that work on any shape:
    // keyboards, mice, headsets, case lighting, strips. Lamp Y grows toward the bottom (or
    // the front, for a device lying flat), so "up" is toward smaller Y.
    internal sealed class LampLayout
    {
        // Spans smaller than this count as flat: a horizontal strip has no height, a headset's
        // lamps may share a position, a single-lamp device has neither width nor height.
        private const float FlatSpanMeters = 0.005f;

        // Across: 0 = left edge, 1 = right edge. Height: 0 = bottom row, 1 = top row.
        // Both are 0.5 on an axis the device doesn't span.
        public float[] Across { get; }
        public float[] Height { get; }

        // Physical position in meters from the left edge, the bottom row and the front
        // (Z, which separates lamps on devices that span depth, like some cases and headsets).
        public Vector3[] Meters { get; }

        public float WidthMeters { get; }
        public float HeightMeters { get; }
        public float DepthMeters { get; }
        public bool HasWidth => WidthMeters >= FlatSpanMeters;
        public bool HasHeight => HeightMeters >= FlatSpanMeters;

        // The device's longest dimension, never 0
        public float SizeMeters => Math.Max(Math.Max(WidthMeters, HeightMeters), Math.Max(DepthMeters, FlatSpanMeters));

        public int Count => Across.Length;

        public LampLayout(ILampDevice device, int[] lampIndices)
        {
            int count = lampIndices.Length;
            var positions = lampIndices.Select(i => device.GetLampInfo(i).Position).ToArray();

            // Span the lamps themselves rather than the bounding box, so the outer lamps reach the edges
            float minX = count > 0 ? positions.Min(p => p.X) : 0;
            float maxX = count > 0 ? positions.Max(p => p.X) : 0;
            float minY = count > 0 ? positions.Min(p => p.Y) : 0;
            float maxY = count > 0 ? positions.Max(p => p.Y) : 0;
            float minZ = count > 0 ? positions.Min(p => p.Z) : 0;
            float maxZ = count > 0 ? positions.Max(p => p.Z) : 0;
            WidthMeters = maxX - minX;
            HeightMeters = maxY - minY;
            DepthMeters = maxZ - minZ;

            Across = new float[count];
            Height = new float[count];
            Meters = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                var p = positions[i];
                Across[i] = HasWidth ? (p.X - minX) / WidthMeters : 0.5f;
                Height[i] = HasHeight ? (maxY - p.Y) / HeightMeters : 0.5f;
                Meters[i] = new Vector3(p.X - minX, maxY - p.Y, p.Z - minZ);
            }
        }
    }
}
