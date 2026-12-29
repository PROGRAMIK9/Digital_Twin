using System;
using System.Collections;
using System.Globalization;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Utilities;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>World-space panel for the shared project: connection, pressure, simulation and server settings.</summary>
    public sealed class PipeLabControlPanel : MonoBehaviour
    {
        // 1 canvas pixel = 1 mm.
        private const float PanelWidth = 380f;
        private const float PanelHeight = 354f;
        private const float ContentWidth = PanelWidth - 2f * PipeLabUiTheme.Padding;
        private const float BodyTop = 40f;

        // Same range and step as the website's pressure control.
        private const float MaxPressure = 200f;
        private const float PressureStep = 5f;
        private const float StepperSendDelay = 0.5f;
        private const float PendingTimeout = 6f;
        private const float SimulationTimeout = 20f;

        private const float StartDistance = 0.75f;
        // The start layout keeps the panels' inner edges this far from centre, clear of the network.
        private const float HeadsetInnerEdge = 20.5f;
        private const float DesktopInnerEdge = 24.5f;

        private PipeLabProjectClient client;
        private PipeLabProjectRenderer projectRenderer;

        private RectTransform panel;
        private RectTransform mainPage;
        private RectTransform settingsPage;
        private TextMeshProUGUI titleLabel;
        private TextMeshProUGUI stateLabel;
        private TextMeshProUGUI verdictTitle;
        private TextMeshProUGUI verdictText;
        private TextMeshProUGUI settingsMessage;
        private TextMeshProUGUI followLabel;
        private TextMeshProUGUI settingsLabel;
        private TextMeshProUGUI simulateLabel;
        private Image stateDot;
        private PipeLabDial dial;
        private PipeLabLoadChart loads;
        private Slider pressureSlider;
        private PipeLabReleaseNotifier pressureRelease;
        private Button minusButton;
        private Button plusButton;
        private Button simulateButton;
        private Button recentreButton;
        private Button sensorRigButton;
        private TextMeshProUGUI sensorRigLabel;
        private TMP_InputField addressField;
        private TMP_InputField projectField;

        /// <summary>Raised after the network returns to its start position, so other panels can too.</summary>

        private bool subscribed;
        private bool simulationRequested;
        private float simulationDeadline;
        private float sendAt = -1f;
        private float pendingPressure = -1f;
        private float pendingUntil;

        public void SetReferences(PipeLabProjectClient projectClient, PipeLabProjectRenderer renderer)
        {
            Unsubscribe();
            client = projectClient;
            projectRenderer = renderer;
            if (panel == null) Build();
            if (isActiveAndEnabled) Subscribe();
        }

        private void OnEnable()
        {
            if (panel != null) panel.gameObject.SetActive(true);
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
            if (panel != null) panel.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (panel != null) Destroy(panel.gameObject);
        }

        private IEnumerator Start()
        {
            if (panel == null) Build();
            // A first guess; PipeLabPlacement puts everything right once the head is tracked.
            yield return null;
            PlaceInFrontOfUser();
        }

        private void Update()
        {
            if (sendAt >= 0f && Time.unscaledTime >= sendAt) SendPressure();
            if (simulationRequested && Time.unscaledTime >= simulationDeadline)
            {
                simulationRequested = false;
                RefreshSimulation();
            }
        }

        // ---------------------------------------------------------------- client events

        private void Subscribe()
        {
            if (subscribed || client == null || panel == null) return;
            subscribed = true;
            client.SnapshotLoaded += OnSnapshot;
            client.StatusChanged += OnStatus;
            client.LiveStateChanged += OnLiveState;
            client.SimulationCompleted += OnSimulationCompleted;
            if (projectRenderer != null)
            {
                projectRenderer.ComponentSelected += OnComponentSelected;
                loads.SetSelected(projectRenderer.SelectedComponentId);
            }
            RefreshAll();
        }

        private void Unsubscribe()
        {
            if (!subscribed) return;
            subscribed = false;
            if (projectRenderer != null) projectRenderer.ComponentSelected -= OnComponentSelected;
            if (client == null) return;
            client.SnapshotLoaded -= OnSnapshot;
            client.StatusChanged -= OnStatus;
            client.LiveStateChanged -= OnLiveState;
            client.SimulationCompleted -= OnSimulationCompleted;
        }

        private void OnSnapshot(PipeLabProjectSnapshot snapshot) => RefreshAll();
        private void OnComponentSelected(PipeLabComponentDto part) => loads.SetSelected(part?.id);
        private void OnLiveState(PipeLabLiveState state) => RefreshAll();

        private void OnStatus(string status)
        {
            // A failed simulation only reports through the status text.
            if (simulationRequested && status != null &&
                (status.StartsWith("Simulation", StringComparison.Ordinal) || status.StartsWith("Invalid simulation", StringComparison.Ordinal)))
                simulationRequested = false;
            RefreshState();
            RefreshSimulation();
        }

        private void OnSimulationCompleted(float flow)
        {
            simulationRequested = false;
            RefreshSimulation();
        }

        private void RefreshAll()
        {
            if (client == null || panel == null) return;
            titleLabel.text = client.CurrentProject != null && !string.IsNullOrWhiteSpace(client.CurrentProject.name)
                ? client.CurrentProject.name : "PipeLab";
            // Before the pressure, which needs the weakest part for the red band.
            RefreshSimulation();
            RefreshState();
            RefreshPressure();
            RefreshSensorRig();
        }

        private void RefreshState()
        {
            if (client == null || panel == null) return;
            Color color;
            string text;
            switch (client.LiveState)
            {
                case PipeLabLiveState.Live:
                    color = PipeLabUiTheme.Good;
                    text = "Live with website";
                    break;
                case PipeLabLiveState.Polling:
                    color = PipeLabUiTheme.Warning;
                    text = "Updates may lag";
                    break;
                default:
                    color = PipeLabUiTheme.Error;
                    text = "Not connected";
                    break;
            }
            stateDot.color = color;
            stateLabel.text = text;
            settingsMessage.text = "Now: " + (string.IsNullOrEmpty(client.Status) ? text : client.Status);
            settingsMessage.color = client.LiveState == PipeLabLiveState.Offline ? PipeLabUiTheme.Error : PipeLabUiTheme.TextMuted;

            pressureSlider.interactable = Ready;
            RefreshSteppers();
            recentreButton.interactable = projectRenderer != null;
        }

        private bool Ready => client != null && client.CurrentProject != null && client.LiveState != PipeLabLiveState.Offline;

        // ---------------------------------------------------------------- pressure

        private void RefreshPressure()
        {
            if (client.CurrentProject == null)
            {
                dial.SetValue(null);
                return;
            }
            float actual = client.CurrentProject.source_pressure;
            if (pendingPressure >= 0f)
            {
                // Do not jump back to the old value while the server is still catching up.
                if (!Mathf.Approximately(actual, pendingPressure) && Time.unscaledTime < pendingUntil) return;
                pendingPressure = -1f;
            }
            if (pressureRelease.Held || sendAt >= 0f) return;
            pressureSlider.SetValueWithoutNotify(actual / PressureStep);
            ShowPressure(actual);
        }

        private void ShowPressure(float value)
        {
            dial.SetValue(value);
            RefreshSteppers();
        }

        private void RefreshSteppers()
        {
            minusButton.interactable = Ready && pressureSlider.value > pressureSlider.minValue;
            plusButton.interactable = Ready && pressureSlider.value < pressureSlider.maxValue;
        }

        private void OnSliderMoved(float step)
        {
            ShowPressure(step * PressureStep);
            // Keyboard or programmatic changes have no release event, so they use the stepper delay.
            if (!pressureRelease.Held) sendAt = Time.unscaledTime + StepperSendDelay;
        }

        private void StepPressure(int direction)
        {
            pressureSlider.SetValueWithoutNotify(pressureSlider.value + direction);
            ShowPressure(pressureSlider.value * PressureStep);
            sendAt = Time.unscaledTime + StepperSendDelay;
        }

        private void SendPressure()
        {
            sendAt = -1f;
            if (client == null || client.CurrentProject == null) return;
            float value = Mathf.Clamp(pressureSlider.value * PressureStep, 0f, MaxPressure);
            if (Mathf.Approximately(value, client.CurrentProject.source_pressure)) return;
            pendingPressure = value;
            pendingUntil = Time.unscaledTime + PendingTimeout;
            client.SetSourcePressure(value);
        }

        // ---------------------------------------------------------------- simulation

        private void RunSimulation()
        {
            if (client == null || client.CurrentProject == null) return;
            if (sendAt >= 0f) SendPressure();
            simulationRequested = true;
            simulationDeadline = Time.unscaledTime + SimulationTimeout;
            RefreshState();
            RefreshSimulation();
            client.RunSimulation();
        }

        private void RefreshSimulation()
        {
            if (client == null || panel == null) return;
            simulateButton.interactable = Ready && !simulationRequested;
            simulateLabel.text = simulationRequested ? "Simulating" : "Simulate";
            loads.Show(client.CurrentProject, client.SimulationActive);
            dial.SetLimit(loads.Weakest?.max_pressure);
            ShowVerdict();
        }

        private void ShowVerdict()
        {
            if (!Ready)
            {
                SetVerdict("Not connected", string.IsNullOrEmpty(client.Status) ? "Open Server and check the address." : client.Status,
                    PipeLabUiTheme.Error);
                return;
            }
            if (simulationRequested)
            {
                SetVerdict("Running the simulation", "Waiting for the server.", PipeLabUiTheme.Water);
                return;
            }
            if (loads.Hardest == null && (client.CurrentProject.components == null || client.CurrentProject.components.Length == 0))
            {
                SetVerdict("Nothing to simulate", "Add parts to the network first.", PipeLabUiTheme.Text);
                return;
            }
            if (!client.SimulationActive)
            {
                SetVerdict("Not running", "Press Simulate to see how hard each part is working.", PipeLabUiTheme.Text);
                return;
            }

            PipeLabComponentDto burst = null, failed = null, near = null, worn = null;
            int burstCount = 0, failedCount = 0, nearCount = 0, wornCount = 0;
            float peakFlow = 0f;
            foreach (PipeLabComponentDto part in client.CurrentProject.components)
            {
                if (part == null) continue;
                peakFlow = Mathf.Max(peakFlow, part.flow);
                if (part.burst) { burstCount++; burst = burst ?? part; }
                else if (part.status == "failed") { failedCount++; failed = failed ?? part; }
                else if (part.status == "warning")
                {
                    // The server also warns about parts that are worn out at a safe pressure.
                    if (PipeLabLoadChart.Load(part) > PipeLabLoadChart.WarnAt) { nearCount++; near = near ?? part; }
                    else { wornCount++; worn = worn ?? part; }
                }
            }
            string message = client.DiagnosticMessage ?? string.Empty;
            if (burst != null)
                SetVerdict(burstCount == 1 ? NameOf(burst) + " burst" : burstCount + " parts burst", message, PipeLabUiTheme.Error);
            else if (failed != null)
                SetVerdict(failedCount == 1 ? NameOf(failed) + " failed" : failedCount + " parts failed", message, PipeLabUiTheme.Error);
            else if (message.IndexOf("do not meet", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int open = 0;
                foreach (PipeLabConnectionDto joint in client.CurrentProject.connections ?? Array.Empty<PipeLabConnectionDto>())
                    if (joint != null && !PipeLabJoints.IsSealed(client.CurrentProject, joint)) open++;
                SetVerdict(open > 1 ? open + " joints are open" : "1 joint is open",
                    "Water stops there. Move the parts together, or use Line up on the website.", PipeLabUiTheme.Warning);
            }
            else if (message.IndexOf("leaking", StringComparison.OrdinalIgnoreCase) >= 0)
                SetVerdict("Water is escaping", message, PipeLabUiTheme.Warning);
            else if (near != null)
                SetVerdict(nearCount == 1 ? NameOf(near) + " is near its limit" : nearCount + " parts are near their limit",
                    "Still holding. Lower the pressure or pick a stronger material or size.", PipeLabUiTheme.Warning);
            else if (worn != null)
                SetVerdict(wornCount == 1 ? NameOf(worn) + " is wearing out" : wornCount + " parts are wearing out", message, PipeLabUiTheme.Warning);
            else if (loads.Hardest == null)
                SetVerdict("No water reaches these parts", "Connect them to a tank.", PipeLabUiTheme.Text);
            else
                SetVerdict("Every part is within its limit", NameOf(loads.Hardest) + " works hardest, at " +
                    Mathf.RoundToInt(PipeLabLoadChart.Load(loads.Hardest) * 100f) + "% of its limit. Peak flow " +
                    peakFlow.ToString("0.#", CultureInfo.InvariantCulture) + " L/min.", PipeLabUiTheme.Good);
        }

        private static string NameOf(PipeLabComponentDto part) => string.IsNullOrWhiteSpace(part.name) ? "One part" : part.name;

        private void SetVerdict(string title, string message, Color color)
        {
            verdictTitle.text = title;
            verdictTitle.color = color;
            verdictText.text = message;
        }

        private void SelectPart(string id)
        {
            if (projectRenderer != null) projectRenderer.Select(id);
        }

        // ---------------------------------------------------------------- placement

        internal void PlaceInFrontOfUser()
        {
            if (panel != null && TryGetStartPose(-1f, PanelWidth / 1000f, out Vector3 position, out Quaternion rotation))
                panel.SetPositionAndRotation(position, rotation);
        }

        /// <summary>Start pose for a panel beside the network: side is -1 for left and 1 for right.</summary>
        internal static bool TryGetStartPose(float side, float widthMetres, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            PipeLabPlacement.TryGetHead(out Vector3 eyes, out Quaternion look);
            Pose head = PipeLabPlacement.Upright(eyes, look);
            float innerEdge = UnityEngine.XR.XRSettings.isDeviceActive ? HeadsetInnerEdge : DesktopInnerEdge;
            float yaw = innerEdge + Mathf.Atan(widthMetres * 0.5f / StartDistance) * Mathf.Rad2Deg;
            rotation = head.rotation * Quaternion.Euler(0f, side * yaw, 0f);
            position = head.position + rotation * new Vector3(0f, -0.05f, StartDistance);
            return true;
        }

        internal Transform PanelTransform => panel;
        /// <summary>The user is entering an address, so nothing should move.</summary>
        internal bool IsTyping => settingsPage != null && settingsPage.gameObject.activeSelf;

        private void ToggleFollow()
        {
            PipeLabPlacement placement = PipeLabPlacement.Instance;
            if (placement == null) return;
            placement.SetFollowing(!placement.Following);
            followLabel.text = placement.Following ? "Stay here" : "Follow me";
        }

        /// <summary>Brings the network and the panels back to their start positions around the user.</summary>
        private void Recentre()
        {
            if (PipeLabPlacement.Instance != null) PipeLabPlacement.Instance.Recentre();
        }

        // ---------------------------------------------------------------- sensor rig

        private void ToggleSensorRig()
        {
            PipeLabSensorRig rig = PipeLabSensorRig.Instance;
            if (rig != null) rig.Visible = !rig.Visible;
            RefreshSensorRig();
        }

        private void RefreshSensorRig()
        {
            PipeLabSensorRig rig = PipeLabSensorRig.Instance;
            sensorRigButton.interactable = rig != null && rig.HasContent;
            sensorRigLabel.text = rig != null && rig.Visible ? "Hide sensor rig" : "Show sensor rig";
        }

        // ---------------------------------------------------------------- server settings

        private void ToggleSettings() => ShowSettings(!settingsPage.gameObject.activeSelf);

        private void ShowSettings(bool show)
        {
            settingsPage.gameObject.SetActive(show);
            mainPage.gameObject.SetActive(!show);
            settingsLabel.text = show ? "Back" : "Server";
            if (show && client != null)
            {
                addressField.text = client.ApiBaseUrl ?? string.Empty;
                projectField.text = client.ProjectId ?? string.Empty;
            }
            RefreshAll();
        }

        private void ApplyServer()
        {
            if (client == null) return;
            if (!TryNormaliseAddress(addressField.text, out string address, out string problem))
            {
                settingsMessage.text = problem;
                settingsMessage.color = PipeLabUiTheme.Error;
                return;
            }
            addressField.text = address;
            pendingPressure = sendAt = -1f;
            simulationRequested = false;
            client.SetServer(address, projectField.text.Trim());
            ShowSettings(false);
        }

        private static bool TryNormaliseAddress(string input, out string address, out string problem)
        {
            address = (input ?? string.Empty).Trim().TrimEnd('/');
            problem = null;
            if (address.Length == 0)
            {
                problem = "Enter the server address, for example 192.168.1.20:8000";
                return false;
            }
            if (address.IndexOf("://", StringComparison.Ordinal) < 0) address = "http://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri uri) || string.IsNullOrEmpty(uri.Host) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                problem = "That address is not valid. Try 192.168.1.20:8000";
                return false;
            }
#if WINDOWS_UWP
            if (uri.IsLoopback)
            {
                problem = "On the headset, use your computer's network address, not localhost.";
                return false;
            }
#endif
            return true;
        }

        // ---------------------------------------------------------------- layout

        private void Build()
        {
            var canvasObject = new GameObject("PipeLab control panel", typeof(RectTransform), typeof(Canvas));
            // Inactive while it is built, so every component starts with its final settings.
            canvasObject.SetActive(false);
            panel = (RectTransform)canvasObject.transform;
            PipeLabUiTheme.MakeWorldCanvas(canvasObject.GetComponent<Canvas>(), new Vector2(PanelWidth, PanelHeight), PanelWidth / 1000f);

            const float pad = PipeLabUiTheme.Padding;
            const float gap = PipeLabUiTheme.Gap;
            const float row = PipeLabUiTheme.ControlHeight;
            RectTransform surface = PipeLabUiTheme.BorderedPanel(panel, "Surface", Vector2.zero,
                new Vector2(PanelWidth, PanelHeight), PipeLabUiTheme.Surface, PipeLabUiTheme.CardRadius);

            // Header and bottom row, shared by both pages.
            const float stateWidth = 130f;
            const float dotSize = 8f;
            float right = PanelWidth - pad;
            titleLabel = PipeLabUiTheme.Label(surface, "Project name", "PipeLab", new Vector2(pad, pad),
                new Vector2(ContentWidth - stateWidth - gap, 22f), PipeLabUiTheme.FontTitle, PipeLabUiTheme.Text);
            stateDot = PipeLabUiTheme.Panel(surface, "State dot", new Vector2(right - dotSize, pad + 7f), Vector2.one * dotSize, PipeLabUiTheme.Error)
                .GetComponent<Image>();
            stateLabel = PipeLabUiTheme.Label(surface, "State", "Not connected", new Vector2(right - stateWidth, pad),
                new Vector2(stateWidth - dotSize - 5f, 22f), PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted, TextAlignmentOptions.Right);

            float footer = PanelHeight - pad - row;
            float x = pad;
            Button followButton = FooterButton(surface, "Follow button", "Follow me", ref x, footer, 80f, ToggleFollow);
            followLabel = followButton.GetComponentInChildren<TextMeshProUGUI>(true);
            recentreButton = FooterButton(surface, "Recentre", "Recentre", ref x, footer, 76f, Recentre);
            sensorRigButton = FooterButton(surface, "Sensor rig", "Show sensor rig", ref x, footer, 108f, ToggleSensorRig);
            sensorRigLabel = sensorRigButton.GetComponentInChildren<TextMeshProUGUI>(true);
            Button settingsButton = FooterButton(surface, "Server button", "Server", ref x, footer, right - x, ToggleSettings);
            settingsLabel = settingsButton.GetComponentInChildren<TextMeshProUGUI>(true);

            var pageSize = new Vector2(ContentWidth, footer - gap - BodyTop);
            mainPage = PipeLabUiTheme.Group(surface, "Main page", new Vector2(pad, BodyTop), pageSize);
            settingsPage = PipeLabUiTheme.Group(surface, "Server page", new Vector2(pad, BodyTop), pageSize);
            BuildMainPage(pageSize, row, gap);
            BuildSettingsPage(row, gap);
            settingsPage.gameObject.SetActive(false);

            canvasObject.SetActive(isActiveAndEnabled);
        }

        private static Button FooterButton(Transform parent, string name, string text, ref float x, float y, float width,
            UnityEngine.Events.UnityAction onClick)
        {
            Button button = PipeLabUiTheme.Button(parent, name, text, new Vector2(x, y), new Vector2(width, PipeLabUiTheme.ControlHeight),
                PipeLabUiTheme.ButtonStyle.Secondary, onClick);
            x += width + PipeLabUiTheme.Gap;
            return button;
        }

        private void BuildMainPage(Vector2 size, float row, float gap)
        {
            const float dialSize = 108f;
            dial = PipeLabDial.Create(mainPage, Vector2.zero, dialSize, MaxPressure);

            float left = dialSize + 14f;
            float width = size.x - left;
            PipeLabUiTheme.Label(mainPage, "Pressure caption", "Source pressure", new Vector2(left, 0f), new Vector2(width, 24f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);

            float y = 27f;
            minusButton = PipeLabUiTheme.Button(mainPage, "Pressure down", "\u2212", new Vector2(left, y), Vector2.one * row,
                PipeLabUiTheme.ButtonStyle.Secondary, () => StepPressure(-1));
            plusButton = PipeLabUiTheme.Button(mainPage, "Pressure up", "+", new Vector2(size.x - row, y), Vector2.one * row,
                PipeLabUiTheme.ButtonStyle.Secondary, () => StepPressure(1));
            minusButton.GetComponentInChildren<TextMeshProUGUI>(true).fontSize = PipeLabUiTheme.FontTitle;
            plusButton.GetComponentInChildren<TextMeshProUGUI>(true).fontSize = PipeLabUiTheme.FontTitle;
            pressureSlider = PipeLabUiTheme.Slider(mainPage, "Pressure slider", new Vector2(left + row + gap, y),
                new Vector2(width - 2f * (row + gap), row), 0f, MaxPressure / PressureStep);
            pressureSlider.wholeNumbers = true;
            pressureSlider.onValueChanged.AddListener(OnSliderMoved);
            pressureRelease = pressureSlider.gameObject.AddComponent<PipeLabReleaseNotifier>();
            pressureRelease.Released += SendPressure;

            // The panel's one primary action.
            y += row + gap;
            simulateButton = PipeLabUiTheme.Button(mainPage, "Run simulation", "Simulate", new Vector2(left, y),
                new Vector2(width, dialSize - y), PipeLabUiTheme.ButtonStyle.Primary, RunSimulation);
            simulateLabel = simulateButton.GetComponentInChildren<TextMeshProUGUI>(true);
            simulateLabel.fontSize = PipeLabUiTheme.FontValue;

            y = dialSize + 6f;
            verdictTitle = PipeLabUiTheme.Label(mainPage, "Verdict", string.Empty, new Vector2(0f, y), new Vector2(size.x, 20f),
                PipeLabUiTheme.FontValue, PipeLabUiTheme.Text);
            float chartTop = size.y - PipeLabLoadChart.Height;
            y += 20f;
            verdictText = PipeLabUiTheme.Label(mainPage, "Advice", string.Empty, new Vector2(0f, y), new Vector2(size.x, chartTop - y - 2f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted, TextAlignmentOptions.TopLeft);
            verdictText.enableWordWrapping = true;
            loads = new PipeLabLoadChart(mainPage, new Vector2(0f, chartTop), size.x, SelectPart);
        }

        private void BuildSettingsPage(float row, float gap)
        {
            float width = ContentWidth;
            PipeLabUiTheme.Label(settingsPage, "Address caption", "Server address", Vector2.zero, new Vector2(width, 16f),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);
            addressField = PipeLabUiTheme.InputField(settingsPage, "Server address", "192.168.1.20:8000", new Vector2(0f, 18f), new Vector2(width, row));
            addressField.keyboardType = TouchScreenKeyboardType.URL;

            float y = 18f + row + gap;
            PipeLabUiTheme.Label(settingsPage, "Project caption", "Project ID (leave empty for the first project)", new Vector2(0f, y),
                new Vector2(width, 16f), PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);
            projectField = PipeLabUiTheme.InputField(settingsPage, "Project ID", "First project", new Vector2(0f, y + 18f), new Vector2(width, row));

            y += 18f + row + gap;
            const float connectWidth = 110f;
            PipeLabUiTheme.Button(settingsPage, "Connect", "Connect", new Vector2(0f, y), new Vector2(connectWidth, row),
                PipeLabUiTheme.ButtonStyle.Primary, ApplyServer);
            settingsMessage = PipeLabUiTheme.Label(settingsPage, "Message", string.Empty, new Vector2(connectWidth + gap, y),
                new Vector2(width - connectWidth - gap, row), PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted);
            settingsMessage.enableWordWrapping = true;
        }
    }
}
