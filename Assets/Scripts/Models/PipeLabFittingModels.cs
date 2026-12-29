using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PipeLab.Integration
{
    /// <summary>
    /// Valve, tap, tank and gauge models. Uses the Blender models in Resources/PipeLab/Models and falls
    /// back to procedural ones when a file is missing. Geometry ends on the DTO ports, in unscaled Unity local space. Call Build once on an empty root; ApplyState any number of times.
    /// </summary>
    public static class PipeLabFittingModels
    {
        private const string BodyName = "Fitting";
        private const string ValveLeverPath = BodyName + "/Valve lever pivot";
        private const string TapHandlePath = BodyName + "/Tap handle pivot";
        private const string TankLevelPath = BodyName + "/Tank level";
        private const string NeedleFrontPath = BodyName + "/Dial front/Needle pivot";
        private const string NeedleBackPath = BodyName + "/Dial back/Needle pivot";

        private const int Sides = 24;
        private const float PipeRadius = 0.15f; // Website pipe radius for the default 0.25 diameter.
        private const float BoreRadius = 0.115f;
        private const float DialSweep = 270f;
        private const int DialTicks = 11;
        private const int FirstRedTick = 8;

        private static readonly Quaternion AlongX = Quaternion.Euler(0f, 0f, -90f);
        private static readonly Quaternion AlongZ = Quaternion.Euler(90f, 0f, 0f);
        private const string ModelFolder = "PipeLab/Models/";
        private static readonly Dictionary<string, GameObject> Sources = new Dictionary<string, GameObject>();
        private static Mesh normalTicks;
        private static Mesh redTicks;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => Sources.Clear();

        public static void Build(Transform root, PipeLabComponentDto c)
        {
            if (root == null || c == null) return;
            switch (c.type)
            {
                case "valve": if (!LoadedModelValve(root, c)) BuildValve(root, c); break;
                case "tap": if (!LoadedModelTap(root, c)) BuildTap(root, c); break;
                case "tank": if (!LoadedModelTank(root, c)) BuildTank(root, c); break;
                case "custom": if (!LoadedModelGauge(root, c)) BuildGauge(root, c); break;
                default: return;
            }
            ApplyState(root, c);
        }

        /// <summary>Sets handle, needle and level from the DTO. Safe to call repeatedly.</summary>
        public static void ApplyState(Transform root, PipeLabComponentDto c)
        {
            if (root == null || c == null) return;
            switch (c.type)
            {
                case "valve":
                    SetTurn(root.Find(ValveLeverPath), c);
                    break;
                case "tap":
                    SetTurn(root.Find(TapHandlePath), c);
                    break;
                case "tank":
                    // The API has no fill level, so the glass shows pressure against the tank's rating.
                    Transform level = root.Find(TankLevelPath);
                    if (level != null) level.localScale = new Vector3(1f, Mathf.Max(0.04f, PressureRatio(c)), 1f);
                    break;
                case "custom":
                    Quaternion needle = Quaternion.Euler(0f, 0f, DialAngle(PressureRatio(c)));
                    Transform front = root.Find(NeedleFrontPath);
                    Transform back = root.Find(NeedleBackPath);
                    if (front != null) front.localRotation = needle;
                    if (back != null) back.localRotation = needle;
                    break;
            }
        }

        /// <summary>Takes the lever off a valve, for one that burst. The caller owns it afterwards. Null when there is none.</summary>
        internal static Transform DetachLever(Transform root)
        {
            Transform lever = root != null ? root.Find(ValveLeverPath) : null;
            if (lever != null) lever.SetParent(null, false);
            return lever;
        }

        // The handle lies along the pipe when fully open and across it when closed.
        private static void SetTurn(Transform pivot, PipeLabComponentDto c)
        {
            if (pivot == null) return;
            float opening = c.open ? Mathf.Clamp01(c.opening) : 0f;
            pivot.localRotation = Quaternion.Euler(0f, (1f - opening) * 90f, 0f);
        }

        // ---- Blender models ----

        private static bool LoadedModelValve(Transform root, PipeLabComponentDto c)
        {
            if (!TryLoad("valve", out GameObject source, "valve_body", "valve_lever")) return false;
            Transform body = InlineBody(root, c, 0.39f, out float length);
            Transform model = Place(body, source, MaterialFor(c, "Brass"), "Brass");
            float k = Scale(c);
            model.Find("valve_body").localScale = new Vector3(length / 0.78f, k, k);
            Transform lever = ScalePart(model, "valve_lever", k);
            Hinge(body, "Valve lever pivot", lever);
            return true;
        }

        private static bool LoadedModelTap(Transform root, PipeLabComponentDto c)
        {
            if (!TryLoad("tap", out GameObject source, "tap_body", "tap_handle")) return false;
            // Both ports are fixed in space, so the tap keeps one size for every pipe diameter.
            Transform body = Node(root, BodyName, Vector3.zero, Quaternion.identity);
            Transform model = Place(body, source, MaterialFor(c, "Chrome"), "Chrome");
            Hinge(body, "Tap handle pivot", model.Find("tap_handle"));
            return true;
        }

        private static bool LoadedModelTank(Transform root, PipeLabComponentDto c)
        {
            if (!TryLoad("tank", out GameObject source, "tank_body", "tank_nozzle", "tank_level")) return false;
            Transform body = Node(root, BodyName, Vector3.zero, Quaternion.identity);
            Transform model = Place(body, source, MaterialFor(c, "Steel"), "Steel");
            Vector3 port = PortOr(c, 0, TankPort);
            Transform nozzle = model.Find("tank_nozzle");
            nozzle.localPosition = port;
            nozzle.localRotation = TankNozzleYaw(port) * nozzle.localRotation;
            Hinge(body, "Tank level", model.Find("tank_level"));
            return true;
        }

        private static bool LoadedModelGauge(Transform root, PipeLabComponentDto c)
        {
            if (!TryLoad("gauge", out GameObject source, "gauge_body", "gauge_pipe", "gauge_needle_front", "gauge_needle_back")) return false;
            Transform body = InlineBody(root, c, 0.5f, out float length);
            Transform model = Place(body, source, MaterialFor(c, "Steel"), "Steel");
            float k = Scale(c);
            model.Find("gauge_pipe").localScale = new Vector3(length, k, k);
            ScalePart(model, "gauge_body", k);
            // Each needle turns inside a node that faces its viewer, so both use the same angle.
            Transform front = Node(body, "Dial front", Vector3.zero, Quaternion.identity);
            Transform back = Node(body, "Dial back", Vector3.zero, Quaternion.Euler(0f, 180f, 0f));
            Hinge(front, "Needle pivot", ScalePart(model, "gauge_needle_front", k));
            Hinge(back, "Needle pivot", ScalePart(model, "gauge_needle_back", k));
            return true;
        }

        private static bool TryLoad(string name, out GameObject source, params string[] parts)
        {
            if (!Sources.TryGetValue(name, out source))
            {
                source = Resources.Load<GameObject>(ModelFolder + name);
                foreach (string part in parts)
                    if (source != null && source.transform.Find(part) == null)
                    {
                        Debug.LogWarning("[PipeLab] Model " + name + " has no part " + part + "; using the procedural one.");
                        source = null;
                    }
                Sources[name] = source;
            }
            return source != null;
        }

        /// <summary>Instantiates a model. The bodySlot material becomes the component's own; the others match by name.</summary>
        private static Transform Place(Transform parent, GameObject source, Material bodyMaterial, string bodySlot)
        {
            GameObject model = Object.Instantiate(source, parent, false);
            model.name = source.name;
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                Material[] slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                {
                    string slot = slots[i] != null ? slots[i].name : bodySlot;
                    slots[i] = slot == bodySlot ? bodyMaterial : PipeLabMaterials.Get(slot);
                }
                renderer.sharedMaterials = slots;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.gameObject.layer = parent.gameObject.layer;
            }
            return model.transform;
        }

        // Scales a part about the model origin, so it stays attached to a body scaled the same way.
        private static Transform ScalePart(Transform model, string name, float k)
        {
            Transform part = model.Find(name);
            part.localScale *= k;
            part.localPosition *= k;
            return part;
        }

        // Puts a part under a pivot at its own origin whose axes match the parent, whatever axes the import used.
        private static void Hinge(Transform parent, string name, Transform part)
        {
            Transform pivot = Node(parent, name, parent.InverseTransformPoint(part.position), Quaternion.identity);
            part.SetParent(pivot, true);
        }

        private static readonly Vector3 TankPort = new Vector3(0.59f, 0.25f, 0f);

        private static Quaternion TankNozzleYaw(Vector3 port) =>
            new Vector2(port.x, port.z).sqrMagnitude > 0.0001f
                ? Quaternion.Euler(0f, -Mathf.Atan2(port.z, port.x) * Mathf.Rad2Deg, 0f) : Quaternion.identity;

        // ---- Shared helpers and procedural fallback ----

        private static float PressureRatio(PipeLabComponentDto c) =>
            c.max_pressure > 0f ? Mathf.Clamp01(c.pressure / c.max_pressure) : 0f;

        private static float DialAngle(float ratio) => (0.5f - ratio) * DialSweep;

        private static void BuildValve(Transform root, PipeLabComponentDto c)
        {
            Transform body = InlineBody(root, c, 0.39f, out float length);
            float k = Scale(c);
            float half = length * 0.5f;
            Material metal = MaterialFor(c, "Brass");
            Material steel = PipeLabMaterials.Get("Steel");
            Material red = PipeLabMaterials.Get("HandleRed");

            Pipe(body, "Valve bore", new Vector3(-half, 0f, 0f), new Vector3(half, 0f, 0f), PipeRadius * 0.9f * k, BoreRadius * k, metal);
            Sphere(body, "Valve ball housing", 0.215f * k, metal, Vector3.zero);
            float nut = Mathf.Min(0.15f * k, half * 0.4f);
            for (int side = -1; side <= 1; side += 2)
            {
                Collar(body, "Valve hex end", 0.19f * k, BoreRadius * k, nut, 6, metal, new Vector3(side * (half - nut * 0.5f), 0f, 0f));
                Collar(body, "Valve shoulder", 0.175f * k, BoreRadius * k, 0.03f * k, Sides, metal, new Vector3(side * 0.18f * k, 0f, 0f));
            }

            Cylinder(body, "Valve bonnet", 0.09f * k, 0.14f * k, metal, new Vector3(0f, 0.25f * k, 0f), Quaternion.identity);
            Cylinder(body, "Valve packing nut", 0.07f * k, 0.06f * k, steel, new Vector3(0f, 0.34f * k, 0f), Quaternion.identity);
            Cylinder(body, "Valve stem", 0.032f * k, 0.12f * k, steel, new Vector3(0f, 0.4f * k, 0f), Quaternion.identity);

            Transform lever = Node(body, "Valve lever pivot", new Vector3(0f, 0.43f * k, 0f), Quaternion.identity);
            Cylinder(lever, "Lever hub", 0.065f * k, 0.05f * k, steel, Vector3.zero, Quaternion.identity);
            Box(lever, "Lever arm", new Vector3(0.24f, 0.028f, 0.065f) * k, 0.01f * k, steel, new Vector3(0.13f * k, 0f, 0f));
            Box(lever, "Lever grip", new Vector3(0.3f, 0.055f, 0.09f) * k, 0.024f * k, red, new Vector3(0.36f * k, 0.004f * k, 0f));
        }

        private static void BuildTap(Transform root, PipeLabComponentDto c)
        {
            Transform body = Node(root, BodyName, Vector3.zero, Quaternion.identity);
            Vector3 inlet = PortOr(c, 0, new Vector3(-0.5f, 0f, 0f));
            Vector3 outlet = PortOr(c, 1, new Vector3(0.34f, 0f, -0.23f));
            float k = Scale(c);
            Material metal = MaterialFor(c, "Chrome");
            Material rubber = PipeLabMaterials.Get("Rubber");
            Vector3 inward = -inlet.normalized;

            Pipe(body, "Tap inlet", inlet, Vector3.zero, 0.115f * k, 0.085f * k, metal);
            Quaternion alongInlet = Quaternion.FromToRotation(Vector3.up, inward);
            float collar = 0.09f * k;
            Ring(body, "Tap inlet nut", 0.165f * k, 0.085f * k, collar, 6, metal, inlet + inward * collar * 0.5f, alongInlet);
            Ring(body, "Tap wall flange", 0.2f * k, 0.085f * k, 0.03f * k, Sides, metal, inlet + inward * (collar + 0.015f * k), alongInlet);

            Sphere(body, "Tap valve body", 0.15f * k, metal, Vector3.zero);
            Cylinder(body, "Tap bonnet", 0.085f * k, 0.12f * k, metal, new Vector3(0f, 0.18f * k, 0f), Quaternion.identity);
            Cylinder(body, "Tap stem", 0.03f * k, 0.1f * k, metal, new Vector3(0f, 0.28f * k, 0f), Quaternion.identity);

            // The spout arches over and comes down onto the outlet port.
            float arch = 0.17f * k;
            Vector3 p1 = outlet * 0.35f + Vector3.up * arch;
            Vector3 p2 = outlet + Vector3.up * arch * 1.25f;
            const int steps = 12;
            var path = new Vector3[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps, u = 1f - t;
                path[i] = 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * outlet;
            }
            PipeLabMeshes.Part(body, "Tap spout", PipeLabMeshes.Tube(path, 0.07f * k, 0.05f * k, 18), metal, Vector3.zero, Quaternion.identity);
            Quaternion alongTip = Quaternion.FromToRotation(Vector3.up, (outlet - p2).normalized);
            Ring(body, "Tap aerator", 0.083f * k, 0.05f * k, 0.05f * k, Sides, rubber,
                outlet + (p2 - outlet).normalized * 0.025f * k, alongTip);

            Transform handle = Node(body, "Tap handle pivot", new Vector3(0f, 0.34f * k, 0f), Quaternion.identity);
            Cylinder(handle, "Tap handle hub", 0.06f * k, 0.06f * k, metal, Vector3.zero, Quaternion.identity);
            Box(handle, "Tap handle paddle", new Vector3(0.34f, 0.045f, 0.075f) * k, 0.02f * k,
                PipeLabMaterials.Get("HandleBlue"), new Vector3(0.05f * k, 0.03f * k, 0f));
        }

        private static void BuildTank(Transform root, PipeLabComponentDto c)
        {
            Transform body = Node(root, BodyName, Vector3.zero, Quaternion.identity);
            const float radius = 0.42f, wallBottom = -0.2f, wallTop = 0.72f, dome = 0.17f, footY = -0.5f;
            Vector3 port = PortOr(c, 0, TankPort);
            Material metal = MaterialFor(c, "Steel");
            Material trim = PipeLabMaterials.Get("Chrome");
            Material dark = PipeLabMaterials.Get("Rubber");

            const int arc = 6;
            var shell = new Vector2[(arc + 1) * 2];
            for (int i = 0; i <= arc; i++)
            {
                float a = i / (float)arc * Mathf.PI * 0.5f;
                float r = i == 0 ? 0f : radius * Mathf.Sin(a);
                shell[i] = new Vector2(r, wallBottom - dome * Mathf.Cos(a));
                shell[shell.Length - 1 - i] = new Vector2(r, wallTop + dome * Mathf.Cos(a));
            }
            PipeLabMeshes.Part(body, "Tank shell", PipeLabMeshes.Lathe(shell, 40), metal, Vector3.zero, Quaternion.identity);
            Ring(body, "Tank lower seam", radius + 0.014f, radius - 0.02f, 0.035f, 40, trim, new Vector3(0f, wallBottom, 0f), Quaternion.identity);
            Ring(body, "Tank upper seam", radius + 0.014f, radius - 0.02f, 0.035f, 40, trim, new Vector3(0f, wallTop, 0f), Quaternion.identity);
            Cylinder(body, "Tank filler neck", 0.1f, 0.1f, trim, new Vector3(0f, wallTop + dome + 0.03f, 0f), Quaternion.identity);
            Cylinder(body, "Tank filler cap", 0.13f, 0.05f, dark, new Vector3(0f, wallTop + dome + 0.1f, 0f), Quaternion.identity);

            Vector3 flat = new Vector3(port.x, 0f, port.z);
            Vector3 outward = flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector3.right;
            for (int i = 0; i < 4; i++)
            {
                // Legs sit at 45 degrees to the nozzle so they never cross it.
                Vector3 direction = Quaternion.Euler(0f, 45f + i * 90f, 0f) * outward;
                Vector3 foot = direction * 0.34f;
                float top = wallBottom + 0.04f;
                Cylinder(body, "Tank leg", 0.035f, top - footY, metal, foot + Vector3.up * (top + footY) * 0.5f, Quaternion.identity);
                Cylinder(body, "Tank foot", 0.07f, 0.025f, dark, foot + Vector3.up * (footY + 0.0125f), Quaternion.identity);
            }

            // A side elbow leaves the wall and turns up; its opening is the port.
            const float bend = 0.15f, outer = 0.133f, bore = 0.11f;
            const int steps = 6;
            var path = new Vector3[steps + 3];
            path[0] = new Vector3(-0.23f, -0.19f, 0f);
            for (int i = 0; i <= steps; i++)
            {
                float a = i / (float)steps * Mathf.PI * 0.5f;
                path[i + 1] = new Vector3(bend * (Mathf.Sin(a) - 1f), -0.04f - bend * Mathf.Cos(a), 0f);
            }
            path[steps + 2] = Vector3.zero;
            Transform nozzle = Node(body, "Tank nozzle", port, TankNozzleYaw(port));
            PipeLabMeshes.Part(nozzle, "Tank elbow", PipeLabMeshes.Tube(path, outer, bore, 20), metal, Vector3.zero, Quaternion.identity);
            Ring(nozzle, "Tank nozzle pad", 0.185f, bore, 0.05f, Sides, metal, new Vector3(-0.18f, -0.19f, 0f), AlongX);
            Ring(nozzle, "Tank nozzle collar", 0.163f, bore, 0.045f, Sides, trim, new Vector3(0f, -0.0225f, 0f), Quaternion.identity);

            const float glassBottom = 0f, glassHeight = 0.56f;
            Vector3 side = Quaternion.Euler(0f, 90f, 0f) * outward;
            Vector3 glass = side * (radius + 0.075f);
            Quaternion radial = Quaternion.FromToRotation(Vector3.up, side);
            for (int i = 0; i < 2; i++)
            {
                Vector3 at = Vector3.up * (glassBottom + i * glassHeight);
                Cylinder(body, "Sight glass arm", 0.022f, 0.12f, trim, at + side * (radius + 0.035f), radial);
                Cylinder(body, "Sight glass fitting", 0.045f, 0.05f, trim, at + glass, Quaternion.identity);
            }
            Cylinder(body, "Sight glass", 0.034f, glassHeight, PipeLabMaterials.Get("Glass"),
                glass + Vector3.up * (glassBottom + glassHeight * 0.5f), Quaternion.identity);
            Transform level = Node(body, "Tank level", glass + Vector3.up * glassBottom, Quaternion.identity);
            Cylinder(level, "Tank level water", 0.024f, glassHeight, PipeLabMaterials.Get("Water"),
                Vector3.up * glassHeight * 0.5f, Quaternion.identity);
        }

        private static void BuildGauge(Transform root, PipeLabComponentDto c)
        {
            Transform body = InlineBody(root, c, 0.5f, out float length);
            float k = Scale(c);
            float half = length * 0.5f;
            Material metal = MaterialFor(c, "Steel");
            Material brass = PipeLabMaterials.Get("Brass");
            float nut = Mathf.Min(0.12f * k, half * 0.4f);

            Pipe(body, "Gauge pipe", new Vector3(-half, 0f, 0f), new Vector3(half, 0f, 0f), PipeRadius * 0.9f * k, BoreRadius * k, metal);
            for (int side = -1; side <= 1; side += 2)
                Collar(body, "Gauge end collar", 0.18f * k, BoreRadius * k, nut, Sides, metal, new Vector3(side * (half - nut * 0.5f), 0f, 0f));
            Collar(body, "Gauge tee", 0.165f * k, BoreRadius * k, 0.2f * k, Sides, brass, Vector3.zero);
            Cylinder(body, "Gauge stem", 0.05f * k, 0.18f * k, brass, new Vector3(0f, 0.21f * k, 0f), Quaternion.identity);
            Ring(body, "Gauge stem nut", 0.075f * k, 0.03f * k, 0.06f * k, 6, brass, new Vector3(0f, 0.22f * k, 0f), Quaternion.identity);

            Vector3 centre = new Vector3(0f, 0.53f * k, 0f);
            var profile = new[]
            {
                new Vector2(0f, -0.045f) * k, new Vector2(0.225f, -0.045f) * k, new Vector2(0.23f, -0.075f) * k,
                new Vector2(0.255f, -0.075f) * k, new Vector2(0.265f, -0.06f) * k, new Vector2(0.265f, 0.06f) * k,
                new Vector2(0.255f, 0.075f) * k, new Vector2(0.23f, 0.075f) * k, new Vector2(0.225f, 0.045f) * k,
                new Vector2(0f, 0.045f) * k
            };
            PipeLabMeshes.Part(body, "Gauge case", PipeLabMeshes.Lathe(profile, 36), PipeLabMaterials.Get("Chrome"), centre, AlongZ);
            // Both sides are readable, because people walk around the table.
            BuildDial(body, "Dial front", centre, Quaternion.identity, k);
            BuildDial(body, "Dial back", centre, Quaternion.Euler(0f, 180f, 0f), k);
        }

        // Local axes match UI space: X right, Y up, viewer on the -Z side.
        private static void BuildDial(Transform body, string name, Vector3 centre, Quaternion rotation, float k)
        {
            Transform dial = Node(body, name, centre, rotation);
            dial.localScale = Vector3.one * k;
            Cylinder(dial, "Dial face", 0.224f, 0.01f, PipeLabMaterials.Get("DialFace"), new Vector3(0f, 0f, -0.047f), AlongZ);
            EnsureTickMeshes();
            Vector3 tickPosition = new Vector3(0f, 0f, -0.0535f);
            PipeLabMeshes.Part(dial, "Dial ticks", normalTicks, PipeLabMaterials.Get("Rubber"), tickPosition, Quaternion.identity);
            PipeLabMeshes.Part(dial, "Dial red ticks", redTicks, PipeLabMaterials.Get("HandleRed"), tickPosition, Quaternion.identity);
            Transform needle = Node(dial, "Needle pivot", new Vector3(0f, 0f, -0.061f), Quaternion.identity);
            Box(needle, "Needle", new Vector3(0.014f, 0.2f, 0.005f), 0.002f, PipeLabMaterials.Get("HandleRed"), new Vector3(0f, 0.065f, 0f));
            Cylinder(needle, "Needle cap", 0.022f, 0.012f, PipeLabMaterials.Get("Rubber"), Vector3.zero, AlongZ);
        }

        private static void EnsureTickMeshes()
        {
            if (normalTicks == null) normalTicks = TickMesh("PipeLab dial ticks", 0, FirstRedTick);
            if (redTicks == null) redTicks = TickMesh("PipeLab dial red ticks", FirstRedTick, DialTicks);
        }

        private static Mesh TickMesh(string name, int first, int end)
        {
            int count = end - first;
            var vertices = new Vector3[count * 4];
            var normals = new Vector3[count * 4];
            var triangles = new int[count * 6];
            for (int i = 0; i < count; i++)
            {
                int tick = first + i, v = i * 4, t = i * 6;
                bool major = tick % 5 == 0;
                float inner = major ? 0.155f : 0.175f, half = major ? 0.006f : 0.004f;
                Quaternion turn = Quaternion.Euler(0f, 0f, DialAngle(tick / (DialTicks - 1f)));
                vertices[v] = turn * new Vector3(-half, inner, 0f);
                vertices[v + 1] = turn * new Vector3(-half, 0.208f, 0f);
                vertices[v + 2] = turn * new Vector3(half, 0.208f, 0f);
                vertices[v + 3] = turn * new Vector3(half, inner, 0f);
                for (int n = 0; n < 4; n++) normals[v + n] = Vector3.back;
                triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 2;
                triangles[t + 3] = v; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
            }
            var mesh = new Mesh { name = name, vertices = vertices, normals = normals, triangles = triangles };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Creates a body whose X axis runs from the first port to the second, centred between them.</summary>
        private static Transform InlineBody(Transform root, PipeLabComponentDto c, float defaultHalf, out float length)
        {
            Vector3 a = PortOr(c, 0, new Vector3(-defaultHalf, 0f, 0f));
            Vector3 b = PortOr(c, 1, new Vector3(defaultHalf, 0f, 0f));
            Vector3 axis = b - a;
            length = axis.magnitude;
            if (length < 0.01f)
            {
                axis = Vector3.right;
                length = defaultHalf * 2f;
            }
            Vector3 forward = Vector3.Cross(axis, Vector3.up);
            Quaternion rotation = forward.sqrMagnitude > 0.0001f * length * length
                ? Quaternion.LookRotation(forward, Vector3.up) * TiltAboutZ(axis)
                : Quaternion.FromToRotation(Vector3.right, axis);
            return Node(root, BodyName, (a + b) * 0.5f, rotation);
        }

        private static Quaternion TiltAboutZ(Vector3 axis) =>
            Quaternion.Euler(0f, 0f, Mathf.Atan2(axis.y, new Vector2(axis.x, axis.z).magnitude) * Mathf.Rad2Deg);

        private static Vector3 PortOr(PipeLabComponentDto c, int index, Vector3 fallback)
        {
            if (c.ports == null || c.ports.Length <= index) return fallback;
            float[] position = c.ports[index]?.position;
            return position != null && position.Length >= 3 ? PipeLabCoordinates.ToUnity(position) : fallback;
        }

        private static float Scale(PipeLabComponentDto c) => PipeLabMaterials.VisualDiameter(c.diameter) / 0.25f;

        private static Material MaterialFor(PipeLabComponentDto c, string fallback) =>
            PipeLabMaterials.Get(string.IsNullOrWhiteSpace(c.material) ? fallback : c.material);

        private static Transform Node(Transform parent, string name, Vector3 position, Quaternion rotation)
        {
            Transform node = new GameObject(name).transform;
            node.SetParent(parent, false);
            node.localPosition = position;
            node.localRotation = rotation;
            return node;
        }

        private static void Pipe(Transform parent, string name, Vector3 from, Vector3 to, float outer, float inner, Material material) =>
            PipeLabMeshes.Part(parent, name, PipeLabMeshes.Tube(new[] { from, to }, outer, inner, Sides), material, Vector3.zero, Quaternion.identity);

        private static void Collar(Transform parent, string name, float outer, float inner, float length, int sides, Material material, Vector3 position) =>
            Ring(parent, name, outer, inner, length, sides, material, position, AlongX);

        // A short hollow tube centred on its position, with its axis along local Y.
        private static void Ring(Transform parent, string name, float outer, float inner, float length, int sides, Material material, Vector3 position, Quaternion rotation)
        {
            Vector3 end = Vector3.up * length * 0.5f;
            PipeLabMeshes.Part(parent, name, PipeLabMeshes.Tube(new[] { -end, end }, outer, inner, sides), material, position, rotation);
        }

        private static void Cylinder(Transform parent, string name, float radius, float height, Material material, Vector3 position, Quaternion rotation)
        {
            float bevel = Mathf.Min(radius, height) * 0.12f, half = height * 0.5f;
            var profile = new[]
            {
                new Vector2(0f, -half), new Vector2(radius - bevel, -half), new Vector2(radius, -half + bevel),
                new Vector2(radius, half - bevel), new Vector2(radius - bevel, half), new Vector2(0f, half)
            };
            PipeLabMeshes.Part(parent, name, PipeLabMeshes.Lathe(profile, Sides), material, position, rotation);
        }

        private static void Sphere(Transform parent, string name, float radius, Material material, Vector3 position)
        {
            const int steps = 12;
            var profile = new Vector2[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float a = i / (float)steps * Mathf.PI;
                profile[i] = new Vector2(i == 0 || i == steps ? 0f : radius * Mathf.Sin(a), -radius * Mathf.Cos(a));
            }
            PipeLabMeshes.Part(parent, name, PipeLabMeshes.Lathe(profile, Sides), material, position, Quaternion.identity);
        }

        private static void Box(Transform parent, string name, Vector3 size, float radius, Material material, Vector3 position) =>
            PipeLabMeshes.Part(parent, name, PipeLabMeshes.RoundedBox(size, radius), material, position, Quaternion.identity);
    }
}
