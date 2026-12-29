using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PipeLab.Integration
{
    /// <summary>
    /// Streams from taps, open ends and bursts. All share one mesh and one material; the shader works out the shape,
    /// so a running stream costs nothing here. Streams start, change and stop gradually. Positions are in content units.
    /// </summary>
    internal sealed class PipeLabWater
    {
        public const int MaxStreams = 16;

        private const float Gravity = 6f;           // GRAVITY in PipeLabStream.shader
        private const float LongestFall = 2.5f;
        private const float FadeSeconds = 0.8f;
        private const int Rings = 96, Sides = 10, LooseDrops = 22, SplashDrops = 14;

        private static readonly int OriginId = Shader.PropertyToID("_StreamOrigin");
        private static readonly int VelocityId = Shader.PropertyToID("_StreamVelocity");
        private static readonly int StateId = Shader.PropertyToID("_StreamState");

        public struct Shape
        {
            public Vector3 origin, velocity;
            public float radius, spread, floor;
        }

        private sealed class Stream
        {
            public string key;
            public MeshRenderer renderer;
            public MaterialPropertyBlock block;
            public Shape now, target;
            public float start, stop, landing;       // stop 0: running
            public bool wanted, settled;
        }

        private readonly List<Stream> streams = new List<Stream>();
        private readonly Transform parent;
        private Material material;
        private Mesh mesh;
        private bool unavailable;

        public PipeLabWater(Transform parent) => this.parent = parent;

        /// <summary>The clock of all water effects, in seconds. Never zero, because zero means "not running".</summary>
        public static float Clock => Time.time + 1f;

        public bool Running { get; private set; }

        /// <summary>Call before a new round of <see cref="Want"/>; streams not asked for again are stopped by <see cref="End"/>.</summary>
        public void Begin()
        {
            foreach (Stream stream in streams) stream.wanted = false;
        }

        public void Want(string key, Shape shape, float delay)
        {
            Stream stream = null;
            foreach (Stream candidate in streams)
                if (candidate.key == key && candidate.stop == 0f) { stream = candidate; break; }
            if (stream != null && (stream.target.origin - shape.origin).sqrMagnitude > 0.0025f)
            {
                // The port has moved. The old stream finishes where it was.
                stream.stop = Clock;
                Apply(stream);
                stream = null;
                delay = 0f;
            }
            if (stream == null)
            {
                stream = Free();
                if (stream == null) return;
                stream.key = key;
                stream.start = Clock + delay;
                stream.stop = 0f;
                stream.now = shape;
                stream.settled = false;
                stream.renderer.enabled = true;
            }
            stream.wanted = true;
            stream.target = shape;
            stream.settled = false;
        }

        public void End()
        {
            foreach (Stream stream in streams)
            {
                if (stream.wanted || stream.stop != 0f || !stream.renderer.enabled) continue;
                stream.stop = Mathf.Max(Clock, stream.start);
                Apply(stream);
            }
        }

        /// <summary>Removes everything at once, for when the project is closed.</summary>
        public void Clear()
        {
            foreach (Stream stream in streams)
            {
                stream.key = null;
                stream.stop = 1f;
                if (stream.renderer != null) stream.renderer.enabled = false;
            }
            Running = false;
        }

        public void Tick()
        {
            Running = false;
            for (int i = 0; i < streams.Count; i++)
            {
                Stream stream = streams[i];
                if (stream.renderer == null || !stream.renderer.enabled) continue;
                Running = true;
                if (stream.stop != 0f)
                {
                    if (Clock > stream.stop + stream.landing + FadeSeconds) stream.renderer.enabled = false;
                    continue;
                }
                if (stream.settled) continue;
                float step = 1f - Mathf.Exp(-6f * Time.deltaTime);
                stream.now.origin = stream.target.origin;
                stream.now.floor = stream.target.floor;
                stream.now.velocity = Vector3.Lerp(stream.now.velocity, stream.target.velocity, step);
                stream.now.radius = Mathf.Lerp(stream.now.radius, stream.target.radius, step);
                stream.now.spread = Mathf.Lerp(stream.now.spread, stream.target.spread, step);
                if ((stream.now.velocity - stream.target.velocity).sqrMagnitude < 0.0001f &&
                    Mathf.Abs(stream.now.radius - stream.target.radius) < 0.0005f)
                {
                    stream.now = stream.target;
                    stream.settled = true;
                }
                Apply(stream);
            }
        }

        public void Dispose()
        {
            if (mesh != null) Object.Destroy(mesh);
            if (material != null) Object.Destroy(material);
        }

        /// <summary>Seconds until water with this shape reaches the floor.</summary>
        public static float Landing(Shape shape)
        {
            float height = Mathf.Max(0f, shape.origin.y - shape.floor);
            float up = shape.velocity.y;
            return Mathf.Clamp((up + Mathf.Sqrt(up * up + 2f * Gravity * height)) / Gravity, 0.05f, LongestFall);
        }

        public static Vector3 LandingPoint(Shape shape)
        {
            Vector3 point = shape.origin + shape.velocity * Landing(shape);
            point.y = shape.floor;
            return point;
        }

        private void Apply(Stream stream)
        {
            Shape shape = stream.now;
            stream.landing = Landing(shape);
            stream.block.SetVector(OriginId, new Vector4(shape.origin.x, shape.origin.y, shape.origin.z, shape.radius));
            stream.block.SetVector(VelocityId, new Vector4(shape.velocity.x, shape.velocity.y, shape.velocity.z, stream.landing));
            stream.block.SetVector(StateId, new Vector4(stream.start, stream.stop, shape.spread, shape.floor));
            stream.renderer.SetPropertyBlock(stream.block);

            // The mesh is shaped on the GPU, so culling has to be told where it ends up.
            var bounds = new Bounds(shape.origin, Vector3.one * 0.2f);
            bounds.Encapsulate(LandingPoint(shape));
            float rise = Mathf.Max(0f, shape.velocity.y);
            bounds.Encapsulate(shape.origin + Vector3.up * (rise * rise / (2f * Gravity)));
            bounds.Expand(1.8f + shape.spread * stream.landing * 3f);
            stream.renderer.localBounds = bounds;
        }

        private Stream Free()
        {
            foreach (Stream stream in streams)
                if (!stream.renderer.enabled) return stream;
            if (streams.Count >= MaxStreams || unavailable) return null;
            if (material == null)
            {
                Shader shader = PipeLabGraphics.PartShader != null ? PipeLabGraphics.LoadShader("PipeLabStream") : null;
                if (shader == null) { unavailable = true; return null; }
                material = new Material(shader) { name = "PipeLab stream", enableInstancing = true };
                mesh = BuildMesh();
            }
            var item = new GameObject("Water stream");
            item.transform.SetParent(parent, false);
            item.AddComponent<MeshFilter>().sharedMesh = mesh;
            var created = new Stream { renderer = item.AddComponent<MeshRenderer>(), block = new MaterialPropertyBlock() };
            created.renderer.sharedMaterial = material;
            created.renderer.shadowCastingMode = ShadowCastingMode.Off;
            created.renderer.receiveShadows = false;
            created.renderer.enabled = false;
            streams.Add(created);
            return created;
        }

        // See PipeLabStream.shader for what each channel means.
        private static Mesh BuildMesh()
        {
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var numbers = new List<Vector2>();
            var triangles = new List<int>();
            // The ripples first, so that the splash is drawn over them.
            AddQuad(vertices, uv, numbers, triangles, 3f, 0f);
            for (int ring = 0; ring <= Rings; ring++)
                for (int side = 0; side <= Sides; side++)
                {
                    if (ring < Rings && side < Sides)
                    {
                        int a = vertices.Count, b = a + Sides + 1;
                        triangles.Add(a); triangles.Add(b); triangles.Add(a + 1);
                        triangles.Add(a + 1); triangles.Add(b); triangles.Add(b + 1);
                    }
                    vertices.Add(new Vector3((float)ring / Rings, 0f, 0f));
                    uv.Add(new Vector2((float)side / Sides, 0f));
                    numbers.Add(Vector2.zero);
                }
            for (int i = 0; i < LooseDrops; i++) AddQuad(vertices, uv, numbers, triangles, 1f, i);
            for (int i = 0; i < SplashDrops; i++) AddQuad(vertices, uv, numbers, triangles, 2f, i + 100f);

            var mesh = new Mesh { name = "PipeLab stream" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetUVs(1, numbers);
            mesh.SetTriangles(triangles, 0);
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static void AddQuad(List<Vector3> vertices, List<Vector2> uv, List<Vector2> numbers, List<int> triangles, float kind, float number)
        {
            int first = vertices.Count;
            for (int i = 0; i < 4; i++)
            {
                vertices.Add(new Vector3(0f, kind, 0f));
                uv.Add(new Vector2((i & 1) * 2 - 1, (i >> 1) * 2 - 1));
                numbers.Add(new Vector2(number, 0f));
            }
            triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 1);
            triangles.Add(first + 1); triangles.Add(first + 2); triangles.Add(first + 3);
        }
    }
}
