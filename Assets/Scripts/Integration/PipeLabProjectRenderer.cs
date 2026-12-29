using System;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit.Input;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;

namespace PipeLab.Integration
{
    /// <summary>
    /// Shows the shared project. Every view lives under <see cref="ContentRoot"/>, whose local units are
    /// website units; the root's own scale turns the network into a tabletop model. The project origin
    /// used for a project is fixed when it is first shown, so editing one part never moves the others.
    /// </summary>
    public sealed class PipeLabProjectRenderer : MonoBehaviour
    {
        private const float GroundHeight = 0.2f;        // the height the website places parts at
        private const float HoldDelay = 0.25f;          // a tap on a part locks it briefly; its water should not blink

        private static readonly string[] BurstKeys = { ":body", ":body left", ":body right" };
        private static readonly int FlowId = Shader.PropertyToID("_PipeLabFlow");
        private static readonly int FlowStartId = Shader.PropertyToID("_PipeLabFlowStart");
        private static readonly int FlowShapeId = Shader.PropertyToID("_PipeLabFlowShape");

        [SerializeField] private PipeLabProjectClient projectClient;
        [SerializeField] private Transform contentRoot;
        [Header("First placement")]
        // HoloLens 2 shows about 43 x 29 degrees. The network stays inside this, with a margin.
        [SerializeField, Range(5f, 40f), Tooltip("Degrees from the middle of the view to the left and right edge of the network.")]
        private float headsetHalfWidth = 18f;
        [SerializeField, Range(5f, 40f), Tooltip("Degrees from the middle of the view to the top and bottom of the network.")]
        private float headsetHalfHeight = 12f;
        [SerializeField, Min(0.1f)] private float desktopWidth = 0.8f;
        [SerializeField, Min(0.1f)] private float maxDepth = 0.6f;
        [SerializeField, Min(0.1f)] private float maxHeight = 0.4f;
        [SerializeField, Min(0.3f), Tooltip("Metres from the eyes to the middle of the network.")]
        private float viewDistance = 1f;

        private sealed class PartView
        {
            public string id;
            public GameObject root;
            public Transform model;
            public BoxCollider collider;
            public Renderer[] renderers;
            public string shapeKey;
            public PipeLabComponentDto dto;
            public GameObject marker;
            public bool failed;
            public float top;
            public Vector4 shadowers = PipeLabShadows.None;
            // Water inside the part, as the part shader wants it. The W of flowStart is minus the stop time once stopped.
            public Vector4 flow, flowStart, flowShape;
            public float heldSince = -1f;
            public bool held;
            public PipeLabDebris debris;
            public bool burstNow;           // since the last update, so its pieces still have to fly
        }

        private sealed class LinkView
        {
            public GameObject root;
            public string shapeKey;
            public PipeLabConnectionDto dto;
            public bool visible;
        }

        private readonly Dictionary<string, PartView> parts = new Dictionary<string, PartView>(StringComparer.Ordinal);
        private readonly Dictionary<string, LinkView> links = new Dictionary<string, LinkView>(StringComparer.Ordinal);
        private readonly List<LinkView> linkList = new List<LinkView>();
        private readonly HashSet<string> sealedJoints = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> activeIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> staleIds = new List<string>();
        private readonly List<Material> rendererMaterials = new List<Material>();
        private readonly HashSet<Material> instrumentMaterials = new HashSet<Material>();
        private MaterialPropertyBlock tintBlock;
        private Transform effectsRoot;
        private PipeLabWater water;
        private int waterSpots;
        private bool flowing;
        private string selectedComponentId;
        private int lastSelectFrame = -1;
        private string framedProjectId;
        private Vector3 origin;                   // Unity-space project point at the content root
        private bool layoutDirty;
        private PipeLabStage stage;
        private bool stageTried;
        private readonly PipeLabShadows shadows = new PipeLabShadows();
        private MaterialPropertyBlock shadowBlock;
        private bool shadowsCurrent;
        private float lastShadowTime;
        private Quaternion shadowRotation;
        private bool effectsActive;

        public string SelectedComponentId => selectedComponentId;
        public Transform ContentRoot { get { EnsureContentRoot(); return contentRoot; } }

        /// <summary>Project point, in Unity space, that the content root stands on.</summary>
        public Vector3 ContentOrigin => origin;

