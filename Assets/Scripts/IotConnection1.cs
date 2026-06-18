using NativeWebSocket;
using System.Text;
using UnityEngine;

public class IotConnection1 : MonoBehaviour
{
    [Header("System Mode")]
    [Tooltip("Check this to manually test visuals in Unity. Uncheck to connect to ESP32.")]
    public bool simulationMode = true;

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

    async void Start()
    {
        // Only attempt to connect to the physical hardware if we are NOT simulating
        if (!simulationMode)
        {
            websocket = new WebSocket("ws://10.112.86.21:81");

            websocket.OnOpen += () => Debug.Log("HoloLens connected to ESP32!");
            websocket.OnError += (e) => Debug.Log("Error! " + e);
            websocket.OnClose += (e) => Debug.Log("Connection closed!");

            websocket.OnMessage += (bytes) =>
            {
                string jsonString = Encoding.UTF8.GetString(bytes);
                TelemetryData data = JsonUtility.FromJson<TelemetryData>(jsonString);
                UpdateTwin(data);
            };

            await websocket.Connect();
        }
        else
        {
            Debug.Log("Starting in Simulation Mode. Ignoring ESP32.");
        }
    }

    void Update()
    {
        if (simulationMode)
        {
            // Create fake telemetry data from the sliders in the Inspector
            TelemetryData mockData = new TelemetryData();
            mockData.flow = simulatedFlowRate;
            mockData.moisture = simulatedMoisture;

            // Feed it to the exact same visual function the ESP32 uses
            UpdateTwin(mockData);
        }
        else
        {
            // NativeWebSocket requires this in the update loop for live data
#if !UNITY_WEBGL || UNITY_EDITOR
            if (websocket != null && websocket.State == WebSocketState.Open)
            {
                websocket.DispatchMessageQueue();
            }
#endif
        }
    }

    void UpdateTwin(TelemetryData data)
    {
        // --- 1. INFER VALVE ANGLE FROM FLOW RATE ---
        if (valveHandle != null)
        {
            float flowRatio = Mathf.Clamp01(data.flow / maxFlowRate);
            float inferredAngle = flowRatio * 90f;
            valveHandle.localRotation = Quaternion.Euler(0f, inferredAngle, 0f);
        }

        // --- 2. DYNAMIC SOIL COLOR BLENDING ---
        if (soilRenderer != null)
        {
            Color dry = new Color(0.82f, 0.70f, 0.55f);
            Color wet = new Color(0.24f, 0.15f, 0.13f);

            float targetFactor = Mathf.Clamp01(data.moisture / 100f);
            soilRenderer.material.color = Color.Lerp(dry, wet, targetFactor);
        }

        // --- 3. WATER STREAM FLOW ---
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
        if (websocket != null && websocket.State != WebSocketState.Closed)
        {
            await websocket.Close();
        }
    }
}

[System.Serializable]
public class TelemetryData
{
    public float moisture;
    public float flow;
    public float valveAngle;
}