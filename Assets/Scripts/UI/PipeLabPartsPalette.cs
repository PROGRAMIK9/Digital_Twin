using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// World-space palette of turning 3D miniatures. Drag a part out with a hand, hand ray or
    /// mouse, or tap it and then tap a spot. A ghost shows where the part will land.
    /// The panel is its own scene root, so moving the pipe network never moves the palette.
    /// </summary>
    public sealed class PipeLabPartsPalette : MonoBehaviour, IMixedRealityPointerHandler
    {
        private const int Columns = 3;
        private const float CellSize = 66f;
        private const float HeaderHeight = 34f;
        private const float HintHeight = 22f;
        private const float MillimetresToMetres = 0.001f;
        // Limits for a turning miniature as seen from the front, leaving a gap above the label.
        private const float MiniatureWidth = 0.046f;
        private const float MiniatureHeight = 0.032f;
        private const float MiniatureDepth = 0.026f;
        private const float MiniatureTilt = 22f;
        private const float SpinDegreesPerSecond = 25f;
        private const float NearTapTravel = 0.025f;
        private const float FarTapDegrees = 3f;
        // Pipes on the website sit at this height; drops use a half-unit grid.
        private const float PipeHeight = 0.2f;
        // The website's tank is centred this high when it stands on the floor.
        private const float TankHeight = 1.1f;
        private const float GridStep = 0.5f;
        private const float MaxPlacementRange = 30f;
        private const string IdleHint = "Drag a part out, or tap it";

        private static readonly string[] PartTypes = { "pipe", "curved-pipe", "valve", "tap", "tank", "custom" };
        private static readonly string[] PartNames = { "PVC Pipe", "90° Elbow", "Ball Valve", "Outlet Tap", "Pressure Tank", "Pressure Gauge" };
        private static readonly string[] PartLabels = { "Pipe", "Elbow", "Valve", "Tap", "Tank", "Gauge" };

        private PipeLabProjectClient client;
        private PipeLabProjectRenderer projectRenderer;
        private readonly List<PipeLabPaletteCell> cells = new List<PipeLabPaletteCell>();
        private readonly GameObject[] ghosts = new GameObject[PartTypes.Length];
        private Transform panel;
        private Vector2 panelMetres;
        private TextMeshProUGUI hint;
        private bool placedInFrontOfUser;
        private bool registered;

        // Current press
        private int pressedIndex = -1;
        private IMixedRealityPointer activePointer;
        private bool usingMouse;
        private bool dragging;
        private bool pressNear;
        private Vector3 pressOrigin;
        private Vector3 pressDirection;
        // Tap-then-tap placement
        private int armedIndex = -1;
        private int armedFrame;
        // Drop point
        private bool hasDrop;
        private Vector3 dropUnity;
        // Cached mapping between world space and unscaled content space
        private bool mapped;
        private Matrix4x4 mappedMatrix;
        private float mappedScale;
        private Vector3 mapWorldOrigin;
        private Vector3 mapContentOrigin;
        private Quaternion mapRotation;
        private float worldPerUnit;

        private struct Pose
        {
            public bool near;
            public Vector3 origin;
            public Vector3 direction;
        }

        public void SetReferences(PipeLabProjectClient projectClient, PipeLabProjectRenderer renderer)
        {
            client = projectClient;
            projectRenderer = renderer;
            mapped = false;
        }

        internal Transform PanelTransform => panel;

        /// <summary>Moves the palette to the user's right, mirroring the control panel on the left.</summary>
        public void PlaceInFrontOfUser()
        {
            if (panel != null && PipeLabControlPanel.TryGetStartPose(1f, panelMetres.x, out Vector3 position, out Quaternion rotation))
                panel.SetPositionAndRotation(position, rotation);
        }

        private void Start()
        {
            BuildPanel();
            Register();
        }

        private void OnEnable()
        {
            if (panel == null) return;
            panel.gameObject.SetActive(true);
            Register();
        }

        private void OnDisable()
        {
            CancelPress();
            Disarm();
            if (registered && CoreServices.InputSystem != null)
                CoreServices.InputSystem.UnregisterHandler<IMixedRealityPointerHandler>(this);
            registered = false;
            if (panel != null) panel.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            foreach (GameObject ghost in ghosts) if (ghost != null) Destroy(ghost);
            if (panel != null) Destroy(panel.gameObject);
        }

        private void Register()
        {
            if (registered || CoreServices.InputSystem == null) return;
            CoreServices.InputSystem.RegisterHandler<IMixedRealityPointerHandler>(this);
            registered = true;
        }

        private void BuildPanel()
        {
            float gap = PipeLabUiTheme.Gap;
            float pad = PipeLabUiTheme.Padding;
            int rows = Mathf.CeilToInt(PartTypes.Length / (float)Columns);
            var size = new Vector2(pad * 2f + Columns * CellSize + (Columns - 1) * gap,
                pad * 2f + HeaderHeight + rows * CellSize + (rows - 1) * gap + HintHeight);
            panelMetres = size * MillimetresToMetres;

            panel = new GameObject("PipeLab parts palette").transform;
            var canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(panel, false);
            PipeLabUiTheme.MakeWorldCanvas(canvasObject.GetComponent<Canvas>(), size, panelMetres.x);

            RectTransform surface = PipeLabUiTheme.BorderedPanel(canvasObject.transform, "Surface", Vector2.zero, size, PipeLabUiTheme.Surface,
                PipeLabUiTheme.CardRadius);
            PipeLabUiTheme.Label(surface, "Title", "Parts", new Vector2(pad, pad * 0.5f), new Vector2(110f, HeaderHeight),
                PipeLabUiTheme.FontTitle, PipeLabUiTheme.Text);
            PipeLabUiTheme.Label(surface, "Move hint", "Grab here to move", new Vector2(size.x - pad - 100f, pad * 0.5f), new Vector2(100f, HeaderHeight),
                PipeLabUiTheme.FontCaption, PipeLabUiTheme.TextMuted, TextAlignmentOptions.Right);
            hint = PipeLabUiTheme.Label(surface, "Hint", IdleHint, new Vector2(pad, size.y - pad * 0.5f - HintHeight),
                new Vector2(size.x - pad * 2f, HintHeight), PipeLabUiTheme.FontBody, PipeLabUiTheme.Text, TextAlignmentOptions.Center);

            BuildHeaderHandle(size);
            for (int i = 0; i < PartTypes.Length; i++)
            {
                var corner = new Vector2(pad + (i % Columns) * (CellSize + gap), pad + HeaderHeight + (i / Columns) * (CellSize + gap));
                BuildCell(i, surface, corner, size);
            }
        }

        private void BuildHeaderHandle(Vector2 size)
        {
            var handle = new GameObject("Move handle");
            handle.transform.SetParent(panel, false);
            handle.transform.localPosition = new Vector3(0f, (size.y * 0.5f - (HeaderHeight + PipeLabUiTheme.Padding) * 0.5f) * MillimetresToMetres, 0f);
            handle.AddComponent<BoxCollider>().size =
                new Vector3(size.x, HeaderHeight, 24f) * MillimetresToMetres;
            handle.AddComponent<NearInteractionGrabbable>();
            var manipulator = handle.AddComponent<ObjectManipulator>();
            manipulator.HostTransform = panel;
            manipulator.TwoHandedManipulationType = Microsoft.MixedReality.Toolkit.Utilities.TransformFlags.Move |
                                                    Microsoft.MixedReality.Toolkit.Utilities.TransformFlags.Rotate;
        }

        private void BuildCell(int index, RectTransform surface, Vector2 corner, Vector2 panelSize)
        {
            RectTransform tile = PipeLabUiTheme.Panel(surface, PartLabels[index] + " tile", corner, Vector2.one * CellSize, PipeLabUiTheme.SurfaceRaised);
            tile.GetComponent<Image>().raycastTarget = false;
            TextMeshProUGUI label = PipeLabUiTheme.Label(tile, "Name", PartLabels[index], new Vector2(0f, CellSize - 18f), new Vector2(CellSize, 16f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.Text, TextAlignmentOptions.Center);

            // The hit volume stands in front of the canvas, so rays and fingers reach it first.
            var cellObject = new GameObject(PartLabels[index] + " part");
            cellObject.transform.SetParent(panel, false);
            cellObject.transform.localPosition = new Vector3(
                corner.x + CellSize * 0.5f - panelSize.x * 0.5f,
                panelSize.y * 0.5f - corner.y - CellSize * 0.5f, 0f) * MillimetresToMetres;
            var box = cellObject.AddComponent<BoxCollider>();
            box.size = new Vector3(CellSize * MillimetresToMetres, CellSize * MillimetresToMetres, 0.05f);
            box.center = new Vector3(0f, 0f, -0.026f);
            cellObject.AddComponent<NearInteractionGrabbable>();
            cellObject.AddComponent<NearInteractionTouchableVolume>().EventsToReceive = TouchableEventType.Pointer;

            var pivot = new GameObject("Miniature").transform;
            pivot.SetParent(cellObject.transform, false);
            pivot.localPosition = new Vector3(0f, 0.011f, -MiniatureDepth);
            // Tipped toward the viewer, so turning shows the shape rather than only its side.
            pivot.localRotation = Quaternion.Euler(-MiniatureTilt, 0f, 0f);
            var spinner = new GameObject("Spin").transform;
            spinner.SetParent(pivot, false);
            GameObject model = BuildModel(index, spinner);
            FitModel(model.transform, spinner);
            spinner.localRotation = Quaternion.Euler(0f, 30f + index * 20f, 0f);

            var cell = cellObject.AddComponent<PipeLabPaletteCell>();
            cell.Initialize(this, index, spinner, pivot, tile.GetComponent<Image>(), label);
            cells.Add(cell);
        }

        private static GameObject BuildModel(int index, Transform parent)
        {
            PipeLabComponentDto part = CreatePart(index);
            var root = new GameObject(PartLabels[index]);
            root.transform.SetParent(parent, false);
            if (part.type == "pipe" || part.type == "curved-pipe") PipeLabPipeModels.Build(root.transform, part);
            else
            {
                PipeLabFittingModels.Build(root.transform, part);
                PipeLabFittingModels.ApplyState(root.transform, part);
            }
            return root;
        }

        /// <summary>Centres a model and scales it to stay inside the miniature limits through a full turn.</summary>
        private static void FitModel(Transform model, Transform parent)
        {
            Matrix4x4 toParent = parent.worldToLocalMatrix;
            bool any = false;
            var bounds = new Bounds();
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds mesh = filter.sharedMesh.bounds;
                Matrix4x4 matrix = toParent * filter.transform.localToWorldMatrix;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = matrix.MultiplyPoint3x4(mesh.center + Vector3.Scale(mesh.extents,
                        new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f)));
                    if (any) bounds.Encapsulate(point);
                    else { bounds = new Bounds(point, Vector3.zero); any = true; }
                }
            }
            // Widest extent while turning, and the apparent height once the turntable is tipped.
            float turning = new Vector2(bounds.size.x, bounds.size.z).magnitude;
            float height = bounds.size.y * Mathf.Cos(MiniatureTilt * Mathf.Deg2Rad) + turning * Mathf.Sin(MiniatureTilt * Mathf.Deg2Rad);
            if (!any || turning < 0.0001f || height < 0.0001f) return;
            float scale = Mathf.Min(MiniatureWidth / turning, MiniatureHeight / height);
            model.localScale = Vector3.one * scale;
            model.localPosition = -bounds.center * scale;
        }

        // Same defaults and ports as src/domain/catalog.ts.
        private static PipeLabComponentDto CreatePart(int index)
        {
            var part = new PipeLabComponentDto
            {
                id = "palette-" + PartTypes[index], type = PartTypes[index], name = PartNames[index], position = new float[3],
                material = "PVC", diameter = 0.25f, length = 1f, max_pressure = 70f, flow_resistance = 1f,
                open = true, opening = 1f, status = "normal"
            };
            switch (part.type)
            {
                case "pipe":
                    part.length = 2f;
                    part.ports = new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) };
                    break;
                case "curved-pipe":
                    part.length = 1.2f;
                    part.ports = new[] { Port("inlet", -0.62f, 0f), Port("outlet", 0f, -0.62f) };
                    break;
                case "valve":
                    part.material = "Brass"; part.length = 0.78f; part.max_pressure = 150f;
                    part.ports = new[] { Port("inlet", -0.39f, 0f), Port("outlet", 0.39f, 0f) };
                    break;
                case "tap":
                    part.material = "Chrome"; part.max_pressure = 120f;
                    part.ports = new[] { Port("inlet", -0.5f, 0f), Port("outlet", 0.34f, 0.23f) };
                    break;
                case "tank":
                    part.material = "Steel"; part.max_pressure = 200f; part.pressure = 40f;
                    part.ports = new[] { new PipeLabPortDto { id = "inlet", direction = "bidirectional", position = new[] { 0.59f, 0.25f, 0f }, vector = new[] { 0f, 1f, 0f }, diameter = 0.25f } };
                    break;
                default:
                    part.material = "Steel"; part.max_pressure = 100f; part.pressure = 40f;
                    part.ports = new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) };
                    break;
            }
            return part;
        }

        private static PipeLabPortDto Port(string id, float x, float z)
        {
            return new PipeLabPortDto
            {
                id = id, direction = "bidirectional", diameter = 0.25f, position = new[] { x, 0f, z },
                vector = new[] { x == 0f ? 0f : Mathf.Sign(x), 0f, z == 0f ? 0f : Mathf.Sign(z) }
            };
        }

        private void Update()
        {
            if (panel == null) return;
            // The head pose is not valid in the first frames on a headset.
            if (!placedInFrontOfUser && Time.timeSinceLevelLoad > 0.6f && Camera.main != null)
            {
                PlaceInFrontOfUser();
                placedInFrontOfUser = true;
            }
            for (int i = 0; i < cells.Count; i++) cells[i].Spin(SpinDegreesPerSecond * Time.deltaTime);

            if (pressedIndex >= 0) UpdatePress();
            else if (armedIndex >= 0) UpdateArmed();
        }

        internal void BeginPress(int index, IMixedRealityPointer pointer)
        {
            if (pressedIndex >= 0)
            {
                // A finger enters the touch volume just before it pinches: let the grab take over.
                bool grabTakesOver = pressedIndex == index && !dragging && activePointer is PokePointer && !(pointer is PokePointer);
                if (!grabTakesOver) return;
            }
            pressedIndex = index;
            activePointer = pointer;
            usingMouse = pointer == null;
            dragging = false;
            if (!TryGetPose(pointer, out Pose pose)) { CancelPress(); return; }
            pressNear = pose.near;
            pressOrigin = pose.origin;
            pressDirection = pose.direction;
            cells[index].SetPressed(true);
        }

        internal void EndPress(IMixedRealityPointer pointer)
        {
            if (pressedIndex < 0 || !ReferenceEquals(pointer, activePointer)) return;
            UpdatePress();
            int index = pressedIndex;
            bool wasDragging = dragging;
            bool drop = hasDrop;
            CancelPress();
            if (!wasDragging)
            {
                if (armedIndex == index) Disarm();
                else Arm(index);
            }
            else
            {
                Disarm();
                if (drop) Place(index);
            }
        }

        private void UpdatePress()
        {
            if (!TryGetPose(activePointer, out Pose pose)) { CancelPress(); return; }
            if (!dragging)
            {
                bool moved = pressNear
                    ? (pose.origin - pressOrigin).sqrMagnitude > NearTapTravel * NearTapTravel
                    : Vector3.Angle(pressDirection, pose.direction) > FarTapDegrees;
                if (!moved) return;
                dragging = true;
                HideGhost(armedIndex);
                SetHint("Release to place");
            }
            UpdateDrop(pressedIndex, pose);
        }

        private void CancelPress()
        {
            HideGhost(pressedIndex);
            if (pressedIndex >= 0) cells[pressedIndex].SetPressed(false);
            pressedIndex = -1;
            activePointer = null;
            usingMouse = false;
            dragging = false;
            hasDrop = false;
            if (armedIndex < 0) SetHint(IdleHint);
        }

        private void Arm(int index)
        {
            Disarm();
            armedIndex = index;
            armedFrame = Time.frameCount;
            cells[index].SetArmed(true);
            SetHint("Tap a spot to place the " + PartLabels[index].ToLowerInvariant());
        }

        private void Disarm()
        {
            if (armedIndex < 0) return;
            HideGhost(armedIndex);
            cells[armedIndex].SetArmed(false);
            armedIndex = -1;
            hasDrop = false;
            SetHint(IdleHint);
        }

        private void UpdateArmed()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { Disarm(); return; }
            IMixedRealityInputSystem input = CoreServices.InputSystem;
            IMixedRealityPointer pointer = input?.FocusProvider?.PrimaryPointer;
            if (input != null && pointer == null) { HideGhost(armedIndex); hasDrop = false; return; }
            if (!TryGetPose(pointer, out Pose pose)) return;
            UpdateDrop(armedIndex, pose);
            if (input == null && Time.frameCount > armedFrame + 1 && Input.GetMouseButtonDown(0) && hasDrop &&
                (EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject()))
                PlaceArmed();
        }

        private void PlaceArmed()
        {
            int index = armedIndex;
            Disarm();
            Place(index);
        }

        private void Place(int index)
        {
            if (client != null) client.CreateComponent(PartTypes[index], PartNames[index], PipeLabCoordinates.ToProject(dropUnity));
        }

        private bool TryGetPose(IMixedRealityPointer pointer, out Pose pose)
        {
            pose = default;
            if (pointer != null)
            {
                // Pointers are Unity objects and are destroyed when a hand is lost.
                if (pointer is Object unityObject && unityObject == null) return false;
                pose.near = pointer is IMixedRealityNearPointer;
                if (!pose.near && pointer.Rays != null && pointer.Rays.Length > 0)
                {
                    pose.origin = pointer.Rays[0].Origin;
                    pose.direction = pointer.Rays[0].Direction;
                    return pose.direction.sqrMagnitude > 0.0001f;
                }
                pose.origin = pointer.Position;
                pose.direction = pointer.Rotation * Vector3.forward;
                return true;
            }
            if (!usingMouse && CoreServices.InputSystem != null) return false;
            Camera view = Camera.main;
            if (view == null) return false;
            Ray ray = view.ScreenPointToRay(Input.mousePosition);
            pose.origin = ray.origin;
            pose.direction = ray.direction;
            return true;
        }

        private void UpdateDrop(int index, Pose pose)
        {
            hasDrop = false;
            if (!UpdateMapping())
            {
                HideGhost(index);
                SetHint("Waiting for the website project");
                return;
            }
            if (IsOverPalette(pose)) { HideGhost(index); return; }

            float baseHeight = PartTypes[index] == "tank" ? TankHeight : PipeHeight;
            bool freeHeight = pose.near;
            Vector3 world;
            if (pose.near) world = pose.origin;
            else if (Physics.Raycast(pose.origin, pose.direction, out RaycastHit hit, Mathf.Infinity) &&
                     hit.transform.IsChildOf(projectRenderer.ContentRoot))
            {
                // Pointing at a part: drop at its height, so the new part can join its ports.
                world = hit.point;
                freeHeight = true;
            }
            else
            {
                Vector3 up = mapRotation * Vector3.up;
                Vector3 onPlane = ToWorld(new Vector3(mapContentOrigin.x, baseHeight, mapContentOrigin.z));
                var plane = new Plane(up, onPlane);
                if (!plane.Raycast(new Ray(pose.origin, pose.direction), out float distance) ||
                    distance > MaxPlacementRange * Mathf.Max(worldPerUnit, 0.1f) + Vector3.Distance(pose.origin, onPlane))
                {
                    HideGhost(index);
                    return;
                }
                world = pose.origin + pose.direction.normalized * distance;
            }

            Vector3 content = mapContentOrigin + Quaternion.Inverse(mapRotation) * (world - mapWorldOrigin) / worldPerUnit;
            content.x = Mathf.Round(content.x / GridStep) * GridStep;
            content.z = Mathf.Round(content.z / GridStep) * GridStep;
            content.y = freeHeight
                ? baseHeight + Mathf.Max(0f, Mathf.Round((content.y - baseHeight) / GridStep) * GridStep)
                : baseHeight;
            dropUnity = content;
            hasDrop = true;

            GameObject ghost = GetGhost(index);
            ghost.transform.SetPositionAndRotation(ToWorld(content), mapRotation);
            ghost.transform.localScale = Vector3.one * worldPerUnit;
            if (!ghost.activeSelf) ghost.SetActive(true);
        }

        private bool IsOverPalette(Pose pose)
        {
            Vector3 local = panel.InverseTransformPoint(pose.origin);
            if (!pose.near)
            {
                Vector3 direction = panel.InverseTransformDirection(pose.direction);
                if (Mathf.Abs(direction.z) < 0.0001f) return false;
                float distance = -local.z / direction.z;
                if (distance < 0f) return false;
                local += direction * distance;
            }
            return Mathf.Abs(local.x) < panelMetres.x * 0.5f && Mathf.Abs(local.y) < panelMetres.y * 0.5f && Mathf.Abs(local.z) < 0.07f;
        }

        /// <summary>
        /// Works out how world space maps to content space by sampling the renderer, so this
        /// stays right whichever way the table is moved or scaled. Resampled only on change.
        /// </summary>
        private bool UpdateMapping()
        {
            if (projectRenderer == null || projectRenderer.ContentRoot == null || client?.CurrentProject == null) { mapped = false; return false; }
            Transform root = projectRenderer.ContentRoot;
            Matrix4x4 matrix = root.localToWorldMatrix;
            if (mapped && matrix == mappedMatrix && Mathf.Approximately(mappedScale, projectRenderer.WorldScale)) return true;
            mapped = false;
            mapWorldOrigin = root.position;
            mapRotation = root.rotation;
            if (!projectRenderer.TryGetProjectPositionFromWorld(mapWorldOrigin, false, out float[] origin) ||
                !projectRenderer.TryGetProjectPositionFromWorld(mapWorldOrigin + mapRotation * Vector3.right, false, out float[] right)) return false;
            mapContentOrigin = PipeLabCoordinates.ToUnity(origin);
            float unitsPerMetre = (PipeLabCoordinates.ToUnity(right) - mapContentOrigin).magnitude;
            if (unitsPerMetre < 0.0001f) return false;
            worldPerUnit = 1f / unitsPerMetre;
            mappedMatrix = matrix;
            mappedScale = projectRenderer.WorldScale;
            mapped = true;
            return true;
        }

        private Vector3 ToWorld(Vector3 content) => mapWorldOrigin + mapRotation * (content - mapContentOrigin) * worldPerUnit;

        private GameObject GetGhost(int index)
        {
            if (ghosts[index] != null) return ghosts[index];
            GameObject ghost = BuildModel(index, null);
            ghost.name = "PipeLab placement preview " + PartLabels[index];
            Material highlight = PipeLabMaterials.Get("Selected");
            foreach (Renderer view in ghost.GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = view.sharedMaterials;
                for (int i = 0; i < materials.Length; i++) materials[i] = highlight;
                view.sharedMaterials = materials;
                view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            ghosts[index] = ghost;
            return ghost;
        }

        private void HideGhost(int index)
        {
            if (index >= 0 && ghosts[index] != null && ghosts[index].activeSelf) ghosts[index].SetActive(false);
        }

        private void SetHint(string value)
        {
            if (hint != null && !ReferenceEquals(hint.text, value) && hint.text != value) hint.text = value;
        }

        // Registered globally, so a tap on empty space places the armed part.
        void IMixedRealityPointerHandler.OnPointerClicked(MixedRealityPointerEventData eventData)
        {
            if (armedIndex < 0 || pressedIndex >= 0 || Time.frameCount <= armedFrame + 1) return;
            GameObject target = eventData.Pointer?.Result?.CurrentPointerTarget;
            if (target != null && (target.transform.IsChildOf(panel) || target.GetComponentInParent<Canvas>() != null)) return;
            if (TryGetPose(eventData.Pointer, out Pose pose)) UpdateDrop(armedIndex, pose);
            if (hasDrop) PlaceArmed();
        }

        void IMixedRealityPointerHandler.OnPointerDown(MixedRealityPointerEventData eventData) { }
        void IMixedRealityPointerHandler.OnPointerDragged(MixedRealityPointerEventData eventData) { }
        void IMixedRealityPointerHandler.OnPointerUp(MixedRealityPointerEventData eventData) { }
    }

    /// <summary>One part in the palette. Forwards presses from MRTK, or from the mouse when MRTK is absent.</summary>
    public sealed class PipeLabPaletteCell : MonoBehaviour, IMixedRealityPointerHandler, IMixedRealityFocusHandler,
        IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private PipeLabPartsPalette owner;
        private int index;
        private Transform spinner;
        private const float PressDepth = 0.005f;

        private Transform turntable;
        private Image tile;
        private TextMeshProUGUI label;
        private float restDepth;
        private bool armed, hovered, pressed;

        internal void Initialize(PipeLabPartsPalette palette, int partIndex, Transform model, Transform pivot, Image background, TextMeshProUGUI caption)
        {
            owner = palette;
            index = partIndex;
            spinner = model;
            turntable = pivot;
            restDepth = pivot.localPosition.z;
            tile = background;
            label = caption;
        }

        // Neither an exit nor a release arrives when the palette is hidden under a pointer.
        private void OnDisable()
        {
            hovered = pressed = false;
            if (tile != null) Refresh();
        }

        internal void Spin(float degrees) => spinner.Rotate(0f, degrees, 0f, Space.Self);

        internal void SetArmed(bool value) { armed = value; Refresh(); }
        internal void SetPressed(bool value) { pressed = value; Refresh(); }
        private void SetHovered(bool value) { hovered = value; Refresh(); }

        private void Refresh()
        {
            tile.color = armed
                ? pressed ? PipeLabUiTheme.AccentPressed : hovered ? PipeLabUiTheme.AccentHover : PipeLabUiTheme.Accent
                : pressed ? PipeLabUiTheme.Primary : hovered ? PipeLabUiTheme.SurfaceHover : PipeLabUiTheme.SurfaceRaised;
            label.color = armed ? PipeLabUiTheme.TextOnAccent : PipeLabUiTheme.Text;
            // The miniature sinks toward the panel while it is pressed.
            Vector3 position = turntable.localPosition;
            position.z = restDepth + (pressed ? PressDepth : 0f);
            turntable.localPosition = position;
        }

        void IMixedRealityFocusHandler.OnFocusEnter(FocusEventData eventData) => SetHovered(true);
        void IMixedRealityFocusHandler.OnFocusExit(FocusEventData eventData) => SetHovered(false);
        void IPointerEnterHandler.OnPointerEnter(PointerEventData eventData) => SetHovered(true);
        void IPointerExitHandler.OnPointerExit(PointerEventData eventData) => SetHovered(false);

        void IMixedRealityPointerHandler.OnPointerDown(MixedRealityPointerEventData eventData)
        {
            owner.BeginPress(index, eventData.Pointer);
            eventData.Use();
        }

        void IMixedRealityPointerHandler.OnPointerUp(MixedRealityPointerEventData eventData)
        {
            owner.EndPress(eventData.Pointer);
            eventData.Use();
        }

        void IMixedRealityPointerHandler.OnPointerDragged(MixedRealityPointerEventData eventData) => eventData.Use();
        void IMixedRealityPointerHandler.OnPointerClicked(MixedRealityPointerEventData eventData) => eventData.Use();

        void IPointerDownHandler.OnPointerDown(PointerEventData eventData)
        {
            if (CoreServices.InputSystem == null && eventData.button == PointerEventData.InputButton.Left) owner.BeginPress(index, null);
        }

        void IPointerUpHandler.OnPointerUp(PointerEventData eventData)
        {
            if (CoreServices.InputSystem == null && eventData.button == PointerEventData.InputButton.Left) owner.EndPress(null);
        }
    }
}
