using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace Synaesthesia
{
    // Picks a handful of colors that stand out in a piece of album artwork, ready to show on lamps.
    internal static class ArtworkPalette
    {
        private const int SampleGrid = 64;          // sample at most 64 x 64 pixels
        private const int ClusterCount = 8;
        private const int Iterations = 10;
        private const float MinDistance = 60;       // RGB distance between chosen colors, so they're distinct
        private const float MinBrightness = 0.08f;  // ignore near-black areas, which lamps can't show
        private const float MinSaturation = 0.2f;   // below this a color reads as gray

        // Up to maxColors colors, ordered by hue so neighbors blend smoothly. Empty if the
        // artwork is blank or entirely black.
        public static Windows.UI.Color[] Extract(SoftwareBitmap artwork, int maxColors = 5)
        {
            var samples = Sample(artwork);
            if (samples.Count == 0)
            {
                return [];
            }

            var (centers, counts) = Cluster(samples, Math.Min(ClusterCount, samples.Count));

            // Favor colors that are vivid as well as common: a small splash of red on a gray
            // cover should beat a third shade of gray.
            var ranked = Enumerable.Range(0, centers.Length)
                .Where(c => counts[c] > 0 && Brightness(centers[c]) >= MinBrightness)
                .OrderByDescending(c => MathF.Sqrt(counts[c] / (float)samples.Count) * (0.25f + Saturation(centers[c])))
                .Select(c => centers[c]);

            // Grays turn into a washed-out white at full brightness, so leave them out when the
            // artwork has colors of its own; black-and-white artwork keeps them.
            var vivid = ranked.Where(c => Saturation(c) >= MinSaturation).ToList();
            if (vivid.Count >= 2)
            {
                ranked = vivid;
            }

            var chosen = new List<Vector3>();
            foreach (var color in ranked)
            {
                if (chosen.Count < maxColors && chosen.All(other => Vector3.Distance(other, color) >= MinDistance))
                {
                    chosen.Add(color);
                }
            }

            return chosen
                .Select(ForLamps)
                .OrderBy(Hue)
                .Select(c => Windows.UI.Color.FromArgb(0xFF, (byte)c.X, (byte)c.Y, (byte)c.Z))
                .ToArray();
        }

        private static List<Vector3> Sample(SoftwareBitmap artwork)
        {
            using var bgra = SoftwareBitmap.Convert(artwork, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            var pixels = new byte[4 * width * height];
            bgra.CopyToBuffer(pixels.AsBuffer());

            var samples = new List<Vector3>();
            int stepX = Math.Max(1, width / SampleGrid);
            int stepY = Math.Max(1, height / SampleGrid);
            for (int y = stepY / 2; y < height; y += stepY)
            {
                for (int x = stepX / 2; x < width; x += stepX)
                {
                    int offset = 4 * (y * width + x);
                    if (pixels[offset + 3] >= 128)   // skip transparent areas
                    {
                        samples.Add(new Vector3(pixels[offset + 2], pixels[offset + 1], pixels[offset]));
                    }
                }
            }

            return samples;
        }

        // k-means, starting from colors spread as far apart as possible
        private static (Vector3[] Centers, int[] Counts) Cluster(List<Vector3> samples, int k)
        {
            var centers = new Vector3[k];
            centers[0] = samples[samples.Count / 2];
            var nearest = samples.Select(s => Vector3.DistanceSquared(s, centers[0])).ToArray();
            for (int c = 1; c < k; c++)
            {
                int farthest = Array.IndexOf(nearest, nearest.Max());
                centers[c] = samples[farthest];
                for (int s = 0; s < samples.Count; s++)
                {
                    nearest[s] = Math.Min(nearest[s], Vector3.DistanceSquared(samples[s], centers[c]));
                }
            }

            var counts = new int[k];
            var assignment = new int[samples.Count];
            for (int iteration = 0; iteration < Iterations; iteration++)
            {
                for (int s = 0; s < samples.Count; s++)
                {
                    int best = 0;
                    for (int c = 1; c < k; c++)
                    {
                        if (Vector3.DistanceSquared(samples[s], centers[c]) < Vector3.DistanceSquared(samples[s], centers[best]))
                        {
                            best = c;
                        }
                    }

                    assignment[s] = best;
                }

                var sums = new Vector3[k];
                Array.Clear(counts);
                for (int s = 0; s < samples.Count; s++)
                {
                    sums[assignment[s]] += samples[s];
                    counts[assignment[s]]++;
                }

                for (int c = 0; c < k; c++)
                {
                    if (counts[c] > 0)
                    {
                        centers[c] = sums[c] / counts[c];
                    }
                }
            }

            return (centers, counts);
        }

        // Lamps show dark and muted colors poorly, so bring each color to full brightness
        // and push it a little further from gray.
        private static Vector3 ForLamps(Vector3 color)
        {
            float max = Math.Max(color.X, Math.Max(color.Y, color.Z));
            if (max <= 0)
            {
                return color;
            }

            var bright = color * (255 / max);
            float gray = (bright.X + bright.Y + bright.Z) / 3;
            var vivid = new Vector3(gray) + (bright - new Vector3(gray)) * 1.25f;
            return Vector3.Clamp(vivid, Vector3.Zero, new Vector3(255));
        }

        private static float Brightness(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z)) / 255;

        private static float Saturation(Vector3 c)
        {
            float max = Math.Max(c.X, Math.Max(c.Y, c.Z));
            float min = Math.Min(c.X, Math.Min(c.Y, c.Z));
            return max > 0 ? (max - min) / max : 0;
        }

        // Hue in degrees; grays sort first
        private static float Hue(Vector3 c)
        {
            float max = Math.Max(c.X, Math.Max(c.Y, c.Z));
            float min = Math.Min(c.X, Math.Min(c.Y, c.Z));
            float delta = max - min;
            if (delta < 1)
            {
                return -1;
            }

            float hue = max == c.X ? (c.Y - c.Z) / delta
                : max == c.Y ? 2 + (c.Z - c.X) / delta
                : 4 + (c.X - c.Y) / delta;
            return (hue * 60 + 360) % 360;
        }
    }
}
