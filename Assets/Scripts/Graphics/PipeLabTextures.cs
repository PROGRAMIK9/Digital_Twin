using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>The few small textures every PipeLab material shares, generated once at start.</summary>
    internal static class PipeLabTextures
    {
        /// <summary>Tiling surface detail. RG: normal, B: roughness, A: cavity.</summary>
        public static Texture2D CreateDetail(int size)
        {
            var height = new float[size * size];
            var rough = new float[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (float)x / size, v = (float)y / size;
                    float broad = Noise(u, v, 5, 5, 1) * 0.6f + Noise(u, v, 11, 11, 2) * 0.4f;
                    float fine = Noise(u, v, 29, 29, 3);
                    float brushed = Noise(u, v, 4, 61, 4); // long along U, like a turned or drawn surface
                    height[y * size + x] = broad * 0.5f + fine * 0.3f + brushed * 0.2f;
                    rough[y * size + x] = Mathf.Clamp01(0.5f + (broad - 0.5f) * 0.9f + (brushed - 0.5f) * 0.5f);
                }

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float h = height[y * size + x];
                    float dx = height[y * size + (x + 1) % size] - height[y * size + (x + size - 1) % size];
                    float dy = height[(y + 1) % size * size + x] - height[(y + size - 1) % size * size + x];
                    Vector3 normal = new Vector3(-dx * 4f, -dy * 4f, 1f).normalized;
                    float cavity = Mathf.Clamp01(0.45f + h * 1.1f);
                    pixels[y * size + x] = new Color(normal.x * 0.5f + 0.5f, normal.y * 0.5f + 0.5f, rough[y * size + x], cavity);
                }
            return Finish("PipeLab detail", size, pixels, 4);
        }

        /// <summary>Tiling web of bright lines: the borders between random cells.</summary>
        public static Texture2D CreateCaustics(int size)
        {
            const int cells = 5;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (float)x / size * cells, v = (float)y / size * cells;
                    // Bend the cells a little, so the lines curve.
                    float bentU = u + 0.18f * Mathf.Sin(v / cells * Mathf.PI * 4f);
                    float bentV = v + 0.18f * Mathf.Sin(u / cells * Mathf.PI * 4f);
                    int cellX = Mathf.FloorToInt(bentU), cellY = Mathf.FloorToInt(bentV);
                    float first = 9f, second = 9f;
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                        {
                            int wrapX = Wrap(cellX + i, cells), wrapY = Wrap(cellY + j, cells);
                            float dx = cellX + i + 0.1f + 0.8f * Hash(wrapX, wrapY, 11) - bentU;
                            float dy = cellY + j + 0.1f + 0.8f * Hash(wrapX, wrapY, 12) - bentV;
                            float distance = Mathf.Sqrt(dx * dx + dy * dy);
                            if (distance < first) { second = first; first = distance; }
                            else if (distance < second) second = distance;
                        }
                    float line = Mathf.Exp(-(second - first) * 5f);
                    byte value = (byte)(Mathf.Clamp01(line) * 255f);
                    pixels[y * size + x] = new Color32(value, value, value, 255);
                }
            return Finish("PipeLab caustics", size, pixels, 2);
        }

        /// <summary>A photo studio: soft gradient, one very large overhead light and two side panels. Each mip is a rougher surface.</summary>
        public static Cubemap CreateStudio(int size)
        {
            var cube = new Cubemap(size, TextureFormat.RGBAHalf, true)
            {
                name = "PipeLab studio", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp
            };
            for (int mip = 0; mip < cube.mipmapCount; mip++)
            {
                int width = Mathf.Max(1, size >> mip);
                float roughness = cube.mipmapCount > 1 ? (float)mip / (cube.mipmapCount - 1) : 0f;
                var pixels = new Color[width * width];
                for (int face = 0; face < 6; face++)
                {
                    for (int y = 0; y < width; y++)
                        for (int x = 0; x < width; x++)
                            pixels[y * width + x] = Studio(Direction(face, (x + 0.5f) / width * 2f - 1f, (y + 0.5f) / width * 2f - 1f), roughness);
                    cube.SetPixels(pixels, (CubemapFace)face, mip);
                }
            }
            cube.Apply(false, true);
            return cube;
        }

        // Row 0 is the top of a face.
        private static Vector3 Direction(int face, float u, float v)
        {
            switch (face)
            {
                case 0: return new Vector3(1f, -v, -u).normalized;
                case 1: return new Vector3(-1f, -v, u).normalized;
                case 2: return new Vector3(u, 1f, v).normalized;
                case 3: return new Vector3(u, -1f, -v).normalized;
                case 4: return new Vector3(u, -v, 1f).normalized;
                default: return new Vector3(-u, -v, -1f).normalized;
            }
        }

        // The darkest direction still reflects something, or metals would vanish on a see-through display.
        private static Color Studio(Vector3 direction, float roughness)
        {
            float soften = 0.15f + roughness * 0.9f;
            float up = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-soften, soften, direction.y));
            Color light = Color.Lerp(new Color(0.17f, 0.185f, 0.205f), new Color(0.5f, 0.54f, 0.59f), up);
            light += new Color(1f, 0.98f, 0.96f) * (1.7f * SoftBox(direction, new Vector3(0.1f, 1f, -0.35f), 1.1f, 0.8f, roughness));
            light += new Color(0.93f, 0.97f, 1f) * (1.1f * SoftBox(direction, new Vector3(-1f, 0.4f, -0.45f), 0.42f, 1f, roughness));
            light += new Color(1f, 0.97f, 0.94f) * (0.8f * SoftBox(direction, new Vector3(1f, 0.3f, 0.2f), 0.36f, 1f, roughness));
            light.a = 1f;
            return light;
        }

        private static float SoftBox(Vector3 direction, Vector3 centre, float halfWidth, float halfHeight, float roughness)
        {
            centre.Normalize();
            float facing = Vector3.Dot(direction, centre);
            if (facing <= 0.02f) return 0f;
            Vector3 right = Vector3.Cross(Mathf.Abs(centre.y) > 0.8f ? Vector3.forward : Vector3.up, centre).normalized;
            Vector3 top = Vector3.Cross(centre, right);
            float blur = 0.14f + roughness * 1.1f;
            float x = Mathf.Abs(Vector3.Dot(direction, right)) / facing;
            float y = Mathf.Abs(Vector3.Dot(direction, top)) / facing;
            float mask = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(halfWidth - blur * 0.5f, halfWidth + blur, x)) *
                         Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(halfHeight - blur * 0.5f, halfHeight + blur, y));
            // A blurred light covers more directions and is dimmer in each.
            return mask * halfWidth / (halfWidth + blur * 0.5f) * halfHeight / (halfHeight + blur * 0.5f) * Mathf.Clamp01(facing * 4f);
        }

        private static Texture2D Finish(string name, int size, Color32[] pixels, int anisotropy)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = anisotropy
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        // Smooth value noise that repeats after one tile.
        private static float Noise(float u, float v, int cellsX, int cellsY, int seed)
        {
            float x = u * cellsX, y = v * cellsY;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = Mathf.SmoothStep(0f, 1f, x - x0), fy = Mathf.SmoothStep(0f, 1f, y - y0);
            int x1 = (x0 + 1) % cellsX, y1 = (y0 + 1) % cellsY;
            return Mathf.Lerp(Mathf.Lerp(Hash(x0, y0, seed), Hash(x1, y0, seed), fx),
                Mathf.Lerp(Hash(x0, y1, seed), Hash(x1, y1, seed), fx), fy);
        }

        private static int Wrap(int value, int length) => (value % length + length) % length;

        private static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 974634777);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
            }
        }
    }
}
