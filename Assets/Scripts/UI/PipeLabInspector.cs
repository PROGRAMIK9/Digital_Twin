using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// Card for the selected part. It floats above the whole network, in line with the part, and
    /// faces the user. If the network is too tall for that, it comes in front instead. It holds
    /// still for small head movements and whenever a pointer is on it.
    /// The card is its own scene root, so scaling the pipe network never scales the text.
    /// </summary>
    public sealed class PipeLabInspector : MonoBehaviour
    {
        private const float Width = 220f;
        private const float Height = 226f;
        private const float Metres = 0.001f;
        private const float Gap = 0.05f;
        // Clears the table bar, which stands up to 0.1 m in front of the network.
        private const float FrontClearance = 0.16f;
        private const float MinDistance = 0.4f;
        private const float ReadableDistance = 1f;
        private const float Deadband = 0.04f;
        // Slopes are offset over distance, so 0.36 is about 20 degrees.
        private const float SideLimit = 0.36f;          // inside the inner edges of the side panels
        private const float HighestTop = 0.36f;
        private const float HighestTopReturn = 0.3f;
        private const float ComfortableSlope = -0.1f;
        private const float SteepestCentre = 0.5f;
        private const float DeadbandDegrees = 6f;

        private PipeLabProjectClient client;
        private PipeLabProjectRenderer projectRenderer;
        private bool subscribed;

        private Transform card;
        private TextMeshProUGUI title;
        private TextMeshProUGUI subtitle;
        private TextMeshProUGUI pressureText;
        private TextMeshProUGUI flowText;
        private TextMeshProUGUI statusText;
        private Image pressureFill;
        private RectTransform pressureFillRect;
        private RectTransform actions;
        private RectTransform confirm;
        private Button valveButton;
        private TextMeshProUGUI valveLabel;
        private float barWidth;

        private string selectedId;
        private GameObject view;
        private readonly List<Renderer> viewRenderers = new List<Renderer>();
        private readonly List<MeshRenderer> partMeshes = new List<MeshRenderer>();
        private Bounds networkBounds;                   // in ContentRoot space
        private bool hasNetworkBounds;
        private int networkRefreshes;
        private bool inFront;
        private bool frontBelow;
        private PipeLabHoverTracker hover;
        private bool snapToTarget = true;
        private bool settling;

        public void SetReferences(PipeLabProjectClient projectClient, PipeLabProjectRenderer renderer)
        {
            Unsubscribe();
            client = projectClient;
            projectRenderer = renderer;
            if (isActiveAndEnabled) Subscribe();
        }

        private void Start()
        {
            BuildCard();
            card.gameObject.SetActive(false);
            if (projectRenderer != null && client != null && !string.IsNullOrEmpty(projectRenderer.SelectedComponentId))
                OnComponentSelected(client.FindComponent(projectRenderer.SelectedComponentId));
        }

        private void OnEnable() => Subscribe();

        private void OnDisable()
        {
            Unsubscribe();
            Hide();
        }

        private void OnDestroy()
        {
            if (card != null) Destroy(card.gameObject);
        }

        private void Subscribe()
        {
            if (subscribed || client == null || projectRenderer == null) return;
            projectRenderer.ComponentSelected += OnComponentSelected;
            projectRenderer.LayoutChanged += OnLayoutChanged;
            client.SnapshotLoaded += OnSnapshotLoaded;
            networkRefreshes = 2;
            subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!subscribed) return;
            if (projectRenderer != null)
            {
                projectRenderer.ComponentSelected -= OnComponentSelected;
                projectRenderer.LayoutChanged -= OnLayoutChanged;
            }
            if (client != null) client.SnapshotLoaded -= OnSnapshotLoaded;
            subscribed = false;
        }

        private void BuildCard()
        {
            float pad = PipeLabUiTheme.Padding;
            float inner = Width - pad * 2f;
            var size = new Vector2(Width, Height);
            card = new GameObject("PipeLab inspector").transform;
            var canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(card, false);
            hover = canvasObject.AddComponent<PipeLabHoverTracker>();
            PipeLabUiTheme.MakeWorldCanvas(canvasObject.GetComponent<Canvas>(), size, Width * Metres);
            RectTransform surface = PipeLabUiTheme.BorderedPanel(canvasObject.transform, "Surface", Vector2.zero, size, PipeLabUiTheme.Surface,
                PipeLabUiTheme.CardRadius);

            float closeSize = PipeLabUiTheme.MinTouchTarget;
            title = PipeLabUiTheme.Label(surface, "Name", string.Empty, new Vector2(pad, pad), new Vector2(inner - closeSize - 6f, 22f),
                PipeLabUiTheme.FontTitle, PipeLabUiTheme.Text);
            PipeLabUiTheme.Button(surface, "Close", "\u00D7", new Vector2(Width - pad - closeSize, pad), Vector2.one * closeSize,
                PipeLabUiTheme.ButtonStyle.Secondary, CloseCard).GetComponentInChildren<TextMeshProUGUI>().fontSize = PipeLabUiTheme.FontTitle;
            subtitle = PipeLabUiTheme.Label(surface, "Type and material", string.Empty, new Vector2(pad, 34f), new Vector2(inner - closeSize - 6f, 16f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);

            // Pressure is what the card is for, so it is the largest reading.
            float y = 60f;
            Caption(surface, "Pressure", y);
            pressureText = Value(surface, "Pressure value", y, PipeLabUiTheme.FontValue);
            RectTransform track = PipeLabUiTheme.Panel(surface, "Pressure bar", new Vector2(pad, y + 23f), new Vector2(inner, 10f), PipeLabUiTheme.Track);
            barWidth = inner;
            pressureFillRect = PipeLabUiTheme.Panel(track, "Fill", Vector2.zero, new Vector2(0f, 10f), PipeLabUiTheme.Water);
            pressureFill = pressureFillRect.GetComponent<Image>();
            pressureFill.raycastTarget = false;
            RectTransform mark = PipeLabUiTheme.Group(track, "Warning level", new Vector2(inner * PipeLabLoadChart.WarnAt, 0f), new Vector2(0.8f, 10f));
            var markImage = mark.gameObject.AddComponent<Image>();
            markImage.color = PipeLabUiTheme.TextMuted;
            markImage.raycastTarget = false;

            y = 101f;
            Caption(surface, "Flow", y);
            flowText = Value(surface, "Flow value", y, PipeLabUiTheme.FontBody);
            y = 123f;
            Caption(surface, "Status", y);
            statusText = Value(surface, "Status value", y, PipeLabUiTheme.FontBody);

            const float footer = 68f;
            float footerTop = Height - pad - footer;
            float half = (inner - PipeLabUiTheme.Gap) * 0.5f;
            float row = footer - PipeLabUiTheme.ControlHeight;
            actions = PipeLabUiTheme.Group(surface, "Actions", new Vector2(pad, footerTop), new Vector2(inner, footer));
            valveButton = PipeLabUiTheme.Button(actions, "Open or close", "Close", new Vector2(0f, row), new Vector2(half, PipeLabUiTheme.ControlHeight),
                PipeLabUiTheme.ButtonStyle.Primary, ToggleValve);
            valveLabel = valveButton.GetComponentInChildren<TextMeshProUGUI>();
            PipeLabUiTheme.Button(actions, "Delete", "Delete", new Vector2(half + PipeLabUiTheme.Gap, row), new Vector2(half, PipeLabUiTheme.ControlHeight),
                PipeLabUiTheme.ButtonStyle.Secondary, () => ShowConfirm(true));

            // "Keep" sits where Delete was, so a double press cannot delete by accident.
            confirm = PipeLabUiTheme.Group(surface, "Confirm delete", new Vector2(pad, footerTop), new Vector2(inner, footer));
            PipeLabUiTheme.Label(confirm, "Question", "Delete here and on the website?", Vector2.zero, new Vector2(inner, row - 6f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.Warning);
            PipeLabUiTheme.Button(confirm, "Confirm", "Delete part", new Vector2(0f, row), new Vector2(half, PipeLabUiTheme.ControlHeight),
                PipeLabUiTheme.ButtonStyle.Danger, DeletePart);
            PipeLabUiTheme.Button(confirm, "Cancel", "Keep", new Vector2(half + PipeLabUiTheme.Gap, row), new Vector2(half, PipeLabUiTheme.ControlHeight),
                PipeLabUiTheme.ButtonStyle.Secondary, () => ShowConfirm(false));
            ShowConfirm(false);
        }

        private static TextMeshProUGUI Value(Transform parent, string name, float y, float fontSize) =>
            PipeLabUiTheme.Label(parent, name, string.Empty, new Vector2(PipeLabUiTheme.Padding + 58f, y),
                new Vector2(Width - PipeLabUiTheme.Padding * 2f - 58f, 20f), fontSize, PipeLabUiTheme.Text, TextAlignmentOptions.Right);

        private static void Caption(Transform parent, string text, float y)
        {
            PipeLabUiTheme.Label(parent, text + " caption", text, new Vector2(PipeLabUiTheme.Padding, y), new Vector2(62f, 20f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);
        }

        private void OnComponentSelected(PipeLabComponentDto part)
        {
            if (card == null) return;
            if (part == null) { Hide(); return; }
            if (selectedId != part.id)
            {
                selectedId = part.id;
                view = null;
                if (!hasNetworkBounds) networkRefreshes = 2;
                ShowConfirm(false);
            }
            Refresh(part);
        }

        private void OnSnapshotLoaded(PipeLabProjectSnapshot snapshot)
        {
            // A dropped part is already in place when its snapshot arrives, so no layout event follows.
            networkRefreshes = 2;
            if (selectedId == null) return;
            PipeLabComponentDto part = client.FindComponent(selectedId);
            if (part == null) Hide();
            else Refresh(part);
        }

        // The renderer can rebuild a model under the same root, for example after a size change.
        private void OnLayoutChanged()
        {
            view = null;
            // Replaced models are only gone in the next frame, so measure twice.
            networkRefreshes = 2;
        }

        private void Refresh(PipeLabComponentDto part)
        {
            if (card == null) return;
            title.text = string.IsNullOrWhiteSpace(part.name) ? TypeName(part.type) : part.name;
            subtitle.text = string.IsNullOrWhiteSpace(part.material) ? TypeName(part.type)
                : part.material + " " + TypeName(part.type).ToLowerInvariant();

            bool operable = part.type == "valve" || part.type == "tap";
            valveButton.gameObject.SetActive(operable);
            valveLabel.text = (part.open ? "Close " : "Open ") + (part.type == "tap" ? "tap" : "valve");

            bool simulated = client.SimulationActive;
            float ratio = simulated && part.max_pressure > 0f ? Mathf.Clamp01(part.pressure / part.max_pressure) : 0f;
            pressureText.text = simulated
                ? Number(part.pressure, "0.0") + " of " + Number(part.max_pressure, "0") + " PSI"
                : "Max " + Number(part.max_pressure, "0") + " PSI";
            pressureFillRect.sizeDelta = new Vector2(barWidth * ratio, pressureFillRect.sizeDelta.y);
            pressureFill.enabled = ratio > 0.01f;
            pressureFill.color = ratio >= 1f ? PipeLabUiTheme.Error : ratio > PipeLabLoadChart.WarnAt ? PipeLabUiTheme.Warning : PipeLabUiTheme.Water;
            flowText.text = simulated ? Number(part.flow, "0.0") + " L/min" : "Not simulated";

            string state = simulated ? "Within its limit" : "Not running";
            Color color = simulated ? PipeLabUiTheme.Good : PipeLabUiTheme.TextMuted;
            if (part.burst) { state = "Burst"; color = PipeLabUiTheme.Error; }
            else if (part.status == "failed") { state = "Failed"; color = PipeLabUiTheme.Error; }
            else if (part.status == "warning")
            {
                // The server also warns about parts that are worn out at a safe pressure.
                state = simulated && ratio <= PipeLabLoadChart.WarnAt ? "Wearing out" : "Near its limit";
                color = PipeLabUiTheme.Warning;
            }
            else if (part.status == "repaired") { state = "Repaired"; color = PipeLabUiTheme.Good; }
            if (operable && !part.burst) state += part.open ? ", open" : ", closed";
            statusText.text = state;
            statusText.color = color;
        }

        private static string Number(float value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

        private static string TypeName(string type)
        {
            switch (type)
            {
                case "pipe": return "Pipe";
                case "curved-pipe": return "90° elbow";
                case "valve": return "Ball valve";
                case "tap": return "Outlet tap";
                case "tank": return "Pressure tank";
                case "custom": return "Custom part";
                default: return string.IsNullOrEmpty(type) ? "Part" : type;
            }
        }

        private void ToggleValve()
        {
            if (selectedId != null) client.ToggleValve(selectedId);
        }

        private void ShowConfirm(bool show)
        {
            if (actions == null) return;
            actions.gameObject.SetActive(!show);
            confirm.gameObject.SetActive(show);
        }

        private void DeletePart()
        {
            string id = selectedId;
            CloseCard();
            if (id != null) client.DeleteComponent(id);
        }

        private void CloseCard()
        {
            Hide();
            if (projectRenderer != null) projectRenderer.Select(null);
        }

        private void Hide()
        {
            selectedId = null;
            view = null;
            viewRenderers.Clear();
            snapToTarget = true;
            ShowConfirm(false);
            if (card != null && card.gameObject.activeSelf) card.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (selectedId == null || card == null || projectRenderer == null) return;
            Camera head = Camera.main;
            // Hidden while the part is being dragged, so it does not sit in the way.
            bool visible = head != null && projectRenderer.TryGetView(selectedId, out GameObject current) && current != null && !client.IsLocked(selectedId);
            if (!visible)
            {
                if (card.gameObject.activeSelf) card.gameObject.SetActive(false);
                snapToTarget = true;
                networkRefreshes = 2;
                return;
            }
            projectRenderer.TryGetView(selectedId, out current);
            if (current != view || HasDestroyedRenderer())
            {
                view = current;
                view.GetComponentsInChildren(viewRenderers);
            }
            if (networkRefreshes > 0)
            {
                networkRefreshes--;
                MeasureNetwork();
            }
            if (!hasNetworkBounds || !TryGetBounds(out Bounds bounds)) return;
            // Hold still under a hand or ray, so the buttons can be pressed.
            if (hover.Hovered && !snapToTarget) return;

            Transform eye = head.transform;
            FindPlace(eye, bounds, out Vector3 targetPosition, out float scale);
            Quaternion targetRotation = Quaternion.LookRotation(targetPosition - eye.position, Vector3.up);

            if (!card.gameObject.activeSelf) card.gameObject.SetActive(true);
            if (snapToTarget)
            {
                card.SetPositionAndRotation(targetPosition, targetRotation);
                card.localScale = Vector3.one * scale;
                snapToTarget = false;
                settling = false;
                return;
            }
            float offset = Vector3.Distance(card.position, targetPosition);
            float turn = Quaternion.Angle(card.rotation, targetRotation);
            if (offset > Deadband * scale || turn > DeadbandDegrees) settling = true;
            if (!settling) return;
            float blend = 1f - Mathf.Exp(-8f * Time.deltaTime);
            card.SetPositionAndRotation(Vector3.Lerp(card.position, targetPosition, blend), Quaternion.Slerp(card.rotation, targetRotation, blend));
            card.localScale = Vector3.one * Mathf.Lerp(card.localScale.x, scale, blend);
            if (offset < 0.002f * scale && turn < 0.5f) settling = false;
        }

        /// <summary>Chooses a spot above the network, or in front of it when that would be too high.</summary>
        private void FindPlace(Transform eye, Bounds part, out Vector3 position, out float scale)
        {
            Transform root = projectRenderer.ContentRoot;
            Vector3 forward = Vector3.ProjectOnPlane(root.TransformPoint(networkBounds.center) - eye.position, Vector3.up);
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.ProjectOnPlane(eye.forward, Vector3.up);
            forward = forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward.normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            float top = float.MinValue, front = float.MaxValue, left = float.MaxValue, rightmost = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = root.TransformPoint(Corner(networkBounds, i)) - eye.position;
                float depth = Vector3.Dot(corner, forward);
                float side = Vector3.Dot(corner, right) / Mathf.Max(depth, 0.1f);
                top = Mathf.Max(top, corner.y);
                front = Mathf.Min(front, depth);
                left = Mathf.Min(left, side);
                rightmost = Mathf.Max(rightmost, side);
            }

            Vector3 toPart = part.center - eye.position;
            float partDepth = Mathf.Max(Vector3.Dot(toPart, forward), 0.1f);
            float partSide = Vector3.Dot(toPart, right) / partDepth;

            // Above: at the network's front, so no part can stand between the card and the user.
            float distance = Mathf.Max(front, MinDistance);
            scale = Mathf.Max(1f, distance / ReadableDistance);
            float cardTop = top + Gap + Height * Metres * scale;
            inFront = cardTop / distance > (inFront ? HighestTopReturn : HighestTop);
            if (!inFront)
            {
                float half = Width * 0.5f * Metres * scale / distance;
                float slope = ClampSide(partSide, Mathf.Max(left, -SideLimit) + half, Mathf.Min(rightmost, SideLimit) - half);
                position = eye.position + forward * distance + right * (slope * distance) +
                           Vector3.up * (top + Gap + Height * 0.5f * Metres * scale);
                return;
            }

            // In front: nearer than every part and the table bar, below or above the selected part.
            distance = Mathf.Max(front - FrontClearance, MinDistance);
            scale = Mathf.Max(1f, distance / ReadableDistance);
            float halfWidth = Width * 0.5f * Metres * scale / distance;
            float halfHeight = Height * 0.5f * Metres * scale / distance;
            float margin = Gap / distance;
            float reach = Mathf.Abs(forward.x) * part.extents.x + Mathf.Abs(forward.z) * part.extents.z;
            float nearDepth = Mathf.Max(partDepth - reach, 0.1f);
            float partHeight = part.extents.y / nearDepth;
            float middle = toPart.y / partDepth;
            float below = middle - partHeight - halfHeight - margin;
            float above = middle + partHeight + halfHeight + margin;
            float belowCost = Mathf.Abs(below - ComfortableSlope) - (frontBelow ? 0.1f : 0f);
            float aboveCost = Mathf.Abs(above - ComfortableSlope) - (frontBelow ? 0f : 0.1f);
            frontBelow = belowCost <= aboveCost;
            float vertical = frontBelow ? below : above;
            float lateral = ClampSide(partSide, -SideLimit + halfWidth, SideLimit - halfWidth);
            if (Mathf.Abs(vertical) > SteepestCentre)
            {
                // The part itself is too tall to clear that way: go beside it, toward the middle.
                float partWidth = (Mathf.Abs(right.x) * part.extents.x + Mathf.Abs(right.z) * part.extents.z) / nearDepth;
                lateral = partSide + (partSide > 0f ? -1f : 1f) * (partWidth + halfWidth + margin);
                vertical = ComfortableSlope;
            }
            position = eye.position + (forward + right * lateral + Vector3.up * vertical) * distance;
        }

        // A range narrower than the card has its limits crossed, so use the middle.
        private static float ClampSide(float value, float min, float max) => min > max ? (min + max) * 0.5f : Mathf.Clamp(value, min, max);

        /// <summary>Measures all parts once per layout change. Flow effects and the table bar are left out.</summary>
        private void MeasureNetwork()
        {
            hasNetworkBounds = false;
            PipeLabComponentDto[] components = client.CurrentProject?.components;
            if (components == null) return;
            Matrix4x4 toRoot = projectRenderer.ContentRoot.worldToLocalMatrix;
            foreach (PipeLabComponentDto component in components)
            {
                if (component == null || !projectRenderer.TryGetView(component.id, out GameObject part) || part == null) continue;
                part.GetComponentsInChildren(partMeshes);
                foreach (MeshRenderer mesh in partMeshes)
                {
                    if (!mesh.enabled) continue;
                    Matrix4x4 matrix = toRoot * mesh.transform.localToWorldMatrix;
                    Bounds local = mesh.localBounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 point = matrix.MultiplyPoint3x4(Corner(local, i));
                        if (hasNetworkBounds) networkBounds.Encapsulate(point);
                        else { networkBounds = new Bounds(point, Vector3.zero); hasNetworkBounds = true; }
                    }
                }
            }
            partMeshes.Clear();
        }

        private static Vector3 Corner(Bounds bounds, int index) => bounds.center + Vector3.Scale(bounds.extents,
            new Vector3((index & 1) == 0 ? -1f : 1f, (index & 2) == 0 ? -1f : 1f, (index & 4) == 0 ? -1f : 1f));
        // Replaced models are destroyed at the end of the frame, so the list can go stale once more.
        private bool HasDestroyedRenderer()
        {
            for (int i = 0; i < viewRenderers.Count; i++) if (viewRenderers[i] == null) return true;
            return false;
        }

        private bool TryGetBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            for (int i = 0; i < viewRenderers.Count; i++)
            {
                Renderer part = viewRenderers[i];
                if (part == null || !part.enabled) continue;
                if (any) bounds.Encapsulate(part.bounds);
                else { bounds = part.bounds; any = true; }
            }
            return any;
        }
    }

    /// <summary>Reports whether any hand, ray or mouse pointer is on a canvas.</summary>
    [DisallowMultipleComponent]
    public sealed class PipeLabHoverTracker : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        private readonly HashSet<int> pointers = new HashSet<int>();

        public bool Hovered => pointers.Count > 0;

        public void OnPointerEnter(PointerEventData eventData) => pointers.Add(eventData.pointerId);
        public void OnPointerExit(PointerEventData eventData) => pointers.Remove(eventData.pointerId);

        // No exit event arrives if the canvas is hidden under a pointer.
        private void OnDisable() => pointers.Clear();
    }
}