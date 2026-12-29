using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace PipeLab.Integration
{
    /// <summary>
    /// Cached procedural meshes. Results are shared: never modify or destroy a returned mesh.
    /// Dimensions are quantised to 0.1 mm for the cache key. Scale the object instead of asking
    /// for a new mesh when a length changes continuously.
    /// </summary>
    public static class PipeLabMeshes
    {
        private const float SmoothAngleCosine = 0.77f; // Lathe corners sharper than ~40 degrees stay crisp.
        private static readonly Dictionary<string, Mesh> Cache = new Dictionary<string, Mesh>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => Cache.Clear();

        /// <summary>
        /// Sweeps a tube along a path with bevelled rims. The ends lie exactly on the first and last
        /// points. An inner radius of zero gives a solid rod. Bends must be wider than the outer radius.
        /// </summary>
        public static Mesh Tube(Vector3[] path, float outerRadius, float innerRadius, int sides)
        {
            var key = new StringBuilder("T");
            if (path != null) foreach (Vector3 p in path) AppendKey(key, p.x, p.y, p.z);
            AppendKey(key, outerRadius, innerRadius);
            return Cached(key.Append('#').Append(sides).ToString(), () => TubeData(path, outerRadius, innerRadius, sides));
        }

        /// <summary>
        /// Revolves a (radius, height) profile around local Y. List the outer surface from bottom to top;
        /// for hollow shapes continue down the inside. A profile listed the other way is reversed.
        /// </summary>
        public static Mesh Lathe(Vector2[] profile, int sides)
        {
            var key = new StringBuilder("L");
            if (profile != null) foreach (Vector2 p in profile) AppendKey(key, p.x, p.y);
            return Cached(key.Append('#').Append(sides).ToString(), () => LatheData(profile, sides));
        }

        /// <summary>A box centred on the origin with rounded edges (300 triangles, or 12 when radius is 0).</summary>
        public static Mesh RoundedBox(Vector3 size, float radius)
        {
            var key = new StringBuilder("B");
            AppendKey(key, size.x, size.y, size.z, radius);
            return Cached(key.ToString(), () => RoundedBoxData(size, radius));
        }

        /// <summary>Creates a child that renders a shared mesh and material. It has no collider.</summary>
        public static GameObject Part(Transform parent, string name, Mesh mesh, Material material,
            Vector3 localPosition, Quaternion localRotation)
        {
            var part = new GameObject(name);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            part.transform.localRotation = localRotation;
            if (parent != null) part.layer = parent.gameObject.layer;
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return part;
        }

        internal static Mesh Cached(string key, System.Func<MeshData> build)
        {
            if (Cache.TryGetValue(key, out Mesh mesh) && mesh != null) return mesh;
            mesh = build().ToMesh();
            Cache[key] = mesh;
            return mesh;
        }

        internal static void AppendKey(StringBuilder key, params float[] values)
        {
            foreach (float value in values)
                key.Append(IsFinite(value) ? System.Math.Round(value * 10000.0).ToString(CultureInfo.InvariantCulture) : "x").Append(',');
        }

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

        internal static MeshData TubeData(Vector3[] path, float outer, float inner, int sides)
        {
            var data = new MeshData("PipeLab tube");
            var points = new List<Vector3>();
            if (path != null)
                foreach (Vector3 p in path)
                    if (IsFinite(p) && (points.Count == 0 || (p - points[points.Count - 1]).sqrMagnitude > 1e-8f)) points.Add(p);
            if (points.Count < 2 || !IsFinite(outer) || outer < 0.0001f) return data;
            inner = IsFinite(inner) ? Mathf.Clamp(inner, 0f, outer * 0.98f) : 0f;
            sides = Mathf.Clamp(sides, 3, 64);

            int count = points.Count;
            var rings = new Ring[count];
            Vector3 tangent = (points[1] - points[0]).normalized;
            Vector3 normal = Vector3.Cross(Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right, tangent).normalized;
            float distance = 0f;
            for (int i = 0; i < count; i++)
            {
                Vector3 before = i > 0 ? (points[i] - points[i - 1]).normalized : Vector3.zero;
                Vector3 after = i < count - 1 ? (points[i + 1] - points[i]).normalized : Vector3.zero;
                Vector3 direction = before + after;
                if (direction.sqrMagnitude > 1e-6f) tangent = direction.normalized;
                // Projecting the previous normal keeps the frame from twisting along the path.
                Vector3 projected = normal - tangent * Vector3.Dot(normal, tangent);
                if (projected.sqrMagnitude < 1e-6f)
                    projected = Vector3.Cross(tangent, Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right);
                normal = projected.normalized;
                if (i > 0) distance += (points[i] - points[i - 1]).magnitude;
                rings[i] = new Ring { centre = points[i], right = normal, forward = Vector3.Cross(tangent, normal), axis = tangent, v = distance };
            }

            bool hollow = inner > 0.0001f;
            float firstLength = (points[1] - points[0]).magnitude;
            float lastLength = (points[count - 1] - points[count - 2]).magnitude;
            float bevel = Mathf.Min((outer - inner) * 0.3f, outer * 0.12f, Mathf.Min(firstLength, lastLength) * 0.4f);

            data.AddStrip(Wall(rings, bevel, outer, 1f), sides);
            if (hollow) data.AddStrip(Wall(rings, bevel, inner, -1f), sides);
            AddRim(data, rings[0], -1f, bevel, outer, inner, hollow, sides);
            AddRim(data, rings[count - 1], 1f, bevel, outer, inner, hollow, sides);
            return data;
        }

        private static Ring[] Wall(Ring[] rings, float bevel, float radius, float side)
        {
            var wall = new Ring[rings.Length];
            int last = rings.Length - 1;
            for (int i = 0; i <= last; i++)
                wall[i] = rings[i].At(i == 0 ? bevel : i == last ? -bevel : 0f, radius, side, 0f);
            return wall;
        }

        private static void AddRim(MeshData data, Ring end, float facing, float bevel, float outer, float inner, bool hollow, int sides)
        {
            const float Diagonal = 0.70710678f;
            float inset = -facing * bevel;
            data.AddStrip(new[]
            {
                end.At(inset, outer, Diagonal, facing * Diagonal),
                end.At(0f, outer - bevel, Diagonal, facing * Diagonal)
            }, sides);
            data.AddStrip(new[]
            {
                end.At(0f, outer - bevel, 0f, facing),
                end.At(0f, hollow ? inner + bevel : 0f, 0f, facing)
            }, sides);
            if (!hollow) return;
            data.AddStrip(new[]
            {
                end.At(0f, inner + bevel, -Diagonal, facing * Diagonal),
                end.At(inset, inner, -Diagonal, facing * Diagonal)
            }, sides);
        }

        internal static MeshData LatheData(Vector2[] source, int sides)
        {
            var data = new MeshData("PipeLab lathe");
            var profile = new List<Vector2>();
            if (source != null)
                foreach (Vector2 p in source)
                {
                    if (!IsFinite(p.x) || !IsFinite(p.y)) continue;
                    var point = new Vector2(Mathf.Max(0f, p.x), p.y);
                    if (profile.Count == 0 || (point - profile[profile.Count - 1]).sqrMagnitude > 1e-10f) profile.Add(point);
                }
            if (profile.Count < 2) return data;
            sides = Mathf.Clamp(sides, 3, 64);

            float area = 0f;
            for (int i = 1; i < profile.Count; i++)
                area += (profile[i].x + profile[i - 1].x) * (profile[i].y - profile[i - 1].y);
            if (area < -1e-9f) profile.Reverse();

            int segments = profile.Count - 1;
            bool closed = (profile[0] - profile[segments]).sqrMagnitude < 1e-10f;
            var normals = new Vector2[segments];
            for (int i = 0; i < segments; i++)
            {
                Vector2 d = (profile[i + 1] - profile[i]).normalized;
                normals[i] = new Vector2(d.y, -d.x);
            }

            float v = 0f;
            for (int i = 0; i < segments; i++)
            {
                Vector2 a = profile[i], b = profile[i + 1];
                if (a.x < 1e-6f && b.x < 1e-6f) continue;
                Vector2 na = Smoothed(normals, i, i > 0 ? i - 1 : closed ? segments - 1 : -1);
                Vector2 nb = Smoothed(normals, i, i < segments - 1 ? i + 1 : closed ? 0 : -1);
                float next = v + (b - a).magnitude;
                data.AddStrip(new[] { LatheRing(a, na, v), LatheRing(b, nb, next) }, sides);
                v = next;
            }
            return data;
        }

        private static Vector2 Smoothed(Vector2[] normals, int index, int neighbour)
        {
            return neighbour >= 0 && Vector2.Dot(normals[index], normals[neighbour]) > SmoothAngleCosine
                ? (normals[index] + normals[neighbour]).normalized : normals[index];
        }

        private static Ring LatheRing(Vector2 point, Vector2 normal, float v)
        {
            return new Ring
            {
                centre = new Vector3(0f, point.y, 0f), right = Vector3.right, forward = Vector3.forward, axis = Vector3.up,
                radius = point.x, radial = normal.x, axial = normal.y, v = v
            };
        }

        internal static MeshData RoundedBoxData(Vector3 size, float radius)
        {
            var data = new MeshData("PipeLab rounded box");
            if (!IsFinite(size)) return data;
            Vector3 half = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)) * 0.5f;
            float smallest = Mathf.Min(half.x, half.y, half.z);
            if (smallest < 0.00005f) return data;
            radius = IsFinite(radius) ? Mathf.Clamp(radius, 0f, smallest * 0.999f) : 0f;
            bool round = radius > 0.00005f;
            // Offsets into the corner that give even 22.5 degree steps up to the 45 degree face edge.
            float[] steps = round ? new[] { 1f, 0.41421356f, 0f } : new[] { 1f };

            for (int axis = 0; axis < 3; axis++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int uAxis = (axis + 1) % 3, vAxis = (axis + 2) % 3;
                    float[] us = Samples(half[uAxis], radius, steps, round);
                    float[] vs = Samples(half[vAxis], radius, steps, round);
                    Vector3 face = Vector3.zero;
                    face[axis] = sign;
                    Vector3 uDirection = Vector3.zero, vDirection = Vector3.zero;
                    uDirection[uAxis] = 1f;
                    vDirection[vAxis] = 1f;
                    int start = data.vertices.Count;
                    foreach (float v in vs)
                        foreach (float u in us)
                        {
                            Vector3 p = Vector3.zero;
                            p[axis] = sign * half[axis];
                            p[uAxis] = u;
                            p[vAxis] = v;
                            Vector3 n = face;
                            if (round)
                            {
                                Vector3 core = Vector3.zero;
                                for (int k = 0; k < 3; k++) core[k] = Mathf.Clamp(p[k], radius - half[k], half[k] - radius);
                                n = (p - core).normalized;
                                p = core + n * radius;
                            }
                            data.AddVertex(p, n, uDirection, vDirection, new Vector2(u + half[uAxis], v + half[vAxis]));
                        }
                    for (int y = 0; y < vs.Length - 1; y++)
                        for (int x = 0; x < us.Length - 1; x++)
                        {
                            int a = start + y * us.Length + x;
                            data.AddTriangle(a, a + 1, a + us.Length + 1);
                            data.AddTriangle(a, a + us.Length + 1, a + us.Length);
                        }
                }
            return data;
        }

        private static float[] Samples(float half, float radius, float[] steps, bool round)
        {
            if (!round) return new[] { -half, half };
            var samples = new float[steps.Length * 2];
            for (int i = 0; i < steps.Length; i++)
            {
                float offset = half - radius + radius * steps[i];
                samples[i] = -offset;
                samples[samples.Length - 1 - i] = offset;
            }
            return samples;
        }

        internal struct Ring
        {
            public Vector3 centre, right, forward, axis;
            public float radius, radial, axial, v;

            public Ring At(float along, float newRadius, float radialNormal, float axialNormal)
            {
                Ring ring = this;
                ring.centre += axis * along;
                ring.radius = newRadius;
                ring.radial = radialNormal;
                ring.axial = axialNormal;
                // Rim faces have no length of their own, so spread V by radius as well.
                ring.v += along + (axialNormal != 0f ? newRadius : 0f);
                return ring;
            }
        }

        /// <summary>Plain vertex data, so geometry can be combined and checked without the engine.</summary>
        internal sealed class MeshData
        {
            public readonly List<Vector3> vertices = new List<Vector3>();
            public readonly List<Vector3> normals = new List<Vector3>();
            public readonly List<Vector4> tangents = new List<Vector4>();
            public readonly List<Vector2> uvs = new List<Vector2>();
            public readonly List<int> triangles = new List<int>();
            private readonly string name;

            public MeshData(string name) { this.name = name; }

            public void AddVertex(Vector3 position, Vector3 normal, Vector3 uDirection, Vector3 vDirection, Vector2 uv)
            {
                Vector3 tangent = uDirection - normal * Vector3.Dot(uDirection, normal);
                if (tangent.sqrMagnitude < 1e-8f) tangent = Vector3.Cross(normal, vDirection);
                if (tangent.sqrMagnitude < 1e-8f) tangent = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right);
                tangent.Normalize();
                float handedness = Vector3.Dot(Vector3.Cross(normal, tangent), vDirection) < 0f ? -1f : 1f;
                vertices.Add(position);
                normals.Add(normal);
                tangents.Add(new Vector4(tangent.x, tangent.y, tangent.z, handedness));
                uvs.Add(uv);
            }

            /// <summary>Adds a triangle facing the way its vertex normals point, and drops slivers.</summary>
            public void AddTriangle(int a, int b, int c)
            {
                Vector3 cross = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                if (cross.sqrMagnitude < 1e-18f) return;
                bool flip = Vector3.Dot(cross, normals[a] + normals[b] + normals[c]) < 0f;
                triangles.Add(a);
                triangles.Add(flip ? c : b);
                triangles.Add(flip ? b : c);
            }

            public void AddStrip(Ring[] rings, int sides)
            {
                int start = vertices.Count;
                for (int r = 0; r < rings.Length; r++)
                {
                    Ring ring = rings[r];
                    Ring from = rings[Mathf.Max(0, r - 1)], to = rings[Mathf.Min(rings.Length - 1, r + 1)];
                    for (int s = 0; s <= sides; s++)
                    {
                        float angle = s % sides * Mathf.PI * 2f / sides;
                        float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                        Vector3 outward = ring.right * cos + ring.forward * sin;
                        Vector3 around = ring.forward * cos - ring.right * sin;
                        Vector3 normal = (outward * ring.radial + ring.axis * ring.axial).normalized;
                        Vector3 along = to.centre + (to.right * cos + to.forward * sin) * to.radius
                                      - from.centre - (from.right * cos + from.forward * sin) * from.radius;
                        if (to.v < from.v) along = -along;
                        AddVertex(ring.centre + outward * ring.radius, normal, around, along, new Vector2((float)s / sides, ring.v));
                    }
                }
                int stride = sides + 1;
                for (int r = 0; r < rings.Length - 1; r++)
                    for (int s = 0; s < sides; s++)
                    {
                        int a = start + r * stride + s;
                        AddTriangle(a, a + 1, a + stride + 1);
                        AddTriangle(a, a + stride + 1, a + stride);
                    }
            }

            public void Append(MeshData other, Vector3 offset)
            {
                int start = vertices.Count;
                foreach (Vector3 vertex in other.vertices) vertices.Add(vertex + offset);
                normals.AddRange(other.normals);
                tangents.AddRange(other.tangents);
                uvs.AddRange(other.uvs);
                foreach (int index in other.triangles) triangles.Add(start + index);
            }

            public Mesh ToMesh()
            {
                var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
                if (vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetTangents(tangents);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
