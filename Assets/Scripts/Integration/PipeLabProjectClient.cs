using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace PipeLab.Integration
{
    public enum PipeLabLiveState { Offline, Polling, Live }

    /// <summary>
    /// Keeps a PipeLab project in sync with the website. The WebSocket announces changes and a
    /// snapshot request fetches them; without a socket it polls. Local edits show immediately and
    /// are laid over server snapshots until the server has confirmed them, or dropped if it refuses.
    /// </summary>
    public sealed class PipeLabProjectClient : MonoBehaviour
    {
        private const string ServerPreference = "PipeLab.ApiBaseUrl";
        private const string ProjectPreference = "PipeLab.ProjectId";
        private const float LiveSafetyPollSeconds = 30f;
        private const float MaximumRetrySeconds = 30f;
        private const float RefreshDebounceSeconds = 0.05f;
        private const float PressureDebounceSeconds = 0.25f;
        private const float StaleSimulationSeconds = 1.5f;
        /// <summary>An open website reruns a stale simulation after 0.5 s; only step in when none does.</summary>
        private const float RerunFallbackSeconds = 1.5f;
        private const float SnapDistance = 1.4f;
        private const string ConnectKey = "connect:";
        private const string CreateKey = "create:";

        [Header("PipeLab API")]
        [SerializeField] private string apiBaseUrl = "http://127.0.0.1:8000";
        [SerializeField] private string projectId = "";
        [SerializeField, Min(1f)] private float requestTimeoutSeconds = 10f;
        [SerializeField, Min(1f)] private float refreshIntervalSeconds = 5f;
        [SerializeField] private bool connectOnStart = true;

        public PipeLabProjectSnapshot CurrentProject { get; private set; }
        public string Status { get; private set; } = "Not connected";
        public PipeLabLiveState LiveState { get; private set; } = PipeLabLiveState.Offline;
        public string ApiBaseUrl => apiBaseUrl;
        public string ProjectId => projectId;
        public bool SimulationActive { get; private set; }
        public string DiagnosticMessage { get; private set; } = "";

        public event Action<PipeLabProjectSnapshot> SnapshotLoaded;
        /// <summary>The client left its project, for example to switch servers. Clear anything drawn from it.</summary>
        public event Action ProjectCleared;
        public event Action<string> StatusChanged;
        /// <summary>Highest flow in the network; 0 when the simulation stops or no longer applies.</summary>
        public event Action<float> SimulationCompleted;
        public event Action<PipeLabLiveState> LiveStateChanged;

        private sealed class HttpResult
        {
            public bool ok;
            public long code;
            public string text;
            public string error;
        }

        /// <summary>A local change shown over the server state until a newer snapshot includes it.</summary>
        private sealed class PendingEdit
        {
            public string method;
            public string path;
            public string body;
            public string label;
            public Action<PipeLabProjectSnapshot> apply;
            public bool resimulate;
            public bool dirty;
            public bool inFlight;
            public float sendAt;
            public int confirmedAt = -1;
        }

        private sealed class HeldPose
        {
            public float[] position;
            public float rotation;
            public float[] rotation3;
        }

        private bool batching;
        private readonly PipeLabLiveSocket liveSocket = new PipeLabLiveSocket();
        private readonly Dictionary<string, PendingEdit> edits = new Dictionary<string, PendingEdit>(StringComparer.Ordinal);
        private readonly List<string> editKeys = new List<string>();
        private readonly List<PipeLabConnectionDto> staleJoints = new List<PipeLabConnectionDto>();
        private readonly Dictionary<string, HeldPose> locks = new Dictionary<string, HeldPose>(StringComparer.Ordinal);
        private readonly Dictionary<string, PipeLabComponentDto> simulatedValues = new Dictionary<string, PipeLabComponentDto>(StringComparer.Ordinal);

        private bool started;
        private bool connectionRunning;
        private bool projectWasDiscovered;
        private bool lastFetchSucceeded;
        private bool fetchInFlight;
        private bool refreshRequested;
        private bool rebuildRequested;
        private int fetchSerial;
        private string serverJson;
        private string notifiedSignature;

        private bool simulating;
        private bool simulationRequested;
        private string simulationSignature;
        private float simulationStaleAt = -1f;
        private float rerunAt = -1f;
        private int simulationEpoch;
        private PipeLabSimulationResponse deferredSimulation;
        private int deferredSimulationAt;

        // ------------------------------------------------------------------ lifecycle

        private void Awake()
        {
#if UNITY_WSA && !UNITY_EDITOR
            // On a headset 127.0.0.1 is the headset itself, so the build carries the PC's address.
            var built = Resources.Load<TextAsset>("PipeLab/ServerAddress");
            if (built != null && TryNormalizeUrl(built.text, out string fromBuild)) apiBaseUrl = fromBuild;
#endif
            string savedServer = PlayerPrefs.GetString(ServerPreference, "");
            if (TryNormalizeUrl(savedServer, out string normalized))
            {
                apiBaseUrl = normalized;
                projectId = PlayerPrefs.GetString(ProjectPreference, "");
            }
            liveSocket.MessageReceived += OnSocketMessage;
            liveSocket.OpenChanged += OnSocketOpenChanged;
        }

        /// <summary>Values given here win over the address saved on the device.</summary>
        public void ConfigureFromEnvironment(string baseUrl, string id)
        {
            if (TryNormalizeUrl(baseUrl, out string normalized) && normalized != apiBaseUrl)
            {
                apiBaseUrl = normalized;
                projectId = "";
            }
            if (!string.IsNullOrWhiteSpace(id)) projectId = id.Trim();
        }

        private void Start()
        {
            started = true;
            if (connectOnStart) Connect();
        }

        private void OnEnable()
        {
            if (started && connectOnStart) Connect();
        }

        private void OnDisable() => StopConnection();

        private void OnDestroy()
        {
            liveSocket.MessageReceived -= OnSocketMessage;
            liveSocket.OpenChanged -= OnSocketOpenChanged;
        }

        private void OnApplicationPause(bool paused)
        {
            if (!started) return;
            // A suspended headset app silently loses its sockets, so close and reopen instead.
            if (paused) liveSocket.Stop();
            else RequestRefresh();
        }

        public void Connect()
        {
            if (connectionRunning || !isActiveAndEnabled) return;
            connectionRunning = true;
            StartCoroutine(ConnectionRoutine());
        }

        /// <summary>Changes the server, remembers it on this device and reconnects. An empty project ID uses the website's default project.</summary>
        public void SetServer(string baseUrl, string newProjectId)
        {
            if (!TryNormalizeUrl(baseUrl, out string normalized))
            {
                SetStatus("Enter a server address such as 192.168.1.20:8000.");
                return;
            }
            StopConnection();
            apiBaseUrl = normalized;
            projectId = string.IsNullOrWhiteSpace(newProjectId) ? "" : newProjectId.Trim();
            projectWasDiscovered = false;
            PlayerPrefs.SetString(ServerPreference, apiBaseUrl);
            PlayerPrefs.SetString(ProjectPreference, projectId);
            PlayerPrefs.Save();
            ForgetProject();
            Connect();
        }

        public void FetchSnapshot()
        {
            RequestRefresh();
            Connect();
        }

        private void StopConnection()
        {
            StopAllCoroutines();
            connectionRunning = false;
            fetchInFlight = false;
            simulating = false;
            // Anything interrupted is sent again if this component is enabled later.
            foreach (PendingEdit edit in edits.Values)
            {
                if (!edit.inFlight) continue;
                edit.inFlight = false;
                edit.dirty = true;
            }
            liveSocket.Stop();
            lastFetchSucceeded = false;
            UpdateLiveState();
        }

        private void ForgetProject()
        {
            bool hadSimulation = SimulationActive;
            edits.Clear();
            locks.Clear();
            simulatedValues.Clear();
            SimulationActive = false;
            DiagnosticMessage = "";
            deferredSimulation = null;
            CancelSimulationRequests();
            simulationStaleAt = -1f;
            serverJson = null;
            notifiedSignature = null;
            CurrentProject = null;
            if (hadSimulation) SimulationCompleted?.Invoke(0f);
            ProjectCleared?.Invoke();
        }

        private void Update()
        {
            liveSocket.Tick();
            if (rebuildRequested) Rebuild(true);
            if (edits.Count > 0) SendDueEdits();
            if (rerunAt >= 0f && Time.realtimeSinceStartup >= rerunAt)
            {
                rerunAt = -1f;
                simulationRequested = true;
            }
            if (simulationRequested && !simulating && !HasUnsentEdits())
            {
                simulationRequested = false;
                StartCoroutine(RunSimulationRoutine());
            }
            if (simulationStaleAt >= 0f && Time.realtimeSinceStartup >= simulationStaleAt &&
                !simulating && !simulationRequested && rerunAt < 0f && !HasUnsentEdits())
                ClearSimulation();
        }

        // ------------------------------------------------------------------ connection

        private IEnumerator ConnectionRoutine()
        {
            float retryDelay = 1f;
            while (true)
            {
                if (string.IsNullOrWhiteSpace(projectId)) yield return DiscoverProjectRoutine();
                if (!string.IsNullOrWhiteSpace(projectId)) yield return FetchSnapshotRoutine();
                else lastFetchSucceeded = false;
                UpdateLiveState();

                float wait;
                if (lastFetchSucceeded)
                {
                    retryDelay = 1f;
                    liveSocket.Start("ws" + apiBaseUrl.Substring(4) + "/ws/projects/" + Uri.EscapeDataString(projectId));
                    wait = liveSocket.IsOpen ? LiveSafetyPollSeconds : Mathf.Max(1f, refreshIntervalSeconds);
                }
                else
                {
                    wait = retryDelay;
                    retryDelay = Mathf.Min(retryDelay * 2f, MaximumRetrySeconds);
                }

                float wakeAt = Time.realtimeSinceStartup + wait;
                while (!refreshRequested && Time.realtimeSinceStartup < wakeAt) yield return null;
                if (!refreshRequested) continue;
                // One website action often sends several events; fetch once for the burst.
                float settleAt = Time.realtimeSinceStartup + RefreshDebounceSeconds;
                while (Time.realtimeSinceStartup < settleAt) yield return null;
            }
        }

        private IEnumerator DiscoverProjectRoutine()
        {
            SetStatus("Finding the website's active project…");
            refreshRequested = false;
            var result = new HttpResult();
            yield return Send("GET", apiBaseUrl + "/projects", null, result);
            if (!result.ok)
            {
                SetStatus("Cannot reach " + apiBaseUrl + ": " + result.error);
                yield break;
            }
            PipeLabProjectList list = Parse<PipeLabProjectList>("{\"projects\":" + result.text + "}", out string parseError);
            if (parseError != null) SetStatus("Invalid project list: " + parseError);
            else if (list?.projects == null || list.projects.Length == 0)
                SetStatus("No website project found. Open the website once; this retries by itself.");
            else
            {
                // Same rule as the website: the first project that has parts, else simply the first.
                string chosen = list.projects[0].id;
                foreach (PipeLabProjectListItem candidate in list.projects)
                {
                    result = new HttpResult();
                    yield return Send("GET", apiBaseUrl + "/projects/" + Uri.EscapeDataString(candidate.id), null, result);
                    if (!result.ok)
                    {
                        // Do not settle on the wrong project because of a network hiccup.
                        if (result.code == 404) continue;
                        SetStatus("Cannot reach " + apiBaseUrl + ": " + result.error);
                        yield break;
                    }
                    PipeLabProjectSnapshot project = Parse<PipeLabProjectSnapshot>(result.text, out _);
                    if (project?.components == null || project.components.Length == 0) continue;
                    chosen = candidate.id;
                    break;
                }
                projectId = chosen;
                projectWasDiscovered = true;
            }
        }

        private IEnumerator FetchSnapshotRoutine()
        {
            refreshRequested = false;
            fetchInFlight = true;
            int serial = ++fetchSerial;
            var result = new HttpResult();
            yield return Send("GET", ProjectUrl(), null, result);
            fetchInFlight = false;
            bool wasConnected = lastFetchSucceeded;
            lastFetchSucceeded = false;
            if (!result.ok)
            {
                if (result.code == 404 && projectWasDiscovered)
                {
                    // The backend database was recreated; look for the new default project.
                    projectId = "";
                    projectWasDiscovered = false;
                    liveSocket.Stop();
                    ForgetProject();
                    SetStatus("The project was removed. Looking for another one…");
                }
                else SetStatus(result.code == 404 ? "Project " + projectId + " does not exist on this server."
                    : "Connection lost: " + result.error);
                yield break;
            }

            if (result.text != serverJson)
            {
                PipeLabProjectSnapshot parsed = Parse<PipeLabProjectSnapshot>(result.text, out string problem);
                problem = problem ?? ValidateSnapshot(parsed);
                if (problem == null && parsed.id != projectId) problem = "the project ID does not match";
                if (problem != null)
                {
                    SetStatus("Invalid snapshot: " + problem);
                    yield break;
                }
            }

            lastFetchSucceeded = true;
            bool changed = result.text != serverJson;
            serverJson = result.text;
            editKeys.Clear();
            foreach (KeyValuePair<string, PendingEdit> pair in edits)
                if (pair.Value.confirmedAt >= 0 && pair.Value.confirmedAt < serial) editKeys.Add(pair.Key);
            foreach (string key in editKeys) edits.Remove(key);
            if (changed || editKeys.Count > 0 || CurrentProject == null) Rebuild(false);

            if (deferredSimulation != null && deferredSimulationAt < serial)
            {
                PipeLabSimulationResponse simulation = deferredSimulation;
                deferredSimulation = null;
                ApplySimulation(simulation);
            }
            // Only on (re)connecting, so routine refreshes do not hide the result of the last action.
            if (!wasConnected) SetStatus("Connected to " + CurrentProject.name + " (" + CurrentProject.components.Length + " parts)");
        }

        private void RequestRefresh() => refreshRequested = true;

        private void OnSocketOpenChanged(bool isOpen)
        {
            // Events may have been missed while disconnected, and a drop may mean the server is gone.
            RequestRefresh();
            UpdateLiveState();
        }

        /// <summary>Test builds only: a line of text for whoever watches the project's events. Other clients ignore it.</summary>
        internal void SendNote(string text)
        {
            if (string.IsNullOrEmpty(projectId)) return;
            liveSocket.Send("{\"type\":\"client_note\",\"project_id\":\"" + projectId + "\",\"payload\":{\"text\":\"" +
                text.Replace("\\", "/").Replace("\"", "'") + "\"}}");
        }

        private void OnSocketMessage(string json)
        {
            PipeLabEventHeader header = Parse<PipeLabEventHeader>(json, out string problem);
            if (problem != null || header == null || header.project_id != projectId) return;
            switch (header.type)
            {
                case "component_added":
                case "component_updated":
                case "component_removed":
                case "connection_created":
                case "connection_removed":
                case "project_updated":
                    RequestRefresh();
                    break;
                case "simulation_completed":
                    PipeLabSimulationEvent simulation = Parse<PipeLabSimulationEvent>(json, out problem);
                    // Like the website, a preview may refresh a running simulation but never starts one.
                    if (problem == null && simulation?.payload != null && (!simulation.payload.preview || SimulationActive))
                        ReceiveSimulation(simulation.payload);
                    break;
                case "simulation_stopped":
                    // Sent when the website stops the simulation and after a reset.
                    deferredSimulation = null;
                    CancelSimulationRequests();
                    ClearSimulation();
                    RequestRefresh();
                    break;
            }
        }

        private void UpdateLiveState()
        {
            PipeLabLiveState next = !lastFetchSucceeded ? PipeLabLiveState.Offline
                : liveSocket.IsOpen ? PipeLabLiveState.Live : PipeLabLiveState.Polling;
            if (next == LiveState) return;
            LiveState = next;
            LiveStateChanged?.Invoke(next);
        }

        // ------------------------------------------------------------------ local view of the project

        /// <summary>Rebuilds the project from the last server state plus everything still held locally.</summary>
        private void Rebuild(bool force)
        {
            rebuildRequested = false;
            if (serverJson == null) return;
            PipeLabProjectSnapshot project = JsonUtility.FromJson<PipeLabProjectSnapshot>(serverJson);
            RemoveDanglingConnections(project);
            // New parts first: joints and moves refer to them, and the dictionary keeps no order.
            foreach (KeyValuePair<string, PendingEdit> pair in edits)
                if (pair.Key.StartsWith(CreateKey, StringComparison.Ordinal)) pair.Value.apply(project);
            foreach (KeyValuePair<string, PendingEdit> pair in edits)
                if (!pair.Key.StartsWith(CreateKey, StringComparison.Ordinal)) pair.Value.apply(project);
            if (locks.Count > 0)
                foreach (PipeLabComponentDto component in project.components)
                    if (locks.TryGetValue(component.id, out HeldPose pose))
                        SetPose(component, pose.position, pose.rotation, pose.rotation3);
            CurrentProject = project;

            if (SimulationActive)
            {
                // Keep the readings briefly after an edit: whoever made it normally simulates again.
                if (Signature(project, false) == simulationSignature) simulationStaleAt = -1f;
                else if (simulationStaleAt < 0f) simulationStaleAt = Time.realtimeSinceStartup + StaleSimulationSeconds;
                ApplyReadings(project);
            }
            Notify(force);
        }

        private void Notify(bool force)
        {
            string signature = Signature(CurrentProject, true);
            if (!force && signature == notifiedSignature) return;
            notifiedSignature = signature;
            SnapshotLoaded?.Invoke(CurrentProject);
        }

        /// <summary>While locked, incoming snapshots do not move the part, so it can be held by a user.</summary>
        public void SetInteractionLock(string componentId, bool locked)
        {
            if (string.IsNullOrEmpty(componentId)) return;
            if (!locked)
            {
                // Deferred, so releasing before or after sending the new transform both work.
                if (locks.Remove(componentId)) rebuildRequested = true;
                return;
            }
            PipeLabComponentDto component = FindComponent(componentId);
            if (component == null || locks.ContainsKey(componentId)) return;
            locks[componentId] = new HeldPose
            {
                position = component.position, rotation = component.rotation, rotation3 = component.rotation3
            };
        }

        public bool IsLocked(string componentId) => componentId != null && locks.ContainsKey(componentId);

        public PipeLabComponentDto FindComponent(string id) => FindComponent(CurrentProject, id);

        private static PipeLabComponentDto FindComponent(PipeLabProjectSnapshot project, string id)
        {
            if (project?.components == null) return null;
            foreach (PipeLabComponentDto component in project.components)
                if (component != null && component.id == id) return component;
            return null;
        }

        private static void SetPose(PipeLabComponentDto component, float[] position, float rotation, float[] rotation3)
        {
            component.position = position;
            component.rotation = rotation;
            component.rotation3 = rotation3;
        }

        // ------------------------------------------------------------------ edits

        public void ToggleValve(string componentId)
        {
            PipeLabComponentDto component = FindComponent(componentId);
            if (component == null || (component.type != "valve" && component.type != "tap"))
            {
                SetStatus("Select a valve or tap to change its state.");
                return;
            }
            bool open = !component.open;
            QueueEdit("valve:" + componentId, "PATCH", ComponentPath(componentId) + "/valve",
                "{\"open\":" + (open ? "true" : "false") + "}", "Valve update", 0f, true, project =>
                {
                    PipeLabComponentDto target = FindComponent(project, componentId);
                    if (target != null) target.open = open;
                });
        }

        public void UpdateComponentTransform(string id, float[] position, float rotation, float[] rotation3)
        {
            bool fullRotation = rotation3 != null && rotation3.Length >= 3;
            if (FindComponent(id) == null || !HasThreeFiniteValues(position) || !IsFinite(rotation) ||
                (fullRotation && !HasThreeFiniteValues(rotation3)))
            {
                SetStatus("That part could not be moved.");
                return;
            }
            float[] newPosition = { position[0], position[1], position[2] };
            float[] newRotation3 = fullRotation ? new[] { rotation3[0], rotation3[1], rotation3[2] } : new[] { 0f, rotation, 0f };
            rotation = newRotation3[1]; // The website always stores the two in step.
            if (locks.TryGetValue(id, out HeldPose pose))
            {
                pose.position = newPosition;
                pose.rotation = rotation;
                pose.rotation3 = newRotation3;
            }
            string body = "{\"position\":" + Json(newPosition) + ",\"rotation\":" + Json(rotation) +
                          ",\"rotation3\":" + Json(newRotation3) + "}";
            QueueEdit("transform:" + id, "PATCH", ComponentPath(id) + "/transform", body, "Move", 0f, true, project =>
            {
                PipeLabComponentDto target = FindComponent(project, id);
                if (target != null) SetPose(target, newPosition, rotation, newRotation3);
            });
        }

        public void SetSourcePressure(float value)
        {
            if (CurrentProject == null || !IsFinite(value)) return;
            float pressure = Mathf.Clamp(value, 0f, 300f);
            QueueEdit("pressure", "PUT", "", "{\"source_pressure\":" + Json(pressure) + "}", "Pressure update",
                PressureDebounceSeconds, true, project => project.source_pressure = pressure);
        }

        public void DeleteComponent(string id)
        {
            if (FindComponent(id) == null) return;
            edits.Remove("valve:" + id);
            edits.Remove("transform:" + id);
            locks.Remove(id);
            // A joint that was not sent yet would arrive after the part is gone.
            ForgetUnsentJoints(id);
            QueueEdit("delete:" + id, "DELETE", ComponentPath(id), null, "Delete", 0f, true, project =>
            {
                project.components = Array.FindAll(project.components, c => c.id != id);
                project.connections = Array.FindAll(project.connections, c => c.from_component != id && c.to_component != id);
            });
        }

        private void ForgetUnsentJoints(string componentId)
        {
            foreach (string key in new List<string>(edits.Keys))
                if (key.StartsWith(ConnectKey, StringComparison.Ordinal) && !edits[key].inFlight &&
                    edits[key].body.Contains("\"" + componentId + "\"")) edits.Remove(key);
        }

        private static string ComponentPath(string id) => "/components/" + Uri.EscapeDataString(id);

        private void QueueEdit(string key, string method, string path, string body, string label, float delay,
            bool resimulate, Action<PipeLabProjectSnapshot> apply)
        {
            if (!edits.TryGetValue(key, out PendingEdit edit)) edits[key] = edit = new PendingEdit();
            edit.method = method;
            edit.path = path;
            edit.body = body;
            edit.label = label;
            edit.apply = apply;
            edit.resimulate = resimulate && (SimulationActive || edit.resimulate);
            edit.sendAt = Time.realtimeSinceStartup + delay;
            edit.dirty = true;
            edit.confirmedAt = -1;
            if (!batching) Rebuild(false);
        }

        private bool HasUnsentEdits()
        {
            foreach (PendingEdit edit in edits.Values)
                if (edit.dirty || edit.inFlight) return true;
            return false;
        }

        /// <summary>A new joint is sent after the moves and removals that make room for it.</summary>
        private bool MustWait(string key)
        {
            if (!key.StartsWith(ConnectKey, StringComparison.Ordinal))
            {
                // A part that is still being created cannot be moved or deleted yet.
                int colon = key.IndexOf(':');
                return colon >= 0 && !key.StartsWith(CreateKey, StringComparison.Ordinal) &&
                    edits.TryGetValue(CreateKey + key.Substring(colon + 1), out PendingEdit create) && (create.dirty || create.inFlight);
            }
            foreach (KeyValuePair<string, PendingEdit> pair in edits)
                if ((pair.Value.dirty || pair.Value.inFlight) && !pair.Key.StartsWith(ConnectKey, StringComparison.Ordinal) &&
                    pair.Key != "pressure") return true;
            return false;
        }

        private void SendDueEdits()
        {
            float now = Time.realtimeSinceStartup;
            editKeys.Clear();
            foreach (KeyValuePair<string, PendingEdit> pair in edits)
                if (pair.Value.dirty && !pair.Value.inFlight && now >= pair.Value.sendAt && !MustWait(pair.Key)) editKeys.Add(pair.Key);
            // Mark them all first: starting a coroutine may change the dictionary.
            for (int i = 0; i < editKeys.Count; i++) edits[editKeys[i]].inFlight = true;
            string[] due = editKeys.Count > 0 ? editKeys.ToArray() : Array.Empty<string>();
            foreach (string key in due)
                if (edits.TryGetValue(key, out PendingEdit edit)) StartCoroutine(SendEditRoutine(key, edit));
        }

        private IEnumerator SendEditRoutine(string key, PendingEdit edit)
        {
            edit.dirty = false;
            var result = new HttpResult();
            yield return Send(edit.method, ProjectUrl() + edit.path, edit.body, result);
            edit.inFlight = false;
            // Removed meanwhile (the part was deleted), or changed again and about to be re-sent.
            if (!edits.TryGetValue(key, out PendingEdit current) || current != edit || edit.dirty) yield break;

            if (result.ok || (edit.method == "DELETE" && result.code == 404))
            {
                edit.confirmedAt = fetchSerial;
                if (edit.resimulate) ScheduleRerun();
                edit.resimulate = false;
            }
            else
            {
                edits.Remove(key);
                if (key.StartsWith(CreateKey, StringComparison.Ordinal)) ForgetUnsentJoints(key.Substring(CreateKey.Length));
                Rebuild(true);
                SetStatus(edit.label + " failed: " + result.error);
            }
            RequestRefresh();
        }

        public void CreateConnection(string fromId, string fromPort, string toId, string toPort)
        {
            if (FindComponent(fromId) == null || FindComponent(toId) == null || fromId == toId ||
                string.IsNullOrEmpty(fromPort) || string.IsNullOrEmpty(toPort))
            {
                SetStatus("Those parts cannot be connected.");
                return;
            }
            if (IsTapOutlet(FindComponent(fromId).type, fromPort) || IsTapOutlet(FindComponent(toId).type, toPort))
            {
                SetStatus("Nothing can be connected to a tap outlet.");
                return;
            }
            foreach (PipeLabConnectionDto existing in CurrentProject.connections)
                if ((existing.from_component == fromId && existing.from_port == fromPort &&
                     existing.to_component == toId && existing.to_port == toPort) ||
                    (existing.from_component == toId && existing.from_port == toPort &&
                     existing.to_component == fromId && existing.to_port == fromPort)) return;
            AddConnection(new PipeLabConnectionDto
            {
                id = Guid.NewGuid().ToString(), from_component = fromId, from_port = fromPort, to_component = toId, to_port = toPort
            });
        }

        public void DeleteConnection(string id)
        {
            if (string.IsNullOrEmpty(id) || CurrentProject?.connections == null || !Array.Exists(CurrentProject.connections, c => c.id == id)) return;
            edits.Remove(ConnectKey + id);
            QueueEdit("disconnect:" + id, "DELETE", "/connections/" + Uri.EscapeDataString(id), null, "Disconnect", 0f, true,
                project => project.connections = Array.FindAll(project.connections, c => c.id != id));
        }

        /// <summary>
        /// Saves what <see cref="PipeLabDropPlanner"/> worked out for a part that was let go. Joints are sent last, because
        /// they refer to the new elbows.
        /// </summary>
        public void ApplyDrop(string partId, PipeLabDrop drop)
        {
            if (CurrentProject == null || drop == null) return;
            batching = true;
            try
            {
                foreach (PipeLabPlacedPart elbow in drop.elbows) AddElbow(elbow);
                // Always saved, even when it lands where it was, so a held pose cannot linger.
                MoveTo(drop.Find(partId));
                foreach (PipeLabPlacedPart part in drop.moved) if (part.Id != partId) MoveTo(part);
                foreach (PipeLabConnectionDto joint in drop.removed) DeleteConnection(joint.id);
                foreach (PipeLabConnectionDto joint in drop.added) AddConnection(joint);
            }
            finally { batching = false; }
            Rebuild(false);
        }

        private void MoveTo(PipeLabPlacedPart part)
        {
            if (part == null) return;
            ToProjectPose(part.rotation, out float rotation, out float[] rotation3);
            UpdateComponentTransform(part.Id, PipeLabCoordinates.ToProject(part.position), rotation, rotation3);
        }

        private void AddElbow(PipeLabPlacedPart placed)
        {
            PipeLabComponentCreateDto created = BuildComponent("curved-pipe", null, PipeLabCoordinates.ToProject(placed.position));
            created.id = placed.Id;
            ToProjectPose(placed.rotation, out created.rotation, out created.properties.rotation3);
            QueueEdit(CreateKey + created.id, "POST", "/components", JsonUtility.ToJson(created), "Adding the elbow", 0f, true, project =>
            {
                if (FindComponent(project, created.id) != null) return;
                Array.Resize(ref project.components, project.components.Length + 1);
                project.components[project.components.Length - 1] = new PipeLabComponentDto
                {
                    id = created.id, type = created.type, name = created.name, position = created.position, rotation = created.rotation,
                    rotation3 = created.properties.rotation3, material = created.material, diameter = created.diameter, length = created.length,
                    max_pressure = created.max_pressure, pressure_loss = created.pressure_loss, flow_resistance = created.flow_resistance,
                    open = created.open, opening = created.opening, ports = created.ports, status = "normal"
                };
            });
        }

        private static void ToProjectPose(Quaternion unity, out float rotation, out float[] rotation3)
        {
            PipeLabCoordinates.ToProjectRotation(unity, out rotation, out rotation3);
            for (int i = 0; i < 3; i++) rotation3[i] = SnapToQuarterTurn(rotation3[i]);
            rotation = rotation3[1];
        }

        private void AddConnection(PipeLabConnectionDto joint)
        {
            string body = JsonUtility.ToJson(joint);
            QueueEdit(ConnectKey + joint.id, "POST", "/connections", body, "Connecting the parts", 0f, true, project =>
            {
                if (FindComponent(project, joint.from_component) == null || FindComponent(project, joint.to_component) == null ||
                    Array.Exists(project.connections, c => c.id == joint.id)) return;
                Array.Resize(ref project.connections, project.connections.Length + 1);
                project.connections[project.connections.Length - 1] = joint;
            });
        }

        public void CreateComponent(string type, string name, float[] position)
        {
            if (!HasThreeFiniteValues(position))
            {
                SetStatus("Cannot place a component without a valid scene position.");
                return;
            }
            if (CurrentProject == null)
            {
                SetStatus("Connect to the website project before adding parts.");
                return;
            }
            PipeLabComponentCreateDto component = BuildComponent(type, name, position);
            if (component == null)
            {
                SetStatus("That item cannot be placed in the shared network.");
                return;
            }
            var joints = new List<PipeLabConnectionDto>();
            SnapToNearestPort(component, joints);
            StartCoroutine(CreateComponentRoutine(component, joints));
        }

        private IEnumerator CreateComponentRoutine(PipeLabComponentCreateDto component, List<PipeLabConnectionDto> joints)
        {
            bool resimulate = SimulationActive;
            SetStatus("Adding " + component.name + "…");
            var result = new HttpResult();
            yield return Send("POST", ProjectUrl() + "/components", JsonUtility.ToJson(component), result);
            if (!result.ok)
            {
                SetStatus("Component placement failed: " + result.error);
                yield break;
            }
            foreach (PipeLabConnectionDto joint in joints)
            {
                result = new HttpResult();
                yield return Send("POST", ProjectUrl() + "/connections", JsonUtility.ToJson(joint), result);
                if (!result.ok) break;
            }
            SetStatus(result.ok ? component.name + " added" : "Part added, but its connection failed: " + result.error);
            if (resimulate) ScheduleRerun();
            RequestRefresh();
        }

        // ------------------------------------------------------------------ simulation

        public void RunSimulation()
        {
            if (CurrentProject == null)
            {
                SetStatus("Connect to the website project before running its simulation.");
                return;
            }
            // Started from Update once pending edits have reached the server.
            simulationRequested = true;
        }

        private void ScheduleRerun() => rerunAt = Time.realtimeSinceStartup + RerunFallbackSeconds;

        /// <summary>Also makes a run that is still in flight ignore its result.</summary>
        private void CancelSimulationRequests()
        {
            simulationEpoch++;
            simulationRequested = false;
            rerunAt = -1f;
            foreach (PendingEdit edit in edits.Values) edit.resimulate = false;
        }

        private IEnumerator RunSimulationRoutine()
        {
            if (CurrentProject == null) yield break;
            simulating = true;
            rerunAt = -1f;
            int epoch = simulationEpoch;
            SetStatus("Running shared network simulation…");
            var result = new HttpResult();
            yield return Send("POST", ProjectUrl() + "/simulate",
                "{\"source_pressure\":" + Json(Mathf.Clamp(CurrentProject.source_pressure, 0f, 300f)) + "}", result);
            simulating = false;
            if (epoch != simulationEpoch) yield break;
            if (!result.ok)
            {
                SetStatus("Simulation failed: " + result.error);
                yield break;
            }
            PipeLabSimulationResponse response = Parse<PipeLabSimulationResponse>(result.text, out string problem);
            if (problem != null || response?.components == null)
            {
                SetStatus("Invalid simulation response: " + (problem ?? "no component values"));
                yield break;
            }
            SetStatus("Simulation running • flow values received");
            ReceiveSimulation(response);
        }

        private void ReceiveSimulation(PipeLabSimulationResponse simulation)
        {
            if (simulation?.components == null || CurrentProject == null) return;
            // Someone already recalculated. A result from before our own unsent edit does not count.
            if (!HasUnsentEdits()) rerunAt = -1f;
            if (refreshRequested || fetchInFlight)
            {
                // The result may describe a network we have not fetched yet.
                deferredSimulation = simulation;
                deferredSimulationAt = fetchSerial;
                RequestRefresh();
                return;
            }
            deferredSimulation = null;
            ApplySimulation(simulation);
        }

        private void ApplySimulation(PipeLabSimulationResponse simulation)
        {
            // The result reaches us both as our own response and as a broadcast; announce it once.
            bool changed = !SimulationActive || simulation.components.Length != simulatedValues.Count;
            float maxFlow = 0f;
            foreach (PipeLabComponentDto component in simulation.components)
            {
                if (string.IsNullOrEmpty(component?.id)) continue;
                changed |= !simulatedValues.TryGetValue(component.id, out PipeLabComponentDto previous) ||
                           previous.flow != component.flow || previous.pressure != component.pressure ||
                           previous.status != component.status || previous.burst != component.burst;
                maxFlow = Mathf.Max(maxFlow, component.flow);
            }
            string message = simulation.diagnostic?.message ?? "";
            changed |= message != DiagnosticMessage;
            simulationSignature = Signature(CurrentProject, false);
            simulationStaleAt = -1f;
            if (!changed) return;

            simulatedValues.Clear();
            foreach (PipeLabComponentDto component in simulation.components)
                if (!string.IsNullOrEmpty(component?.id)) simulatedValues[component.id] = component;
            SimulationActive = true;
            DiagnosticMessage = message;
            ApplyReadings(CurrentProject);
            Notify(true);
            SimulationCompleted?.Invoke(maxFlow);
        }

        private void ClearSimulation()
        {
            simulationStaleAt = -1f;
            if (!SimulationActive) return;
            SimulationActive = false;
            DiagnosticMessage = "";
            simulatedValues.Clear();
            // Back to what the server stores, without readings. A part stays burst there until the simulation is stopped.
            Rebuild(true);
            SetStatus("Simulation stopped");
            SimulationCompleted?.Invoke(0f);
        }

        private void ApplyReadings(PipeLabProjectSnapshot project)
        {
            foreach (PipeLabComponentDto component in project.components)
            {
                if (!simulatedValues.TryGetValue(component.id, out PipeLabComponentDto simulated)) continue;
                component.pressure = simulated.pressure;
                component.flow = simulated.flow;
                component.status = simulated.status;
                // A part that was given another material or size since then has been mended.
                component.burst = simulated.burst && component.max_pressure == simulated.max_pressure && component.material == simulated.material;
            }
        }

        // ------------------------------------------------------------------ placement

        /// <summary>
        /// Same rule as the website: join the open port closest to the drop point, turned so the two ports face each
        /// other, then join any other free ports that meet there. Worked out in Unity space, then converted back.
        /// </summary>
        private void SnapToNearestPort(PipeLabComponentCreateDto placed, List<PipeLabConnectionDto> joints)
        {
            var part = new PipeLabComponentDto { id = placed.id, type = placed.type, ports = placed.ports };
            var ownPorts = new List<PipeLabSnapPort>();
            var targets = new List<PipeLabSnapPort>();
            PipeLabSnapPlanner.CollectOwnPorts(part, ownPorts);
            PipeLabSnapPlanner.CollectTargets(CurrentProject, placed.id, IsLocked, targets);
            Vector3 drop = PipeLabCoordinates.ToUnity(placed.position);
            targets.RemoveAll(port => Vector3.Distance(drop, port.position) > SnapDistance);
            targets.Sort((a, b) => Vector3.Distance(drop, a.position).CompareTo(Vector3.Distance(drop, b.position)));

            foreach (PipeLabSnapPort target in targets)
            {
                // Of the new part's ports, use the one that leaves it closest to where it was dropped.
                float bestOffset = float.MaxValue;
                Pose best = Pose.identity;
                foreach (PipeLabSnapPort own in ownPorts)
                {
                    Pose pose = PipeLabSnapMath.Align(placed.type, Quaternion.identity, own.position, own.direction, target.position, target.direction, 1f);
                    float offset = Vector3.Distance(drop, pose.position);
                    if (offset >= bestOffset - 0.000001f || !PipeLabJoints.IsSealed(pose.position + pose.rotation * own.position,
                            pose.rotation * own.direction, target.position, target.direction)) continue;
                    bestOffset = offset;
                    best = pose;
                }
                if (bestOffset == float.MaxValue) continue;

                placed.position = PipeLabCoordinates.ToProject(best.position);
                ToProjectPose(best.rotation, out placed.rotation, out placed.properties.rotation3);
                break;
            }

            part.position = placed.position;
            part.rotation = placed.rotation;
            part.rotation3 = placed.properties.rotation3;
            var withPart = new PipeLabProjectSnapshot
            {
                components = new PipeLabComponentDto[CurrentProject.components.Length + 1], connections = CurrentProject.connections
            };
            CurrentProject.components.CopyTo(withPart.components, 0);
            withPart.components[withPart.components.Length - 1] = part;
            PipeLabSnapPlanner.PlanJoints(withPart, part.id, IsLocked, staleJoints, joints);
            foreach (PipeLabConnectionDto stale in staleJoints.ToArray()) DeleteConnection(stale.id);
        }

        private static bool IsTapOutlet(string type, string portId) => !PipeLabJoints.IsConnectable(type, portId);

        private static float SnapToQuarterTurn(float radians)
        {
            const float Quarter = Mathf.PI * 0.5f;
            float nearest = Mathf.Round(radians / Quarter) * Quarter;
            return Mathf.Abs(nearest - radians) < 0.0005f ? nearest : radians;
        }

        /// <summary>Values and ports match the website's component catalog.</summary>
        private static PipeLabComponentCreateDto BuildComponent(string type, string name, float[] position)
        {
            var component = new PipeLabComponentCreateDto
            {
                id = Guid.NewGuid().ToString(),
                type = type,
                position = new[] { position[0], position[1], position[2] },
                rotation = 0f,
                material = "PVC",
                diameter = 0.25f,
                length = 1f,
                max_pressure = 70f,
                pressure_loss = 0f,
                flow_resistance = 1f,
                open = true,
                opening = 1f,
                properties = new PipeLabComponentPropertiesDto
                {
                    rotation3 = new[] { 0f, 0f, 0f }, fluid = "Fresh water", health = 100f, lifeDays = 3650f
                }
            };

            string defaultName;
            switch (type)
            {
                case "pipe":
                    defaultName = "PVC Pipe";
                    component.length = 2f;
                    component.pressure_loss = 2f;
                    component.ports = new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) };
                    break;
                case "curved-pipe":
                    defaultName = "90° Elbow";
                    component.length = 1.2f;
                    component.pressure_loss = 2f;
                    component.ports = PipeLabDropPlanner.ElbowPorts();
                    break;
                case "valve":
                    defaultName = "Ball Valve";
                    component.material = "Brass";
                    component.max_pressure = 150f;
                    component.pressure_loss = 1f;
                    component.ports = new[] { Port("inlet", -0.39f, 0f), Port("outlet", 0.39f, 0f) };
                    break;
                case "tap":
                    defaultName = "Outlet Tap";
                    component.material = "Chrome";
                    component.max_pressure = 120f;
                    component.ports = new[] { Port("inlet", -0.5f, 0f), Port("outlet", 0.34f, 0.23f) };
                    break;
                case "tank":
                    defaultName = "Pressure Tank";
                    component.material = "Steel";
                    component.max_pressure = 200f;
                    component.ports = new[] { new PipeLabPortDto { id = "inlet", direction = "bidirectional", position = new[] { 0.59f, 0.25f, 0f }, vector = new[] { 0f, 1f, 0f }, diameter = 0.25f } };
                    break;
                case "custom":
                    defaultName = "Custom object";
                    component.material = "Steel";
                    component.max_pressure = 100f;
                    component.pressure_loss = 2f;
                    component.ports = new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) };
                    break;
                default:
                    return null;
            }
            component.name = string.IsNullOrWhiteSpace(name) ? defaultName : name;
            return component;
        }

        private static PipeLabPortDto Port(string id, float x, float z)
        {
            return new PipeLabPortDto
            {
                id = id,
                direction = "bidirectional",
                position = new[] { x, 0f, z },
                vector = new[] { DirectionSign(x), 0f, DirectionSign(z) },
                diameter = 0.25f
            };
        }

        private static float DirectionSign(float value) => value > 0f ? 1f : value < 0f ? -1f : 0f;

        // ------------------------------------------------------------------ helpers

        private string ProjectUrl() => apiBaseUrl + "/projects/" + Uri.EscapeDataString(projectId);

        private IEnumerator Send(string method, string url, string body, HttpResult result)
        {
            using (var request = new UnityWebRequest(url, method))
            {
                if (body != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = Mathf.Max(1, Mathf.CeilToInt(requestTimeoutSeconds));
                UnityWebRequestAsyncOperation operation = null;
                // Throws when Player Settings forbid plain HTTP.
                try { operation = request.SendWebRequest(); }
                catch (InvalidOperationException exception) { result.error = exception.Message; }
                if (operation == null) yield break;
                yield return operation;
                result.ok = request.result == UnityWebRequest.Result.Success;
                result.code = request.responseCode;
                result.text = request.downloadHandler.text;
                result.error = request.error;
            }
        }

        private static T Parse<T>(string json, out string error) where T : class
        {
            error = null;
            try { return JsonUtility.FromJson<T>(json); }
            catch (ArgumentException exception)
            {
                error = exception.Message;
                return null;
            }
        }

        /// <summary>Accepts a full URL or just a host; a bare host gets http and the API's port 8000.</summary>
        private static bool TryNormalizeUrl(string value, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string text = value.Trim().TrimEnd('/');
            if (text.IndexOf("://", StringComparison.Ordinal) < 0)
                text = "http://" + text + (text.IndexOf(':') < 0 ? ":8000" : "");
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri uri) || string.IsNullOrEmpty(uri.Host) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return false;
            normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            return true;
        }

        private static string ValidateSnapshot(PipeLabProjectSnapshot snapshot)
        {
            if (snapshot == null) return "response was empty or not a JSON object";
            if (string.IsNullOrWhiteSpace(snapshot.id)) return "project ID is missing";
            if (snapshot.components == null) return "components list is missing";
            if (snapshot.connections == null) return "connections list is missing";
            if (!IsFinite(snapshot.source_pressure)) return "source pressure is not finite";

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (PipeLabComponentDto component in snapshot.components)
            {
                if (component == null || string.IsNullOrWhiteSpace(component.id)) return "a component has no ID";
                if (!ids.Add(component.id)) return "duplicate component ID: " + component.id;
                if (string.IsNullOrWhiteSpace(component.type)) return "component " + component.id + " has no type";
                if (!HasThreeFiniteValues(component.position)) return "component " + component.id + " has an invalid position";
                if (!IsFinite(component.rotation) || !IsFinite(component.diameter) || !IsFinite(component.length))
                    return "component " + component.id + " has non-finite numeric values";
            }
            return null;
        }

        /// <summary>One bad connection row should not hide the whole project.</summary>
        private static void RemoveDanglingConnections(PipeLabProjectSnapshot project)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (PipeLabComponentDto component in project.components) ids.Add(component.id);
            project.connections = Array.FindAll(project.connections, c => c != null && !string.IsNullOrEmpty(c.id) &&
                c.from_component != null && c.to_component != null &&
                ids.Contains(c.from_component) && ids.Contains(c.to_component));
        }

        private static bool HasThreeFiniteValues(float[] values) => values != null && values.Length >= 3 &&
            IsFinite(values[0]) && IsFinite(values[1]) && IsFinite(values[2]);
        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static string Json(float value) => value.ToString("R", CultureInfo.InvariantCulture);
        private static string Json(float[] v) => "[" + Json(v[0]) + "," + Json(v[1]) + "," + Json(v[2]) + "]";

        /// <summary>Order-independent fingerprint. Without details it covers only what affects a simulation.</summary>
        private static string Signature(PipeLabProjectSnapshot project, bool details)
        {
            var builder = new StringBuilder(1024);
            builder.Append(project.id).Append('|').Append(Json(project.source_pressure));
            if (details) builder.Append('|').Append(project.name);
            var components = (PipeLabComponentDto[])project.components.Clone();
            Array.Sort(components, (a, b) => StringComparer.Ordinal.Compare(a.id, b.id));
            foreach (PipeLabComponentDto component in components)
            {
                builder.Append('|').Append(component.id).Append(':').Append(component.type).Append(':').Append(component.open);
                AppendValue(builder, component.rotation);
                AppendValue(builder, component.opening);
                AppendValue(builder, component.max_pressure);
                AppendValue(builder, component.flow_resistance);
                AppendValues(builder, component.position);
                AppendValues(builder, component.rotation3);
                if (component.ports != null)
                    foreach (PipeLabPortDto port in component.ports)
                    {
                        builder.Append(';').Append(port?.id);
                        AppendValues(builder, port?.position);
                    }
                if (!details) continue;
                builder.Append(':').Append(component.name).Append(':').Append(component.material).Append(':').Append(component.status)
                    .Append(':').Append(component.burst);
                AppendValue(builder, component.diameter);
                AppendValue(builder, component.length);
                AppendValue(builder, component.pressure);
                AppendValue(builder, component.flow);
            }
            var connections = (PipeLabConnectionDto[])project.connections.Clone();
            Array.Sort(connections, (a, b) => StringComparer.Ordinal.Compare(a.id, b.id));
            foreach (PipeLabConnectionDto connection in connections)
                builder.Append('|').Append(connection.id).Append(':').Append(connection.from_component).Append(':')
                    .Append(connection.from_port).Append(':').Append(connection.to_component).Append(':').Append(connection.to_port);
            return builder.ToString();
        }

        private static void AppendValue(StringBuilder builder, float value) => builder.Append(':').Append(Json(value));

        private static void AppendValues(StringBuilder builder, float[] values)
        {
            if (values == null) return;
            foreach (float value in values) AppendValue(builder, value);
        }

        private void SetStatus(string status)
        {
            if (Status == status) return;
            Status = status;
            Debug.Log("[PipeLab] " + status, this);
            StatusChanged?.Invoke(status);
        }
    }
}
