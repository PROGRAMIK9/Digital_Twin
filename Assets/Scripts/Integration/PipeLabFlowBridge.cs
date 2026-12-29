using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>Forwards backend flow results into the Digital Twin's existing water stream visuals.</summary>
    public sealed class PipeLabFlowBridge : MonoBehaviour
    {
        private PipeLabProjectClient projectClient;
        private IotConnection1 iotConnection;
        private bool drivingStreams;

        public void SetClient(PipeLabProjectClient client)
        {
            if (projectClient != null) projectClient.SimulationCompleted -= OnSimulationCompleted;
            projectClient = client;
            iotConnection = FindObjectOfType<IotConnection1>();
            if (projectClient != null) projectClient.SimulationCompleted += OnSimulationCompleted;
        }

        private void OnDestroy()
        {
            if (projectClient != null) projectClient.SimulationCompleted -= OnSimulationCompleted;
        }

        private void OnSimulationCompleted(float flowRate)
        {
            // Zero means stopped or out of date. Ignore it unless this bridge started the water,
            // so opening a project never disconnects the live ESP32 sensor.
            if (flowRate <= 0f && !drivingStreams) return;
            drivingStreams = flowRate > 0f;
            if (iotConnection == null) iotConnection = FindObjectOfType<IotConnection1>();
            if (iotConnection != null) iotConnection.ApplyPipeLabFlow(flowRate);
        }
    }
}
