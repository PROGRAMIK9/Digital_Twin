using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Parts that burst: a pipe or elbow torn open lengthwise, and the chips that flew out of it. The same shape as on
    /// the website. Meshes are cached and only come in a few variants, so bursting again and again adds nothing.
    /// </summary>
    public static class PipeLabBurstModels
    {
        public const int ChipVariants = 3;

        private const int TearVariants = 8;
        private const int EndRings = 8, SplitRings = 40, Sides = 40;
        private const float OuterRadius = 0.125f, InnerRadius = 0.096f; // for a scene diameter of 0.25
        private const float LipReach = 0.9f, LipHeight = 0.11f, Swelling = 0.012f;
        private const float Stub = 0.105f, Bend = 0.2845f; // straight end of an elbow, and reach of its curve

        /// <summary>A stable number for a part, so it always tears the same way.</summary>
        public static int Seed(string id)
        {
            uint hash = 2166136261;
            foreach (char letter in id ?? "") hash = (hash ^ letter) * 16777619;
            return (int)(hash & 0x7fffffff);
        }

        /// <summary>
        /// Where the water leaves a burst part, which way, and the direction the split runs. In the part's Unity space.
        /// The wall splits on the side that faces up and to the front, so it depends on how the part is turned. Keep in
        /// step with the website's src/domain/burst.ts.
        /// </summary>
        public static void Opening(PipeLabComponentDto c, out Vector3 point, out Vector3 direction, out Vector3 along)
        {
            PipeLabPipeModels.Endpoints(c, out Vector3 start, out Vector3 startOut, out Vector3 end, out Vector3 endOut);
            float k = PipeLabMaterials.VisualDiameter(c.diameter) / 0.25f;
            Quaternion turn = PipeLabCoordinates.ToUnityRotation(c.rotation, c.rotation3);
            if (c.type == "valve")
            {
                // The lever is gone, so the water leaves through its hole.
                point = new Vector3(0f, 0.3f * k, 0f);
                direction = new Vector3(0.15f, 1f, -0.2f).normalized;
                along = Vector3.right;
            }
            else if (c.type == "curved-pipe")
            {
                Vector3[] path = ElbowPath(start, startOut, end, endOut, false);
                // Away from the inside of the bend.
                Vector3 outward = (startOut + endOut).normalized * -0.62f;
                direction = Seen(turn, new Vector3(0f, 0.78f, 0f) + outward, new Vector3(0f, -0.78f, 0f) + outward);
                point = path[path.Length / 2] + direction * (0.11f * k);
                along = (endOut - startOut).normalized;
            }
            else
            {
                along = (end - start).normalized;
                direction = Perpendicular(Seen(turn, new Vector3(0f, 0.78f, -0.62f), new Vector3(0f, 0.78f, 0.62f),
                    new Vector3(0f, -0.78f, -0.62f), new Vector3(0f, -0.78f, 0.62f)), along, Vector3.up);
                point = (start + end) * 0.5f + direction * (0.11f * k);
            }
        }

        private static Vector3 Seen(Quaternion turn, params Vector3[] sides)
        {
            Vector3 best = Vector3.zero;
            float most = float.NegativeInfinity;
            foreach (Vector3 side in sides)
            {
                Vector3 world = turn * side;
                float score = world.y - 0.8f * world.z + 0.01f * world.x; // the website's front is Unity's -Z
                // Clearly better than the one before, so a tie keeps the first in spite of rounding.
                if (score <= most + 0.00001f) continue;
                most = score;
                best = side;
            }
            return best.normalized;
        }

        /// <summary>The torn wall of a pipe or elbow, with whole sockets at both ends.</summary>
        internal static void Build(Transform root, PipeLabComponentDto c, float diameter, Material material)
        {
            PipeLabPipeModels.Endpoints(c, out Vector3 start, out Vector3 startOut, out Vector3 end, out Vector3 endOut);
            Opening(c, out _, out Vector3 opening, out _);
            bool elbow = c.type == "curved-pipe";
            Vector3 firstIn = elbow ? -startOut : (end - start).normalized, lastIn = elbow ? -endOut : (start - end).normalized;
            float longest = elbow ? Stub : (end - start).magnitude * 0.25f;
            float cap = PipeLabPipeModels.AddEndCap(root, "Inlet socket", start, firstIn, diameter, longest, material);
            PipeLabPipeModels.AddEndCap(root, "Outlet socket", end, lastIn, diameter, longest, material);
            Vector3[] path;
            if (!elbow) path = new[] { start + firstIn * cap, end + lastIn * cap };
            else path = ElbowPath(start, startOut, end, endOut, cap <= 0f);
            if (cap <= 0f) PipeLabPipeModels.AddSockets(root, path, diameter * 0.5f, material);

            TornTube(path, diameter, opening, Seed(c.id), out Mesh outside, out Mesh inside);
            PipeLabMeshes.Part(root, "Torn wall", outside, material, Vector3.zero, Quaternion.identity);
            PipeLabMeshes.Part(root, "Torn inside", inside, PipeLabMaterials.Get("Torn"), Vector3.zero, Quaternion.identity);
        }

        /// <summary>
        /// A tube along the path, split lengthwise in the middle on the side that faces opening. The outside is one mesh,
        /// the inside with the broken edge the other; together they are closed.
        /// </summary>
        public static void TornTube(Vector3[] path, float diameter, Vector3 opening, int seed, out Mesh outside, out Mesh inside)
        {
            seed %= TearVariants;
            var key = new StringBuilder("X");
            foreach (Vector3 p in path) PipeLabMeshes.AppendKey(key, p.x, p.y, p.z);
            PipeLabMeshes.AppendKey(key, diameter, opening.x, opening.y, opening.z);
            string name = key.Append('#').Append(seed).ToString();
            outside = PipeLabMeshes.Cached(name + "o", () => { TornData(path, diameter, opening, seed, out PipeLabMeshes.MeshData o, out _); return o; });
            inside = PipeLabMeshes.Cached(name + "i", () => { TornData(path, diameter, opening, seed, out _, out PipeLabMeshes.MeshData i); return i; });
        }

        internal static void TornData(Vector3[] path, float diameter, Vector3 opening, int seed,
            out PipeLabMeshes.MeshData outside, out PipeLabMeshes.MeshData inside)
        {
            outside = new PipeLabMeshes.MeshData("PipeLab torn wall");
            inside = new PipeLabMeshes.MeshData("PipeLab torn inside");
            float k = diameter / 0.25f, length = 0f;
            for (int i = 1; i < path.Length; i++) length += Vector3.Distance(path[i], path[i - 1]);
            float half = Mathf.Min(0.42f, 0.42f * length), middle = length * 0.5f;

            const int Rings = EndRings * 2 + SplitRings;
            var outer = new Vector3[Rings + 1, Sides + 1];
            var inner = new Vector3[Rings + 1, Sides + 1];
            var open = new bool[Rings + 1];
            var distance = new float[Rings + 1];
            var tangents = new Vector3[Rings + 1];
            Vector3 reference = opening;
            for (int i = 0; i <= Rings; i++)
            {
                float s = i < EndRings ? (middle - half) * i / EndRings
                    : i <= EndRings + SplitRings ? middle - half + 2f * half * (i - EndRings) / SplitRings
                    : middle + half + (middle - half) * (i - EndRings - SplitRings) / EndRings;
                distance[i] = s;
                Vector3 centre = Along(path, s);
                Vector3 tangent = (Along(path, s + 0.012f) - Along(path, s - 0.012f)).normalized;
                tangents[i] = tangent;
                reference = Perpendicular(opening, tangent, reference);
                Vector3 across = Vector3.Cross(tangent, reference);

                float u = half > 0f ? (s - middle) / half : 1f;
                open[i] = i > EndRings && i < EndRings + SplitRings;
                float bulge = open[i] ? Mathf.Max(0f, 1f - u * u) : 0f;
                float gap = open[i] ? 0.8f * Mathf.Sqrt(bulge) * (0.62f + 0.6f * Noise(seed, i, 1)) : 0f;
                for (int j = 0; j <= Sides; j++)
                {
                    float turn = gap + (Mathf.PI * 2f - 2f * gap) * j / Sides;
                    float lip = Mathf.Max(0f, 1f - Mathf.Min(turn - gap, Mathf.PI * 2f - gap - turn) / LipReach);
                    // Tongues of different length, six along each side.
                    float tongue = 0.55f + 0.9f * Noise(seed, (int)(s / length * 5.99f) + (turn > Mathf.PI ? 6 : 0), 2);
                    float push = k * bulge * (Swelling + LipHeight * lip * lip * tongue);
                    Vector3 radial = reference * Mathf.Cos(turn) + across * Mathf.Sin(turn);
                    outer[i, j] = centre + radial * (OuterRadius * k + push);
                    inner[i, j] = centre + radial * (InnerRadius * k + push);
                }
            }

            AddSheet(outside, outer, open, distance, 1f);
            AddSheet(inside, inner, open, distance, -1f);
            for (int i = 0; i < Rings; i++)
            {
                if (!open[i] && !open[i + 1]) continue;
                // Each broken edge looks into the opening, away from its own wall.
                AddRim(inside, outer[i, 0], outer[i + 1, 0], inner[i, 0], inner[i + 1, 0], outer[i, 0] - outer[i, 1] + outer[i + 1, 0] - outer[i + 1, 1]);
                AddRim(inside, outer[i, Sides], outer[i + 1, Sides], inner[i, Sides], inner[i + 1, Sides],
                    outer[i, Sides] - outer[i, Sides - 1] + outer[i + 1, Sides] - outer[i + 1, Sides - 1]);
            }
            for (int j = 0; j < Sides; j++)
            {
                AddRim(outside, outer[0, j], outer[0, j + 1], inner[0, j], inner[0, j + 1], -tangents[0]);
                AddRim(outside, outer[Rings, j], outer[Rings, j + 1], inner[Rings, j], inner[Rings, j + 1], tangents[Rings]);
            }
        }

        /// <summary>A small curved piece of pipe wall around its own origin, lying with its hollow side down.</summary>
        public static Mesh Chip(int variant)
        {
            variant = (variant % ChipVariants + ChipVariants) % ChipVariants;
            return PipeLabMeshes.Cached("Chip" + variant, () => ChipData(variant));
        }

        internal static PipeLabMeshes.MeshData ChipData(int variant)
        {
            const int Rows = 3, Columns = 4;
            var data = new PipeLabMeshes.MeshData("PipeLab chip");
            var outer = new Vector3[Rows + 1, Columns + 1];
            var inner = new Vector3[Rows + 1, Columns + 1];
            var distance = new float[Rows + 1];
            float middle = (OuterRadius + InnerRadius) * 0.5f;
            for (int i = 0; i <= Rows; i++)
                for (int j = 0; j <= Columns; j++)
                {
                    float z = ((float)i / Rows - 0.5f) * 0.12f, turn = (0.5f - (float)j / Columns) * 0.8f;
                    // Only the outline is broken; the wall itself stays smooth.
                    if (i == 0 || i == Rows) z *= 0.65f + 0.7f * Noise(variant, j, 5 + i);
                    if (j == 0 || j == Columns) turn *= 0.6f + 0.7f * Noise(variant, i, 9 + j);
                    distance[i] = i * 0.04f;
                    Vector3 radial = new Vector3(Mathf.Sin(turn), Mathf.Cos(turn), 0f);
                    outer[i, j] = radial * OuterRadius + new Vector3(0f, -middle, z);
                    inner[i, j] = radial * InnerRadius + new Vector3(0f, -middle, z);
                }
            var open = new bool[Rows + 1];
            for (int i = 0; i <= Rows; i++) open[i] = true;
            AddSheet(data, outer, open, distance, 1f);
            AddSheet(data, inner, open, distance, -1f);
            for (int i = 0; i < Rows; i++)
            {
                AddRim(data, outer[i, 0], outer[i + 1, 0], inner[i, 0], inner[i + 1, 0], outer[i, 0] - outer[i, 1]);
                AddRim(data, outer[i, Columns], outer[i + 1, Columns], inner[i, Columns], inner[i + 1, Columns], outer[i, Columns] - outer[i, Columns - 1]);
            }
            for (int j = 0; j < Columns; j++)
            {
                AddRim(data, outer[0, j], outer[0, j + 1], inner[0, j], inner[0, j + 1], Vector3.back);
                AddRim(data, outer[Rows, j], outer[Rows, j + 1], inner[Rows, j], inner[Rows, j + 1], Vector3.forward);
            }
            return data;
        }

        // One face of the wall. Rows that are not open are closed rings, so their seam is shaded smoothly.
        private static void AddSheet(PipeLabMeshes.MeshData data, Vector3[,] p, bool[] open, float[] distance, float side)
        {
            int rows = p.GetLength(0) - 1, columns = p.GetLength(1) - 1, start = data.vertices.Count;
            for (int i = 0; i <= rows; i++)
                for (int j = 0; j <= columns; j++)
                {
                    bool seam = !open[i] && (j == 0 || j == columns);
                    Vector3 around = seam ? p[i, 1] - p[i, columns - 1] : p[i, Mathf.Min(j + 1, columns)] - p[i, Mathf.Max(j - 1, 0)];
                    Vector3 along = p[Mathf.Min(i + 1, rows), j] - p[Mathf.Max(i - 1, 0), j];
                    Vector3 normal = Vector3.Cross(around, along).normalized * side;
                    data.AddVertex(p[i, j], normal, around, along, new Vector2((float)j / columns, distance[i]));
                }
            int stride = columns + 1;
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < columns; j++)
                {
                    int a = start + i * stride + j;
                    data.AddTriangle(a, a + 1, a + stride + 1);
                    data.AddTriangle(a, a + stride + 1, a + stride);
                }
        }

        // A flat piece of the wall's thickness between two points of the outside and the two below them.
        private static void AddRim(PipeLabMeshes.MeshData data, Vector3 a, Vector3 b, Vector3 innerA, Vector3 innerB, Vector3 facing)
        {
            Vector3 along = b - a, down = innerA - a + innerB - b;
            Vector3 normal = Vector3.Cross(along, down);
            if (normal.sqrMagnitude < 1e-16f) return;
            normal = normal.normalized;
            if (Vector3.Dot(normal, facing) < 0f) normal = -normal;
            int start = data.vertices.Count;
            data.AddVertex(a, normal, along, down, new Vector2(0f, 0f));
            data.AddVertex(b, normal, along, down, new Vector2(along.magnitude, 0f));
            data.AddVertex(innerB, normal, along, down, new Vector2(along.magnitude, down.magnitude * 0.5f));
            data.AddVertex(innerA, normal, along, down, new Vector2(0f, down.magnitude * 0.5f));
            data.AddTriangle(start, start + 1, start + 2);
            data.AddTriangle(start, start + 2, start + 3);
        }

        private static Vector3[] ElbowPath(Vector3 start, Vector3 startOut, Vector3 end, Vector3 endOut, bool withStubs)
        {
            const int Steps = 32;
            Vector3 a = start - startOut * Stub, d = end - endOut * Stub;
            Vector3 b = a - startOut * Bend, c = d - endOut * Bend;
            var path = new List<Vector3>();
            if (withStubs) path.Add(start);
            for (int i = 0; i <= Steps; i++)
            {
                float t = (float)i / Steps, u = 1f - t;
                path.Add(a * (u * u * u) + b * (3f * u * u * t) + c * (3f * u * t * t) + d * (t * t * t));
            }
            if (withStubs) path.Add(end);
            return path.ToArray();
        }

        // Point at a distance along the path; straight on beyond either end.
        private static Vector3 Along(Vector3[] path, float distance)
        {
            for (int i = 1; ; i++)
            {
                float step = Vector3.Distance(path[i], path[i - 1]);
                if (distance <= step || i == path.Length - 1) return path[i - 1] + (path[i] - path[i - 1]) * (distance / step);
                distance -= step;
            }
        }

        private static Vector3 Perpendicular(Vector3 direction, Vector3 axis, Vector3 otherwise)
        {
            Vector3 result = direction - axis * Vector3.Dot(direction, axis);
            if (result.sqrMagnitude < 1e-4f) result = otherwise - axis * Vector3.Dot(otherwise, axis);
            if (result.sqrMagnitude < 1e-4f) result = Vector3.right - axis * axis.x;
            return result.normalized;
        }

        private static float Noise(int seed, int index, int channel)
        {
            uint n = (uint)(seed * 7919 + index * 104729 + channel * 1299709);
            n = (n ^ (n >> 15)) * 2246822519;
            n = (n ^ (n >> 13)) * 3266489917;
            return ((n ^ (n >> 16)) & 0xffff) / 65535f;
        }
    }
}
