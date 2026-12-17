using System;

namespace Synaesthesia
{
    // Smooth 3D value noise for organic motion (flames, drifting color): nearby inputs give
    // nearby outputs, and the pattern never visibly repeats.
    internal static class SmoothNoise
    {
        // Noise from 0 to 1 at a point, varying over about one unit.
        public static float At(float x, float y, float z)
        {
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y), z0 = (int)MathF.Floor(z);
            float tx = Fade(x - x0), ty = Fade(y - y0), tz = Fade(z - z0);

            float Corner(int dx, int dy, int dz) => Hash(x0 + dx, y0 + dy, z0 + dz);
            float Lerp(float a, float b, float t) => a + (b - a) * t;

            float bottom = Lerp(Lerp(Corner(0, 0, 0), Corner(1, 0, 0), tx), Lerp(Corner(0, 1, 0), Corner(1, 1, 0), tx), ty);
            float top = Lerp(Lerp(Corner(0, 0, 1), Corner(1, 0, 1), tx), Lerp(Corner(0, 1, 1), Corner(1, 1, 1), tx), ty);
            return Lerp(bottom, top, tz);
        }

        // Two octaves, for finer detail on top of the broad shape. Still 0 to 1.
        public static float Layered(float x, float y, float z) =>
            (2 * At(x, y, z) + At(2 * x + 31.7f, 2 * y + 17.3f, 2 * z + 5.9f)) / 3;

        private static float Fade(float t) => t * t * (3 - 2 * t);

        // A pseudo-random value from 0 to 1 for each lattice point
        private static float Hash(int x, int y, int z)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + z * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0xFFFFFF;
        }
    }
}
