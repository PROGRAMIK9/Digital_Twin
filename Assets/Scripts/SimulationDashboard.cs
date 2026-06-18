using UnityEngine;
using Microsoft.MixedReality.Toolkit.UI;
using TMPro;

public class SimulationDashboard : MonoBehaviour
{
    [Header("Connections")]
    public IotConnection1 iotManager; // Your main simulation script
    public TextMeshPro textDisplay;   // The text hovering in the air
    public PinchSlider flowSlider;    // The MRTK slider

    void Start()
    {
        // Sync the slider position to the starting water flow
        if (flowSlider != null && iotManager != null)
        {
            flowSlider.SliderValue = iotManager.simulatedFlowRate / 100f;
            UpdateTextDisplay();
        }
    }

    // The slider will trigger this function every time you pinch and drag it
    public void OnSliderUpdated(SliderEventData eventData)
    {
        if (iotManager != null)
        {
            // Convert the 0.0-1.0 slider value to a 0-100 flow rate
            iotManager.simulatedFlowRate = eventData.NewValue * 100f;
            UpdateTextDisplay();
        }
    }

    void UpdateTextDisplay()
    {
        if (textDisplay != null && iotManager != null)
        {
            // Formats the number to 1 decimal place (e.g., "Flow: 45.2 L/min")
            textDisplay.text = "Flow: " + iotManager.simulatedFlowRate.ToString("F1") + " L/min";
        }
    }
}