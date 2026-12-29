using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Straight pipes, 90-degree elbows and couplings. Uses the Blender parts in Resources/PipeLab/Models
    /// (sources in ui/blender) and falls back to procedural meshes when a file is missing.
    /// </summary>
    public static class PipeLabPipeModels
    {
        private const string ModelFolder = "PipeLab/Models/";
        // Dimensions of the authored parts; keep in step with blender/pipes.py.
        private const float AuthoredDiameter = 0.25f;
        private const float EndLength = 0.105f;
        private const float ElbowReach = 0.62f;
        private const float FlangeLength = 0.15f;
        private const float UnionLength = 0.144f;

        private const int Sides = 24;
        private const int BendSegments = 12;
        private const float BoreRatio = 0.8f;
        private const float SocketRatio = 1.22f;

        private sealed class Model
        {
            public Mesh mesh;
            public string[] slots;
        }

        // A null entry records a missing file, so it is only looked up once.
        private static readonly Dictionary<string, Model> Models = new Dictionary<string, Model>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => Models.Clear();

        /// <summary>Adds a pipe or elbow under root, in unscaled Unity space, ending exactly on its ports.</summary>
        public static void Build(Transform root, PipeLabComponentDto c)
        {
            if (root == null || c == null) return;
            float diameter = PipeLabMaterials.VisualDiameter(c.diameter);
            Material material = PipeLabMaterials.Get(c.material);
            if (PipeLabFlowGraph.IsBurst(c)) { PipeLabBurstModels.Build(root, c, diameter, material); return; }
            Endpoints(c, out Vector3 start, out Vector3 startOut, out Vector3 end, out Vector3 endOut);
            bool built = c.type == "curved-pipe"
                ? BuildElbow(root, start, startOut, end, endOut, diameter, material)
                : BuildStraight(root, start, end, diameter, material);
            if (!built) BuildProcedural(root, c, diameter * 0.5f, material);
        }

        /// <summary>
        /// Joins two port positions: a union for short gaps, or a flanged spool for longer ones.
        /// Coincident points have no direction, so nothing is built; the sockets already meet there.
        /// </summary>
        public static void BuildCoupling(Transform root, Vector3 a, Vector3 b, float diameter)
        {
            if (root == null || !PipeLabMeshes.IsFinite(a) || !PipeLabMeshes.IsFinite(b)) return;
            Vector3 delta = b - a;
            float gap = delta.magnitude;
            if (gap < 0.001f) return;
            diameter = PipeLabMaterials.VisualDiameter(diameter);
            float k = diameter / AuthoredDiameter;
            Vector3 middle = (a + b) * 0.5f;
            Quaternion along = Quaternion.FromToRotation(Vector3.right, delta / gap);
            Material steel = PipeLabMaterials.Get("Steel");

            if (gap < FlangeLength * k)
            {
                Model union = Load("coupling_union", UnionLength);
                if (union != null)
                {
                    Add(root, "Coupling union", union, steel, middle, along, new Vector3(Mathf.Max(k, gap / UnionLength), k, k));
                    return;
                }
            }
            else
            {
                Model flange = Load("coupling_flange", FlangeLength), spool = Load("pipe_middle", 1f);
                if (flange != null && spool != null)
                {
                    Add(root, "Coupling pipe", spool, steel, middle, along, new Vector3(gap, k, k));
                    Add(root, "Coupling flange", flange, steel, middle, along, Vector3.one * k);
                    return;
                }
            }
            BuildProceduralCoupling(root, a, b, diameter * 0.5f);
        }

        /// <summary>One authored socket at a port, at most longest long. Returns its length, or 0 when the file is missing.</summary>
        internal static float AddEndCap(Transform root, string name, Vector3 port, Vector3 inward, float diameter, float longest, Material material)
        {
            Model cap = Load("pipe_end", EndLength);
            if (cap == null) return 0f;
            float k = diameter / AuthoredDiameter, socket = Mathf.Min(k, longest / EndLength);
            Add(root, name, cap, material, port, Quaternion.FromToRotation(Vector3.right, inward), new Vector3(socket, k, k));
            return EndLength * socket;
        }

        private static bool BuildStraight(Transform root, Vector3 start, Vector3 end, float diameter, Material material)
        {
            Model cap = Load("pipe_end", EndLength), middle = Load("pipe_middle", 1f);
            if (cap == null || middle == null) return false;
            float length = (end - start).magnitude;
            Vector3 direction = (end - start) / length;
            float k = diameter / AuthoredDiameter;
            // Only the middle stretches. The sockets shorten just enough to fit a very short pipe.
            float socket = Mathf.Min(k, length * 0.49f / EndLength);
            var socketScale = new Vector3(socket, k, k);
            Quaternion along = Quaternion.FromToRotation(Vector3.right, direction);
            Add(root, "Inlet socket", cap, material, start, along, socketScale);
            Add(root, "Outlet socket", cap, material, end, Quaternion.FromToRotation(Vector3.right, -direction), socketScale);
            Add(root, "Pipe wall", middle, material, (start + end) * 0.5f, along, new Vector3(length - 2f * EndLength * socket, k, k));
            return true;
        }

        private static bool BuildElbow(Transform root, Vector3 start, Vector3 startOut, Vector3 end, Vector3 endOut,
            float diameter, Material material)
        {
            // Authored for perpendicular ports 0.62 from the corner; other shapes use the swept version.
            Vector3 corner = start - startOut * ElbowReach;
            if (Mathf.Abs(Vector3.Dot(startOut, endOut)) > 0.001f ||
                (corner + endOut * ElbowReach - end).sqrMagnitude > 0.000025f) return false;
            Model elbow = Load(ElbowName(diameter), 0f);
            if (elbow == null) return false;
            // In the model the inlet faces -X and the outlet faces +Z.
            Add(root, "Elbow", elbow, material, corner, Quaternion.LookRotation(endOut, Vector3.Cross(endOut, -startOut)), Vector3.one);
            return true;
        }

        private static string ElbowName(float diameter)
        {
            return diameter < 0.1975f ? "elbow_90_dn15" : diameter < 0.2325f ? "elbow_90_dn20" :
                diameter < 0.28f ? "elbow_90" : diameter < 0.33f ? "elbow_90_dn32" : "elbow_90_dn40";
        }

        private static Model Load(string name, float expectedLength)
        {
            if (Models.TryGetValue(name, out Model model) && (model == null || model.mesh != null)) return model;
            model = null;
            var source = Resources.Load<GameObject>(ModelFolder + name);
            MeshFilter filter = source != null ? source.GetComponentInChildren<MeshFilter>(true) : null;
            if (filter != null && filter.sharedMesh != null)
            {
                Mesh mesh = filter.sharedMesh;
                if (expectedLength > 0f && Mathf.Abs(mesh.bounds.size.x / expectedLength - 1f) > 0.02f)
                    Debug.LogWarning("[PipeLab] " + name + ".fbx has the wrong size; check its import scale. Using the procedural part.");
                else
                {
                    var renderer = filter.GetComponent<MeshRenderer>();
                    Material[] materials = renderer != null ? renderer.sharedMaterials : new Material[0];
                    model = new Model { mesh = mesh, slots = new string[mesh.subMeshCount] };
                    for (int i = 0; i < model.slots.Length; i++)
                        model.slots[i] = i < materials.Length && materials[i] != null ? materials[i].name : "";
                }
            }
            Models[name] = model;
            return model;
        }

        private static void Add(Transform root, string name, Model model, Material body, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            GameObject part = PipeLabMeshes.Part(root, name, model.mesh, body, position, rotation);
            part.transform.localScale = scale;
            if (model.slots.Length < 2) return;
            var materials = new Material[model.slots.Length];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = model.slots[i] == "Rubber" ? PipeLabMaterials.Get("Rubber") : body;
            part.GetComponent<MeshRenderer>().sharedMaterials = materials;
        }

        private static void BuildProcedural(Transform root, PipeLabComponentDto c, float radius, Material material)
        {
            Vector3[] path = Path(c, radius);
            PipeLabMeshes.Part(root, "Pipe wall", PipeLabMeshes.Tube(path, radius, radius * BoreRatio, Sides),
                material, Vector3.zero, Quaternion.identity);
            AddSockets(root, path, radius, material);
        }

        internal static void AddSockets(Transform root, Vector3[] path, float radius, Material material)
        {
            float length = 0f;
            for (int i = 1; i < path.Length; i++) length += (path[i] - path[i - 1]).magnitude;
            float socket = Mathf.Min(SocketLength(radius), length * 0.3f);
            AddSocket(root, "Inlet socket", path[0], path[1] - path[0], radius, socket, material);
            AddSocket(root, "Outlet socket", path[path.Length - 1], path[path.Length - 2] - path[path.Length - 1], radius, socket, material);
        }

        private static void BuildProceduralCoupling(Transform root, Vector3 a, Vector3 b, float radius)
        {
            float gap = (b - a).magnitude;
            Quaternion along = Quaternion.FromToRotation(Vector3.up, (b - a) / gap);
            float thickness = radius * 0.28f;
            Material steel = PipeLabMaterials.Get("Steel");

            // Unit-length tube stretched to fit, so dragging a part never creates new meshes.
            GameObject spool = PipeLabMeshes.Part(root, "Coupling pipe",
                PipeLabMeshes.Tube(new[] { new Vector3(0f, -0.5f, 0f), new Vector3(0f, 0.5f, 0f) }, radius, radius * BoreRatio, Sides),
                steel, (a + b) * 0.5f, along);
            spool.transform.localScale = new Vector3(1f, gap, 1f);
            if (gap < thickness * 4f)
            {
                GameObject union = PipeLabMeshes.Part(root, "Coupling union", UnionMesh(radius), steel, (a + b) * 0.5f, along);
                union.transform.localScale = new Vector3(1f, Mathf.Max(1f, gap / radius), 1f);
                return;
            }
            Mesh flange = FlangeMesh(radius, thickness);
            PipeLabMeshes.Part(root, "Coupling flange", flange, steel, a + along * new Vector3(0f, thickness * 0.5f, 0f), along);
            PipeLabMeshes.Part(root, "Coupling flange", flange, steel, b - along * new Vector3(0f, thickness * 0.5f, 0f), along);
        }

        private static float SocketLength(float radius) => radius * 0.7f;

        private static void AddSocket(Transform root, string name, Vector3 port, Vector3 inward, float radius, float length, Material material)
        {
            if (length < 0.001f || inward.sqrMagnitude < 1e-10f) return;
            // The bore sits just inside the pipe wall, which hides the seam without coplanar faces.
            PipeLabMeshes.Part(root, name,
                PipeLabMeshes.Tube(new[] { Vector3.zero, new Vector3(0f, length, 0f) }, radius * SocketRatio, radius * 0.96f, Sides),
                material, port, Quaternion.FromToRotation(Vector3.up, inward.normalized));
        }

        internal static Vector3[] Path(PipeLabComponentDto c, float radius)
        {
            Endpoints(c, out Vector3 start, out Vector3 startOut, out Vector3 end, out Vector3 endOut);
            return c.type == "curved-pipe" ? BendPath(start, startOut, end, endOut, radius) : new[] { start, end };
        }

        /// <summary>Port positions and outward directions, or sensible defaults when the ports are unusable.</summary>
        internal static void Endpoints(PipeLabComponentDto c, out Vector3 start, out Vector3 startOut, out Vector3 end, out Vector3 endOut)
        {
            bool curved = c.type == "curved-pipe";
            float length = PipeLabMeshes.IsFinite(c.length) ? Mathf.Clamp(c.length, 0.1f, 100f) : 1f;
            start = new Vector3(-length * 0.5f, 0f, 0f);
            end = curved ? new Vector3(0f, 0f, length * 0.5f) : new Vector3(length * 0.5f, 0f, 0f);
            startOut = Vector3.left;
            endOut = curved ? Vector3.forward : Vector3.right;
            if (c.ports != null && c.ports.Length >= 2 && Usable(c.ports[0]) && Usable(c.ports[1]))
            {
                Vector3 first = PipeLabCoordinates.ToUnity(c.ports[0].position);
                Vector3 second = PipeLabCoordinates.ToUnity(c.ports[1].position);
                if ((second - first).sqrMagnitude > 0.0001f)
                {
                    start = first;
                    end = second;
                    startOut = Outward(c.ports[0], first);
                    endOut = Outward(c.ports[1], second);
                }
            }
        }

        private static bool Usable(PipeLabPortDto port)
        {
            return port?.position != null && port.position.Length >= 3 && PipeLabMeshes.IsFinite(PipeLabCoordinates.ToUnity(port.position));
        }

        private static Vector3 Outward(PipeLabPortDto port, Vector3 position)
        {
            Vector3 direction = PipeLabCoordinates.ToUnity(port.vector);
            if (!PipeLabMeshes.IsFinite(direction) || direction.sqrMagnitude < 0.0001f) direction = position;
            return direction.sqrMagnitude < 0.0001f ? Vector3.zero : direction.normalized;
        }

        /// <summary>Straight stubs joined by a circular arc, or a Bezier curve when the port axes do not meet.</summary>
        internal static Vector3[] BendPath(Vector3 start, Vector3 startOut, Vector3 end, Vector3 endOut, float radius)
        {
            var path = new List<Vector3> { start };
            float cosine = Vector3.Dot(startOut, endOut);
            float denominator = 1f - cosine * cosine;
            if (startOut != Vector3.zero && endOut != Vector3.zero && denominator > 0.01f)
            {
                // Closest points of the two port axes, measured inwards from each port.
                Vector3 between = start - end;
                float d = Vector3.Dot(startOut, between), e = Vector3.Dot(endOut, between);
                float s = (d - cosine * e) / denominator;
                float t = (cosine * d - e) / denominator;
                Vector3 cornerA = start - startOut * s, cornerB = end - endOut * t;
                float stub = SocketLength(radius);
                float trim = Mathf.Min(s, t) - stub;
                float halfAngle = Mathf.Acos(Mathf.Clamp(cosine, -1f, 1f)) * 0.5f;
                float bend = trim * Mathf.Tan(halfAngle);
                if (trim > 0f && bend > radius * SocketRatio && (cornerA - cornerB).magnitude < 0.01f)
                {
                    Vector3 corner = (cornerA + cornerB) * 0.5f;
                    Vector3 centre = corner + (startOut + endOut).normalized * (trim / Mathf.Cos(halfAngle));
                    Vector3 from = (corner + startOut * trim - centre).normalized;
                    Vector3 to = (corner + endOut * trim - centre).normalized;
                    Vector3 side = (to - from * Vector3.Dot(from, to)).normalized;
                    float sweep = Mathf.PI - halfAngle * 2f;
                    for (int i = 0; i <= BendSegments; i++)
                    {
                        float angle = sweep * i / BendSegments;
                        path.Add(centre + (from * Mathf.Cos(angle) + side * Mathf.Sin(angle)) * bend);
                    }
                    path.Add(end);
                    return path.ToArray();
                }
            }

            float reach = (end - start).magnitude * 0.5f;
            Vector3 controlA = start - startOut * reach, controlB = end - endOut * reach;
            for (int i = 1; i < BendSegments; i++)
            {
                float t = (float)i / BendSegments, u = 1f - t;
                path.Add(start * (u * u * u) + controlA * (3f * u * u * t) + controlB * (3f * u * t * t) + end * (t * t * t));
            }
            path.Add(end);
            return path.ToArray();
        }

        private static Mesh UnionMesh(float radius)
        {
            var key = new StringBuilder("U");
            PipeLabMeshes.AppendKey(key, radius);
            return PipeLabMeshes.Cached(key.ToString(), () => UnionData(radius));
        }

        private static Mesh FlangeMesh(float radius, float thickness)
        {
            var key = new StringBuilder("F");
            PipeLabMeshes.AppendKey(key, radius, thickness);
            return PipeLabMeshes.Cached(key.ToString(), () => FlangeData(radius, thickness));
        }

        /// <summary>A collar one radius long with a raised lip at each end.</summary>
        internal static PipeLabMeshes.MeshData UnionData(float radius)
        {
            float inner = radius * 1.02f, body = radius * 1.34f, lip = radius * 1.46f, half = radius * 0.5f, edge = radius * 0.04f;
            float shoulder = half - radius * 0.2f;
            return PipeLabMeshes.LatheData(new[]
            {
                new Vector2(inner, -half), new Vector2(lip - edge, -half), new Vector2(lip, -half + edge),
                new Vector2(lip, -shoulder - edge), new Vector2(body, -shoulder), new Vector2(body, shoulder),
                new Vector2(lip, shoulder + edge), new Vector2(lip, half - edge), new Vector2(lip - edge, half),
                new Vector2(inner, half), new Vector2(inner, -half)
            }, Sides);
        }

        /// <summary>A bevelled ring with six through-bolts, combined into one draw call.</summary>
        internal static PipeLabMeshes.MeshData FlangeData(float radius, float thickness)
        {
            float inner = radius * 0.98f, outer = radius * 1.72f, half = thickness * 0.5f, edge = thickness * 0.15f;
            PipeLabMeshes.MeshData data = PipeLabMeshes.LatheData(new[]
            {
                new Vector2(inner, -half), new Vector2(outer - edge, -half), new Vector2(outer, -half + edge),
                new Vector2(outer, half - edge), new Vector2(outer - edge, half), new Vector2(inner, half), new Vector2(inner, -half)
            }, Sides);
            float bolt = radius * 0.13f, reach = half + radius * 0.09f;
            PipeLabMeshes.MeshData boltData = PipeLabMeshes.LatheData(new[]
            {
                new Vector2(0f, -reach), new Vector2(bolt, -reach), new Vector2(bolt, reach), new Vector2(0f, reach)
            }, 6);
            for (int i = 0; i < 6; i++)
            {
                float angle = i * Mathf.PI / 3f;
                data.Append(boltData, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (radius * 1.47f));
            }
            return data;
        }
    }
}
