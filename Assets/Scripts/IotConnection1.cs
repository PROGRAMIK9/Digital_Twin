using NativeWebSocket;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

public class IotConnection1 : MonoBehaviour
{
    [Header("System Mode")]
    [Tooltip("Can be changed at runtime via Inspector or UI Toggle.")]
    public bool simulationMode = false;

    [Header("Simulation Controls")]
    [Range(0f, 30f)] public float simulatedFlowRate = 0f;
    [Range(0f, 100f)] public float simulatedMoisture = 50f;

    [Header("Digital Twin Targets")]
    public Transform valveHandle;
    public MeshRenderer soilRenderer;
    public WaterStreamController[] waterStreams;

    [Header("System Calibration")]
    public float maxFlowRate = 30.0f;

    private WebSocket websocket;
    private bool isConnecting = false;
    private bool pipeLabFlowActive;
    private float pipeLabFlowRate;

    void Start()
    {
        // Initial setup based on default inspector choice
        HandleModeSwitch();
    }

    void Update()
    {
        if (pipeLabFlowActive)
        {
            UpdateTwin(new TelemetryData { flow = pipeLabFlowRate, moisture = simulatedMoisture });
            return;
        }
        if (simulationMode)
        {
            TelemetryData mockData = new TelemetryData
            {
                flow = simulatedFlowRate,
                moisture = simulatedMoisture
            };
            UpdateTwin(mockData);
        }
        else
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (websocket != null && websocket.State == WebSocketState.Open)
            {
                websocket.DispatchMessageQueue();
            }
#endif
        }
    }

    /// <summary>
    /// Call this method from your HoloLens UI Toggle to switch modes at runtime.
    /// </summary>
    public async void ToggleSimulationMode(bool isSimulating)
    {
        if (simulationMode == isSimulating) return; // No change

        simulationMode = isSimulating;
        if (!simulationMode) pipeLabFlowActive = false;
        await HandleModeSwitch();
    }

    public async void ApplyPipeLabFlow(float flowRate)
    {
        pipeLabFlowRate = Mathf.Max(0f, flowRate);
        pipeLabFlowActive = true;
        if (!simulationMode)
        {
            simulationMode = true;
            await DisconnectWebSocket();
        }
        UpdateTwin(new TelemetryData { flow = pipeLabFlowRate, moisture = simulatedMoisture });
    }

    private async Task HandleModeSwitch()
    {
        if (!simulationMode)
        {
            Debug.Log("Switching to Live IoT Mode. Connecting to ESP32...");
            await ConnectWebSocket();
        }
        else
        {
            Debug.Log("Switching to Simulation Mode. Closing ESP32 connection...");
            await DisconnectWebSocket();
        }
    }

    private async Task ConnectWebSocket()
    {
        if (isConnecting || (websocket != null && websocket.State == WebSocketState.Open)) return;

        isConnecting = true;
        websocket = new WebSocket("ws://10.112.86.21:81");

        websocket.OnOpen += () => Debug.Log("<color=green>HoloLens successfully connected to ESP32!</color>");
        websocket.OnError += (e) => Debug.LogError("WebSocket Error: " + e);
        websocket.OnClose += (e) => Debug.Log("WebSocket Connection closed.");

        websocket.OnMessage += (bytes) =>
        {
            string jsonString = Encoding.UTF8.GetString(bytes);
            // Debug log to ensure data layout matches your class keys exactly
            Debug.Log("Received Data: " + jsonString);

            TelemetryData data = JsonUtility.FromJson<TelemetryData>(jsonString);
            UpdateTwin(data);
        };

        await websocket.Connect();
        isConnecting = false;
    }

    private async Task DisconnectWebSocket()
    {
        if (websocket != null && (websocket.State == WebSocketState.Open || websocket.State == WebSocketState.Connecting))
        {
            await websocket.Close();
        }
    }

    void UpdateTwin(TelemetryData data)
    {
        // 1. Valve Rotation Mechanics
        if (valveHandle != null)
        {
            float flowRatio = Mathf.Clamp01(data.flow / maxFlowRate);
            float inferredAngle = flowRatio * 90f;
            valveHandle.localRotation = Quaternion.Euler(0f, inferredAngle, 0f);
        }

        // 2. Dynamic Soil Material Blend
        if (soilRenderer != null)
        {
            Color dry = new Color(0.82f, 0.70f, 0.55f);
            Color wet = new Color(0.24f, 0.15f, 0.13f);

            float targetFactor = Mathf.Clamp01(data.moisture / 100f);
            soilRenderer.material.color = Color.Lerp(dry, wet, targetFactor);
        }

        // 3. Water Particles / Stream Management
        if (waterStreams != null)
        {
            foreach (var stream in waterStreams)
            {
                if (stream != null)
                {
                    stream.activeFlowRate = data.flow;
                }
            }
        }
    }

    private async void OnApplicationQuit()
    {
        await DisconnectWebSocket();
    }
}

[System.Serializable]
public class TelemetryData
{
    public float moisture;
    public float flow;
    public float valveAngle;
}