        /// <summary>Metres per website unit. This is the content root's own scale.</summary>
        public float WorldScale
        {
            get => ContentRoot.localScale.x;
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) return;
                ContentRoot.localScale = Vector3.one * Mathf.Clamp(value, 0.01f, 5f);
            }
        }

        public event Action<PipeLabComponentDto> ComponentSelected;
        /// <summary>Raised once per part. The root object survives later shape changes.</summary>
        public event Action<GameObject, PipeLabComponentDto> ViewCreated;
        public event Action LayoutChanged;

        public void SetClient(PipeLabProjectClient client)
        {
            if (projectClient == client) return;
            Unsubscribe();
            projectClient = client;
            if (projectClient == null) { ClearViews(); return; }
            if (!isActiveAndEnabled) return;
            Subscribe();
            if (projectClient.CurrentProject != null) RenderSnapshot(projectClient.CurrentProject);
        }

        private void Awake() => EnsureContentRoot();

        private void OnEnable()
        {
            if (projectClient == null) projectClient = FindObjectOfType<PipeLabProjectClient>();
            if (projectClient == null) return;
            Subscribe();
            if (projectClient.CurrentProject != null) RenderSnapshot(projectClient.CurrentProject);
        }

        private void OnDisable()
        {
            Unsubscribe();
            ClearViews();
        }

        private void Subscribe()
        {
            Unsubscribe();
            projectClient.SnapshotLoaded += RenderSnapshot;
            projectClient.ProjectCleared += OnProjectCleared;
        }

        private void Unsubscribe()
        {
            if (projectClient == null) return;
            projectClient.SnapshotLoaded -= RenderSnapshot;
            projectClient.ProjectCleared -= OnProjectCleared;
        }

        private void OnProjectCleared()
        {
            ClearViews();
            LayoutChanged?.Invoke();
        }

        private void OnDestroy()
        {
            water?.Dispose();
        }

        private void EnsureContentRoot()
        {
            // A separate child, so scaling the network never scales panels on this object.
            if (contentRoot == null)
            {
                contentRoot = new GameObject("PipeLab Content").transform;
                contentRoot.SetParent(transform, false);
            }
            if (effectsRoot == null)
            {
                effectsRoot = new GameObject("PipeLab Effects").transform;
                effectsRoot.SetParent(contentRoot, false);
                water = new PipeLabWater(effectsRoot);
            }
        }

        // Light, floor and image effect. Stays absent where the part shader cannot run.
        private void EnsureStage()
        {
            if (stageTried || !Application.isPlaying) return;
            stageTried = true;
            stage = PipeLabStage.Create(transform, contentRoot);
        }

        public void Select(string componentId)
        {
            // The mouse can arrive through both the EventSystem and MRTK in one frame.
            if (selectedComponentId == componentId && lastSelectFrame == Time.frameCount) return;
            string previous = selectedComponentId;
            selectedComponentId = componentId;
            lastSelectFrame = Time.frameCount;
            if (previous != null && previous != componentId && parts.TryGetValue(previous, out PartView old)) ApplyTint(old);
            if (componentId != null && parts.TryGetValue(componentId, out PartView current)) ApplyTint(current);
            if (stage != null) stage.MarkDirty();
            ComponentSelected?.Invoke(projectClient != null ? projectClient.FindComponent(componentId) : null);
        }

        public bool TryGetView(string id, out GameObject view)
        {
            view = id != null && parts.TryGetValue(id, out PartView part) ? part.root : null;
            return view != null;
        }

        /// <summary>Grid position under a screen point, on the website's placement plane.</summary>
        public bool TryGetProjectPosition(Vector2 screenPosition, out float[] position)
        {
            position = null;
            Camera camera = FindCamera();
            if (camera == null) return false;
            Transform root = ContentRoot;
            Ray ray = camera.ScreenPointToRay(screenPosition);
            var plane = new Plane(root.up, root.TransformPoint(new Vector3(0f, GroundHeight - origin.y, 0f)));
            if (!plane.Raycast(ray, out float distance))
            {
                // Looking above the table: use a plane facing the camera through the network.
                plane = new Plane(-camera.transform.forward, root.position);
                if (!plane.Raycast(ray, out distance)) return false;
            }
            return TryGetProjectPositionFromWorld(ray.GetPoint(distance), true, out position);
        }

        public bool TryGetProjectPositionFromWorld(Vector3 world, bool snapToGrid, out float[] position)
        {
            Vector3 unity = ContentRoot.InverseTransformPoint(world) + origin;
            if (snapToGrid)
            {
                unity.x = Mathf.Round(unity.x * 2f) * 0.5f;
                unity.z = Mathf.Round(unity.z * 2f) * 0.5f;
                unity.y = Mathf.Max(GroundHeight, GroundHeight + Mathf.Round((unity.y - GroundHeight) * 2f) * 0.5f);
            }
            position = PipeLabCoordinates.ToProject(unity);
            float sum = unity.x + unity.y + unity.z;
            return !float.IsNaN(sum) && !float.IsInfinity(sum);
        }

        /// <summary>Website transform of the view as it is right now, including while it is being held.</summary>
        public bool TryGetProjectTransform(string id, out float[] position, out float rotation, out float[] rotation3)
        {
            position = null;
            rotation3 = null;
            rotation = 0f;
            if (!TryGetView(id, out GameObject view)) return false;
            Transform root = ContentRoot;
            Vector3 local = root.InverseTransformPoint(view.transform.position);
            Quaternion localRotation = Quaternion.Inverse(root.rotation) * view.transform.rotation;
            position = PipeLabCoordinates.ToProject(local + origin);
            PipeLabCoordinates.ToProjectRotation(localRotation, out rotation, out rotation3);
            return true;
        }

        /// <summary>World height of the floor under the network. Panels have to stay above it.</summary>
        public float FloorWorldHeight => stage != null ? ContentRoot.TransformPoint(new Vector3(0f, stage.FloorHeight, 0f)).y : float.NegativeInfinity;

        /// <summary>Puts the network back in front of the viewer at its default size.</summary>
        public void Recenter()
        {
            if (projectClient == null || projectClient.CurrentProject == null) return;
            PlaceInFrontOfViewer();
            LayoutChanged?.Invoke();
        }

        // ---------------------------------------------------------------- snapshot

        private void RenderSnapshot(PipeLabProjectSnapshot snapshot)
        {
            if (snapshot == null || snapshot.components == null) return;
            EnsureContentRoot();
            EnsureStage();
            layoutDirty = false;
            bool firstView = BeginProject(snapshot);

            activeIds.Clear();
            foreach (PipeLabComponentDto component in snapshot.components)
                if (IsRenderable(component)) activeIds.Add(component.id);
            RemoveStaleParts();
            foreach (PipeLabComponentDto component in snapshot.components)
                if (IsRenderable(component)) RenderPart(component);
            if (firstView)
            {
                PlaceInFrontOfViewer();
                // The user may have moved since the panels were placed, so bring everything together again.
                if (PipeLabPlacement.Instance != null) PipeLabPlacement.Instance.PlaceWhenSteady();
            }

            activeIds.Clear();
            if (snapshot.connections != null)
                foreach (PipeLabConnectionDto connection in snapshot.connections)
                    if (connection != null && connection.id != null) activeIds.Add(connection.id);
            RemoveStaleLinks();
            sealedJoints.Clear();
            if (snapshot.connections != null)
                foreach (PipeLabConnectionDto connection in snapshot.connections)
                    if (connection?.id != null && PipeLabJoints.IsSealed(snapshot, connection)) sealedJoints.Add(connection.id);
            if (snapshot.connections != null)
                foreach (PipeLabConnectionDto connection in snapshot.connections)
                    if (connection != null && connection.id != null) RenderLink(connection);

            // First, because water needs to know where the floor is.
            if (stage != null) stage.ContentChanged(ContentBounds());
            RebuildEffects(snapshot);
            shadowsCurrent = false;
            if (layoutDirty) LayoutChanged?.Invoke();
        }

        private static bool IsRenderable(PipeLabComponentDto component) => PipeLabFlowGraph.IsPlaced(component);

        /// <summary>Fixes the origin for a newly shown project. Returns whether it still needs placing.</summary>
        private bool BeginProject(PipeLabProjectSnapshot snapshot)
        {
            if (snapshot.id == framedProjectId) return false;
            if (framedProjectId != null) ClearViews();
            framedProjectId = snapshot.id;
            layoutDirty = true;

            // Centre on the plan, but keep the website's floor so the network stands on the table.
            origin = Vector3.zero;
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (PipeLabComponentDto component in snapshot.components)
            {
                if (!IsRenderable(component)) continue;
                Vector3 p = PipeLabCoordinates.ToUnity(component.position);
                min = any ? Vector3.Min(min, p) : p;
                max = any ? Vector3.Max(max, p) : p;
                any = true;
            }
            if (any) origin = new Vector3((min.x + max.x) * 0.5f, 0f, (min.z + max.z) * 0.5f);
            return true;
        }

        // Uses the real size of the parts, so the middle of what is visible ends up in the middle of the view.
        private void PlaceInFrontOfViewer()
        {
            Bounds bounds = ContentBounds();
            float scale = Mathf.Min(maxDepth / bounds.size.z, maxHeight / bounds.size.y);
            scale = Mathf.Min(scale, XRSettings.isDeviceActive
                ? FitScale(bounds.extents, viewDistance, headsetHalfWidth, headsetHalfHeight)
                : desktopWidth / bounds.size.x);
            WorldScale = Mathf.Clamp(scale, 0.01f, 0.25f);

            PipeLabPlacement.TryGetHead(out Vector3 eyes, out Quaternion look);
            Pose head = PipeLabPlacement.Upright(eyes, look);
            Vector3 forward = head.forward;
            Quaternion rotation = head.rotation;
            Vector3 middle = head.position + forward * viewDistance;
            contentRoot.SetPositionAndRotation(middle - rotation * (bounds.center * WorldScale), rotation);
            if (stage != null) stage.AimSun();
            shadowsCurrent = false;
        }

        /// <summary>
        /// Largest scale at which a box, centred at this distance, stays within these angles from the middle of the view.
        /// Its near side counts, because that looks largest.
        /// </summary>
        public static float FitScale(Vector3 extents, float distance, float halfWidthDegrees, float halfHeightDegrees)
        {
            float across = Mathf.Tan(halfWidthDegrees * Mathf.Deg2Rad), up = Mathf.Tan(halfHeightDegrees * Mathf.Deg2Rad);
            return Mathf.Min(distance * across / (extents.x + extents.z * across), distance * up / (extents.y + extents.z * up));
        }

        private Bounds ContentBounds()
        {
            var result = new Bounds(new Vector3(0f, 0.5f, 0f), new Vector3(4f, 1f, 4f));
            bool any = false;
            foreach (PartView view in parts.Values)
            {
                Vector3 half = view.collider.size * 0.5f;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z);
                    Vector3 point = ToContent(view, view.collider.center + corner);
                    if (any) result.Encapsulate(point);
                    else { result = new Bounds(point, Vector3.zero); any = true; }
                }
            }
            return result;
        }

        private static Camera FindCamera() => Camera.main != null ? Camera.main : FindObjectOfType<Camera>();

        // ---------------------------------------------------------------- parts

        private void RenderPart(PipeLabComponentDto source)
        {
            bool created = !parts.TryGetValue(source.id, out PartView view) || view.root == null;
            if (created)
            {
                view = new PartView { id = source.id, root = new GameObject() };
                view.root.transform.SetParent(contentRoot, false);
                view.collider = view.root.AddComponent<BoxCollider>();
                view.root.AddComponent<PipeLabSelectable>().Initialize(this, source.id);
                parts[source.id] = view;
            }

            PipeLabComponentDto dto = ForDisplay(source);
            // A part that was already burst when it came into view just shows its pieces lying there.
            view.burstNow = !created && view.dto != null && !view.dto.burst && dto.burst;
            view.dto = dto;
            string shapeKey = ShapeKey(dto);
            if (view.shapeKey != shapeKey)
            {
                view.shapeKey = shapeKey;
                RebuildModel(view);
                layoutDirty = true;
            }
            view.root.name = "PipeLab " + dto.type + " " + dto.name;
            if (IsFitting(dto.type)) PipeLabFittingModels.ApplyState(view.model, dto);

            if (created || !projectClient.IsLocked(source.id))
            {
                Vector3 position = PipeLabCoordinates.ToUnity(dto.position) - origin;
                Quaternion rotation = PipeLabCoordinates.ToUnityRotation(dto.rotation, dto.rotation3);
                Transform t = view.root.transform;
                if (created || (t.localPosition - position).sqrMagnitude > 1e-8f || Quaternion.Angle(t.localRotation, rotation) > 0.01f)
                {
                    t.localPosition = position;
                    t.localRotation = rotation;
                    layoutDirty = true;
                }
                // Dropping a part must not leave it with the scale a two-handed grab gave it.
                t.localScale = Vector3.one;
            }

            ApplyTint(view);
            ApplyMarker(view);
            if (created) ViewCreated?.Invoke(view.root, source);
        }

        private static bool IsFitting(string type) => type != "pipe" && type != "curved-pipe";

        private void RebuildModel(PartView view)
        {
            if (view.model != null)
            {
                view.model.gameObject.SetActive(false);
                view.model.SetParent(null, false);
                Destroy(view.model.gameObject);
            }
            bool burst = PipeLabFlowGraph.IsBurst(view.dto);
            if (!burst)
            {
                view.debris?.Destroy();
                view.debris = null;
            }
            view.model = new GameObject("Model").transform;
            view.model.SetParent(view.root.transform, false);
            if (IsFitting(view.dto.type)) PipeLabFittingModels.Build(view.model, view.dto);
            else PipeLabPipeModels.Build(view.model, view.dto);
            if (burst)
            {
                Transform lever = view.dto.type == "valve" ? PipeLabFittingModels.DetachLever(view.model) : null;
                // Turning a burst part can move its split to another side, but its pieces are already on the floor.
                if (view.debris == null)
                    view.debris = new PipeLabDebris(contentRoot, PipeLabBurstModels.Seed(view.id), view.dto.diameter / 0.25f,
                        PipeLabMaterials.Get(view.dto.material), lever);
                else if (lever != null) Destroy(lever.gameObject);
            }
            view.renderers = view.model.GetComponentsInChildren<Renderer>(true);

            Bounds bounds = ModelBounds(view);
            view.top = bounds.max.y;
            view.collider.center = bounds.center;
            // Thin parts stay easy to hit at tabletop scale.
            view.collider.size = Vector3.Max(bounds.size, Vector3.one * 0.35f);
        }

        private static Bounds ModelBounds(PartView view)
        {
            Matrix4x4 toRoot = view.root.transform.worldToLocalMatrix;
            var result = new Bounds();
            bool any = false;
            foreach (Renderer renderer in view.renderers)
            {
                if (renderer == null) continue;
                Bounds local = renderer.localBounds;
                Matrix4x4 matrix = toRoot * renderer.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? -local.extents.x : local.extents.x,
                        (i & 2) == 0 ? -local.extents.y : local.extents.y, (i & 4) == 0 ? -local.extents.z : local.extents.z);
                    Vector3 point = matrix.MultiplyPoint3x4(local.center + corner);
                    if (any) result.Encapsulate(point);
                    else { result = new Bounds(point, Vector3.zero); any = true; }
                }
            }
            return any ? result : new Bounds(Vector3.zero, Vector3.one * 0.35f);
        }

        /// <summary>
        /// Copy with a scene-sized diameter, so a real bore in metres never reaches the geometry.
        /// </summary>
        private static PipeLabComponentDto ForDisplay(PipeLabComponentDto c)
        {
            return new PipeLabComponentDto
            {
                id = c.id, type = c.type, name = c.name, position = c.position, rotation = c.rotation, rotation3 = c.rotation3,
                material = c.material, diameter = PipeLabMaterials.VisualDiameter(c.diameter), length = c.length, max_pressure = c.max_pressure,
                pressure_loss = c.pressure_loss, flow_resistance = c.flow_resistance, open = c.open, opening = c.opening,
                ports = c.ports, pressure = c.pressure, flow = c.flow, status = c.status, burst = c.burst
            };
        }

        private static string ShapeKey(PipeLabComponentDto c)
        {
            var key = new System.Text.StringBuilder(96);
            key.Append(c.type).Append('|').Append(c.material).Append('|').Append(c.diameter).Append('|').Append(c.length)
                .Append('|').Append(c.max_pressure);
            if (PipeLabFlowGraph.IsBurst(c))
            {
                PipeLabBurstModels.Opening(c, out _, out Vector3 side, out _);
                key.Append("|burst").Append(side.ToString("F2"));
            }
            if (c.ports != null)
                foreach (PipeLabPortDto port in c.ports)
                    if (port?.position != null)
                        foreach (float value in port.position) key.Append('|').Append(value);
            return key.ToString();
        }

        // Tints use property blocks, so the shared materials are never changed.
        private void ApplyTint(PartView view)
        {
            if (view.renderers == null) return;
            if (tintBlock == null)
            {
                tintBlock = new MaterialPropertyBlock();
                // Dials, needles, handles and water carry information, so highlighting must not recolour them.
                foreach (string name in new[] { "DialFace", "Rubber", "HandleRed", "HandleBlue", "Water", "Glass", "Torn" })
                    instrumentMaterials.Add(PipeLabMaterials.Get(name));
            }
            Color tint = Color.clear;
            float glow = 0f;
            // A burst part is torn open for all to see, so it keeps its real colour.
            if (view.debris != null) { }
            else if (view.dto.status == "failed") { tint = new Color(1f, 0.12f, 0.08f, 0.60f); glow = 0.70f; }
            else if (view.dto.status == "warning") { tint = new Color(1f, 0.42f, 0.05f, 0.45f); glow = 0.60f; }
            // Mostly emitted light, because a headset can only add light: a tint alone would look darker.
            // The material stays recognisable below a blue outline. Deeper than #6EA8FF, because light and tone mapping lift it to that on screen.
            if (view.id == selectedComponentId) { tint = new Color(0.27f, 0.55f, 1f, 0.12f); glow = 0.55f; }
            float highlight = 1f;
            Vector4 emission = tint.linear * glow;
            emission.w = highlight;
            if (shadowBlock == null) shadowBlock = new MaterialPropertyBlock();
            Describe(shadowBlock, view);
            foreach (Renderer renderer in view.renderers)
            {
                if (renderer == null) continue;
                renderer.SetPropertyBlock(shadowBlock);
                // Per material slot: one imported mesh can hold a dial, a needle and glass.
                renderer.GetSharedMaterials(rendererMaterials);
                for (int slot = 0; slot < rendererMaterials.Count; slot++)
                {
                    Material material = rendererMaterials[slot];
                    if (tint.a <= 0f || material == null || instrumentMaterials.Contains(material) || !material.HasProperty("_Color"))
                    {
                        renderer.SetPropertyBlock(null, slot);
                        continue;
                    }
                    // Vectors are passed to the shader untouched, so convert to linear here.
                    Color original = material.color;
                    Color mixed = Color.Lerp(original.linear, tint.linear, tint.a);
                    mixed.a = original.a;
                    tintBlock.Clear();
                    tintBlock.SetVector("_Color", mixed);
                    tintBlock.SetVector("_EmissiveColor", emission);
                    // A slot's own block replaces the one for the whole renderer.
                    Describe(tintBlock, view);
                    renderer.SetPropertyBlock(tintBlock, slot);
                }
            }
        }

        // Everything about a part that its shader needs besides colour.
        private static void Describe(MaterialPropertyBlock block, PartView view)
        {
            block.SetVector(PipeLabShadows.ShadowersId, view.shadowers);
            block.SetVector(FlowId, view.flow);
            block.SetVector(FlowStartId, view.flowStart);
            block.SetVector(FlowShapeId, view.flowShape);
        }

        // ---------------------------------------------------------------- calculated shadows (headset)

        private void UpdateShadows(bool held)
        {
            if (stage == null || PipeLabGraphics.IsDesktop) { shadowsCurrent = false; return; }
            // Turning the table moves the sun around the network.
            bool turned = Quaternion.Angle(shadowRotation, contentRoot.rotation) > 1f;
            if (shadowsCurrent && !held && !turned) return;
            if (shadowsCurrent && Time.unscaledTime - lastShadowTime < 0.05f) return;
            shadowsCurrent = true;
            lastShadowTime = Time.unscaledTime;
            shadowRotation = contentRoot.rotation;

            Camera camera = FindCamera();
            shadows.Begin(camera != null ? contentRoot.InverseTransformPoint(camera.transform.position) : Vector3.zero);
            int owner = 0;
            foreach (PartView view in parts.Values) AddCapsules(view, owner++);
            shadows.End();

            Vector3 sun = stage.ContentSun;
            owner = 0;
            foreach (PartView view in parts.Values)
            {
                Vector4 found = shadows.FindShadowers(owner++, sun);
                if (found == view.shadowers) continue;
                view.shadowers = found;
                ApplyTint(view);
            }
        }

        private void AddCapsules(PartView view, int owner)
        {
            if (view.root == null) return;
            PipeLabPortDto[] ports = view.dto.ports;
            float diameter = view.dto.diameter;
            if (view.dto.type == "tank")
            {
                AddCapsule(view, owner, new Vector3(0f, -0.37f, 0f), new Vector3(0f, 0.89f, 0f), 0.42f);
                return;
            }
            if (ports == null || ports.Length < 2 || ports[0]?.position == null || ports[1]?.position == null)
            {
                Vector3 size = view.collider.size, middle = view.collider.center;
                AddCapsule(view, owner, middle - Vector3.right * (size.x * 0.5f), middle + Vector3.right * (size.x * 0.5f),
                    Mathf.Min(size.y, size.z) * 0.4f);
                return;
            }
            Vector3 start = PipeLabCoordinates.ToUnity(ports[0].position), end = PipeLabCoordinates.ToUnity(ports[1].position);
            float k = diameter / 0.25f;
            switch (view.dto.type)
            {
                case "curved-pipe":
                    // Three chords of the bend around the corner at the part's origin.
                    Vector3 first = start * (4f / 9f) + end * (1f / 9f), second = start * (1f / 9f) + end * (4f / 9f);
                    AddCapsule(view, owner, start, first, diameter * 0.5f);
                    AddCapsule(view, owner, first, second, diameter * 0.5f);
                    AddCapsule(view, owner, second, end, diameter * 0.5f);
                    break;
                case "tap":
                    AddCapsule(view, owner, start, Vector3.zero, diameter * 0.5f);
                    AddCapsule(view, owner, Vector3.zero, end, diameter * 0.4f);
                    break;
                case "valve":
                    AddCapsule(view, owner, start, end, diameter * 0.68f);
                    break;
                case "custom":
                    AddCapsule(view, owner, start, end, diameter * 0.5f);
                    AddCapsule(view, owner, new Vector3(0f, 0.43f * k, 0f), new Vector3(0f, 0.63f * k, 0f), 0.2f * k);
                    break;
                default:
                    AddCapsule(view, owner, start, end, diameter * 0.5f);
                    break;
            }
        }

        // Through world space, because a held part may have another parent for a while.
        private void AddCapsule(PartView view, int owner, Vector3 from, Vector3 to, float radius)
        {
            Transform part = view.root.transform;
            shadows.Add(owner, contentRoot.InverseTransformPoint(part.TransformPoint(from)),
                contentRoot.InverseTransformPoint(part.TransformPoint(to)), radius);
        }

        // A small still marker above the part, so a fault is visible without relying on colour or on seeing the part itself.
        private void ApplyMarker(PartView view)
        {
            view.failed = view.dto.status == "failed";
            // Nothing above a burst part: the water comes out there.
            bool show = view.debris == null && (view.failed || view.dto.status == "warning");
            if (show && view.marker == null)
                view.marker = CreateEffect("Status marker", SphereMesh, view.root.transform).gameObject;
            if (view.marker == null) return;
            view.marker.SetActive(show);
            view.marker.transform.localPosition = new Vector3(0f, view.top + 0.22f, 0f);
            view.marker.transform.localScale = Vector3.one * 0.13f;
            view.marker.GetComponent<Renderer>().sharedMaterial = PipeLabMaterials.Get(view.failed ? "Error" : "Warning");
        }

        private void RemoveStaleParts()
        {
            staleIds.Clear();
            foreach (string id in parts.Keys) if (!activeIds.Contains(id)) staleIds.Add(id);
            bool selectionLost = false;
            foreach (string id in staleIds)
            {
                if (parts[id].root != null) Destroy(parts[id].root);
                parts[id].debris?.Destroy();
                parts.Remove(id);
                layoutDirty = true;
                selectionLost |= id == selectedComponentId;
            }
            if (!selectionLost) return;
            selectedComponentId = null;
            ComponentSelected?.Invoke(null);
        }

        // ---------------------------------------------------------------- connections

        private void RenderLink(PipeLabConnectionDto connection)
        {
            if (!TryGetPort(connection.from_component, connection.from_port, out PartView from, out Vector3 a) ||
                !TryGetPort(connection.to_component, connection.to_port, out PartView to, out Vector3 b)) return;
            a = ToContent(from, a);
            b = ToContent(to, b);
            float diameter = Mathf.Min(from.dto.diameter, to.dto.diameter);
            bool isSealed = sealedJoints.Contains(connection.id);
            string shapeKey = a.ToString("F3") + b.ToString("F3") + diameter.ToString("F3") + isSealed;
            if (!links.TryGetValue(connection.id, out LinkView link))
            {
                link = new LinkView();
                links[connection.id] = link;
                linkList.Add(link);
            }
            link.dto = connection;
            if (link.root != null && link.shapeKey == shapeKey) return;

            if (link.root != null) Destroy(link.root);
            link.shapeKey = shapeKey;
            link.root = new GameObject("PipeLab connection");
            link.root.transform.SetParent(contentRoot, false);
            link.visible = true;
            layoutDirty = true;
            if (isSealed)
            {
                PipeLabPipeModels.BuildCoupling(link.root.transform, a, b, diameter);
                return;
            }
            // Not a joint: water does not pass. A marker shows where, and a thin line which two ports were meant.
            Transform marker = CreateEffect("Open joint", SphereMesh, link.root.transform);
            marker.GetComponent<Renderer>().sharedMaterial = PipeLabMaterials.Get("Warning");
            marker.localPosition = (a + b) * 0.5f + Vector3.up * (diameter * 0.5f + 0.16f);
            marker.localScale = Vector3.one * 0.13f;
            Vector3 delta = b - a;
            if (delta.sqrMagnitude < 0.04f) return;
            GameObject line = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            line.name = "Misaligned connection";
            Destroy(line.GetComponent<Collider>());
            line.GetComponent<Renderer>().sharedMaterial = PipeLabMaterials.Get("Warning");
            line.transform.SetParent(link.root.transform, false);
            line.transform.localPosition = (a + b) * 0.5f;
            line.transform.localRotation = Quaternion.FromToRotation(Vector3.up, delta.normalized);
            line.transform.localScale = new Vector3(0.025f, delta.magnitude * 0.5f, 0.025f);
        }

        private bool TryGetPort(string componentId, string portId, out PartView view, out Vector3 local)
        {
            local = Vector3.zero;
            if (componentId == null || !parts.TryGetValue(componentId, out view)) { view = null; return false; }
            if (view.dto.ports != null)
                foreach (PipeLabPortDto port in view.dto.ports)
                    if (port != null && port.id == portId) { local = PipeLabCoordinates.ToUnity(port.position); break; }
            return true;
        }

        private static Vector3 ToContent(PartView view, Vector3 local) =>
            view.root.transform.localPosition + view.root.transform.localRotation * local;

        private void RemoveStaleLinks()
        {
            staleIds.Clear();
            foreach (string id in links.Keys) if (!activeIds.Contains(id)) staleIds.Add(id);
            foreach (string id in staleIds)
            {
                LinkView link = links[id];
                if (link.root != null) Destroy(link.root);
                linkList.Remove(link);
                links.Remove(id);
                layoutDirty = true;
            }
        }

        // ---------------------------------------------------------------- flow and leaks

        /// <summary>
        /// Works out where water enters and leaves each part by walking outwards from the tank through sealed joints,
        /// the same way the backend does. Flow and pressure values themselves always come from the backend.
        /// </summary>
        private void RebuildEffects(PipeLabProjectSnapshot snapshot)
        {
            effectsActive = projectClient.SimulationActive;
            flowing = false;
            waterSpots = 0;
            if (stage != null) stage.ClearWater();
            water.Begin();
            Dictionary<string, int> levels = effectsActive && snapshot.connections != null
                ? PipeLabFlowGraph.Levels(snapshot, IsSealed) : null;
            foreach (PartView view in parts.Values)
            {
                PipeLabPortDto inlet = null, outlet = null;
                int level = 0;
                // As on the server, a tank holds its water whatever is connected to it.
                bool wet = levels != null && levels.TryGetValue(view.id, out level) && view.dto.ports != null &&
                    view.dto.type != "tank" && !view.held;
                if (wet) AddPartEffects(view, level, levels, snapshot.connections, out inlet, out outlet);
                SetFlow(view, inlet, outlet, level);
                if (view.debris != null && !view.held)
                {
                    BurstOpening(view, out Vector3 opening, out Vector3 direction, out _);
                    view.debris.Place(view.root.transform.localPosition, opening, direction, stage != null ? stage.FloorHeight : 0f, view.burstNow);
                }
                view.burstNow = false;
            }
            water.End();
        }

        // In content space.
        private static void BurstOpening(PartView view, out Vector3 opening, out Vector3 direction, out Vector3 along)
        {
            PipeLabBurstModels.Opening(view.dto, out Vector3 local, out direction, out along);
            opening = ToContent(view, local);
            direction = view.root.transform.localRotation * direction;
            along = view.root.transform.localRotation * along;
        }

        // The same types as on the server.
        private static bool CanLeak(PipeLabComponentDto dto) =>
            dto.type == "pipe" || dto.type == "curved-pipe" || dto.type == "valve" || dto.type == "tap";

        private bool IsSealed(PipeLabConnectionDto connection) => connection?.id != null && sealedJoints.Contains(connection.id);

        private void AddPartEffects(PartView view, int level, Dictionary<string, int> levels, PipeLabConnectionDto[] connections,
            out PipeLabPortDto inlet, out PipeLabPortDto outlet)
        {
            PipeLabComponentDto dto = view.dto;
            inlet = outlet = null;
            // All the water of a burst part leaves through the tear, not through its ports.
            if (view.debris != null)
            {
                if (dto.pressure > 0f) AddBurstStreams(view);
                return;
            }
            foreach (PipeLabPortDto port in dto.ports)
            {
                string neighbour = Neighbour(view.id, port, connections);
                if (neighbour != null && levels.TryGetValue(neighbour, out int other) && other < level) { inlet = port; break; }
            }
            foreach (PipeLabPortDto port in dto.ports)
            {
                if (port?.position == null || port == inlet) continue;
                if (outlet == null) outlet = port;
                bool spills = CanLeak(dto) && !PipeLabFlowGraph.IsShut(dto) && dto.pressure > 0f && Neighbour(view.id, port, connections) == null;
                if (spills) AddStream(view, port, level);
            }
        }

        /// <summary>The part on the other side of a sealed joint. Null for a port that is open, whatever is recorded for it.</summary>
        private string Neighbour(string id, PipeLabPortDto port, PipeLabConnectionDto[] connections)
        {
            if (port == null) return null;
            foreach (PipeLabConnectionDto connection in connections)
            {
                if (!IsSealed(connection)) continue;
                if (connection.from_component == id && connection.from_port == port.id) return connection.to_component;
                if (connection.to_component == id && connection.to_port == port.id) return connection.from_component;
            }
            return null;
        }

        /// <summary>Shows water moving through the part from one port to the other, or lets it fade when there is none.</summary>
        private void SetFlow(PartView view, PipeLabPortDto inlet, PipeLabPortDto outlet, int level)
        {
            Vector4 flow = view.flow, start = view.flowStart, shape = view.flowShape;
            bool running = start.w > 0f;
            // How visible the water is right now, by the same sums as the shader, so a change of mind never jumps.
            float since = PipeLabWater.Clock - Mathf.Abs(start.w);
            float visible = running ? Mathf.Clamp01(since * 1.1f) : start.w < 0f ? 1f - Mathf.Clamp01(since * 1.6f) : 0f;
            Vector3 a = Vector3.zero, chord = Vector3.zero;
            if (inlet?.position != null && outlet?.position != null && view.dto.flow > 0.01f)
            {
                a = ToContent(view, PipeLabCoordinates.ToUnity(inlet.position));
                chord = ToContent(view, PipeLabCoordinates.ToUnity(outlet.position)) - a;
            }
            if (chord.sqrMagnitude > 0.0001f)
            {
                flowing = true;
                bool bent = view.dto.type == "curved-pipe" || view.dto.type == "tap";
                float speed = Mathf.Lerp(0.5f, 2.4f, Mathf.Clamp01(view.dto.flow / 100f));
                // Phase keeps the pattern where it is when only the speed changes.
                float phase = running ? shape.y + (flow.w - speed) * PipeLabWater.Clock : 0f;
                Vector3 direction = chord.normalized * (bent ? 1.11f : 1f); // a quarter bend is 1.11 times its chord
                flow = new Vector4(direction.x, direction.y, direction.z, speed);
                // Water reaches parts further from the tank a little later.
                start = new Vector4(a.x, a.y, a.z, running ? start.w :
                    visible > 0f ? PipeLabWater.Clock - visible / 1.1f : PipeLabWater.Clock + level * 0.15f);
                shape = new Vector4(view.dto.diameter * (bent ? 1.35f : 0.85f), phase, 0f, 0f);
            }
            else if (running) start.w = -(PipeLabWater.Clock - (1f - visible) / 1.6f);
            else if (start.w < 0f && PipeLabWater.Clock + start.w > 1f) { flow = Vector4.zero; start.w = 0f; }
            if (flow == view.flow && start == view.flowStart && shape == view.flowShape) return;
            view.flow = flow;
            view.flowStart = start;
            view.flowShape = shape;
            ApplyTint(view);
        }

        // One strong stream and a thinner one on either side, fanned out along the tear.
        private void AddBurstStreams(PartView view)
        {
            BurstOpening(view, out Vector3 opening, out Vector3 direction, out Vector3 along);
            // Straight up would fall back onto itself.
            if (direction.y > 0.97f) direction = (direction + Vector3.right * 0.22f).normalized;
            Vector3 axis = Vector3.Cross(direction, along).normalized;
            float speed = 2f + 3f * Mathf.Clamp01(view.dto.pressure / 80f);
            for (int i = 0; i < 3; i++)
            {
                var shape = new PipeLabWater.Shape
                {
                    origin = opening, floor = stage != null ? stage.FloorHeight : 0f, radius = view.dto.diameter * (i == 0 ? 0.2f : 0.09f),
                    velocity = (i == 0 ? direction : Quaternion.AngleAxis(i == 1 ? 16f : -16f, axis) * direction) * speed,
                    spread = i == 0 ? 0.1f : 0.16f
                };
                water.Want(view.id + BurstKeys[i], shape, 0f);
                if (i == 0) LightLanding(shape);
            }
        }

        private void LightLanding(PipeLabWater.Shape shape)
        {
            if (stage != null && waterSpots < PipeLabStage.MaxWaterSpots)
                stage.SetWater(waterSpots++, PipeLabWater.LandingPoint(shape), 1.3f, 0.9f);
        }

        // From a port along its direction.
        private void AddStream(PartView view, PipeLabPortDto port, int level)
        {
            PipeLabComponentDto dto = view.dto;
            float pressure = Mathf.Clamp01(dto.pressure / 100f), flow = Mathf.Clamp01(dto.flow / 60f);
            Quaternion turn = view.root.transform.localRotation;
            var shape = new PipeLabWater.Shape { floor = stage != null ? stage.FloorHeight : 0f };
            string key;
            if (dto.type == "tap" && port.id == "outlet")
            {
                if (dto.flow <= 0.01f) return;
                // The spout points down in the part's own space, wherever the port vector points.
                key = view.id + ":" + port.id;
                shape.origin = ToContent(view, PipeLabCoordinates.ToUnity(port.position));
                shape.velocity = turn * Vector3.down * (0.5f + 0.9f * pressure);
                shape.radius = dto.diameter * (0.12f + 0.08f * flow);
            }
            else
            {
                if (dto.flow <= 0.01f) return;
                key = view.id + ":" + port.id;
                Vector3 direction = turn * PipeLabJoints.LocalDirection(dto.type, port);
                // Straight up would fall back onto itself.
                if (direction.y > 0.9f) direction = (direction + Vector3.right * 0.22f).normalized;
                shape.origin = ToContent(view, PipeLabCoordinates.ToUnity(port.position)) - direction * 0.02f;
                shape.velocity = direction * (1.1f + 2.4f * pressure);
                shape.radius = dto.diameter * (0.2f + 0.14f * flow);
                shape.spread = 0.07f + 0.08f * pressure;
            }
            float delay = level * 0.15f + 0.35f;
            water.Want(key, shape, delay);
            LightLanding(shape);
        }

        private void Update()
        {
            if (projectClient == null) return;
            if (water == null) EnsureContentRoot(); // after scripts were recompiled during Play
            if (effectsActive != projectClient.SimulationActive && projectClient.CurrentProject != null)
            {
                RebuildEffects(projectClient.CurrentProject);
            }
            bool held = UpdateHeld(out bool heldChanged);
            if (heldChanged && projectClient.CurrentProject != null) RebuildEffects(projectClient.CurrentProject);
            water.Tick();
            bool flying = false;
            foreach (PartView view in parts.Values)
            {
                if (view.debris == null || !view.debris.Flying) continue;
                view.debris.Tick();
                flying = true;
            }

            // A connection to a part in someone's hand would point at the old place.
            for (int i = 0; i < linkList.Count; i++)
            {
                LinkView link = linkList[i];
                bool visible = !projectClient.IsLocked(link.dto.from_component) && !projectClient.IsLocked(link.dto.to_component);
                if (link.root == null || link.visible == visible) continue;
                link.visible = visible;
                link.root.SetActive(visible);
            }
            if (stage == null) return;
            stage.Animated = held || flowing || flying || water.Running;
            UpdateShadows(held);
        }

        // Water is drawn in place, so a part leaves its water behind when it is picked up.
        private bool UpdateHeld(out bool changed)
        {
            changed = false;
            bool any = false;
            foreach (PartView view in parts.Values)
            {
                bool locked = projectClient.IsLocked(view.id);
                any |= locked;
                if (!locked) view.heldSince = -1f;
                else if (view.heldSince < 0f) view.heldSince = Time.unscaledTime;
                bool held = locked && Time.unscaledTime - view.heldSince > HoldDelay;
                changed |= held != view.held;
                view.held = held;
            }
            return any;
        }

        private static Transform CreateEffect(string name, Mesh mesh, Transform parent)
        {
            var effect = new GameObject(name);
            effect.transform.SetParent(parent, false);
            effect.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = effect.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return effect.transform;
        }

        // Unit diameter. The mesh is cached, so asking again is cheap.
        private static Mesh SphereMesh
        {
            get
            {
                const int steps = 10;
                var profile = new Vector2[steps + 1];
                for (int i = 0; i <= steps; i++)
                {
                    float angle = Mathf.PI * i / steps;
                    profile[i] = new Vector2(i == 0 || i == steps ? 0f : 0.5f * Mathf.Sin(angle), -0.5f * Mathf.Cos(angle));
                }
                return PipeLabMeshes.Lathe(profile, 20);
            }
        }

        private void ClearViews()
        {
            foreach (PartView view in parts.Values)
            {
                if (view.root != null) Destroy(view.root);
                view.debris?.Destroy();
            }
            foreach (LinkView link in links.Values) if (link.root != null) Destroy(link.root);
            parts.Clear();
            links.Clear();
            linkList.Clear();
            sealedJoints.Clear();
            flowing = false;
            water?.Clear();
            shadowsCurrent = false;
            if (stage != null) stage.ContentCleared();
            framedProjectId = null;
            if (selectedComponentId == null) return;
            selectedComponentId = null;
            ComponentSelected?.Invoke(null);
        }
    }

    /// <summary>Selects a part from the EventSystem (mouse) or from an MRTK hand, ray or gaze pointer.</summary>
    public sealed class PipeLabSelectable : MonoBehaviour, IPointerClickHandler, IMixedRealityPointerHandler
    {
        private PipeLabProjectRenderer owner;

        public string ComponentId { get; private set; }

        public void Initialize(PipeLabProjectRenderer renderer, string id)
        {
            owner = renderer;
            ComponentId = id;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && !eventData.dragging) Select();
        }

        public void OnPointerClicked(MixedRealityPointerEventData eventData) => Select();
        public void OnPointerDown(MixedRealityPointerEventData eventData) { }
        public void OnPointerDragged(MixedRealityPointerEventData eventData) { }
        public void OnPointerUp(MixedRealityPointerEventData eventData) { }

        private void Select()
        {
            if (owner != null) owner.Select(ComponentId);
        }
    }
}
