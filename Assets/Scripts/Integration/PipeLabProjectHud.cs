using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using BlockyInventory;

namespace PipeLab.Integration
{
    /// <summary>Lightweight runtime HUD for connection state, selection, and valve toggles.</summary>
    public sealed class PipeLabProjectHud : MonoBehaviour
    {
        [SerializeField] private PipeLabProjectClient projectClient;
        [SerializeField] private PipeLabProjectRenderer projectRenderer;
        [SerializeField] private BlockyInventoryUI componentInventory;
        [SerializeField] private bool showKeyboardHelp = true;

        private string selectedSummary = "Select a component";
        private string lastStatus = "Not connected";
        private string selectedComponentId;
        private bool selectedIsValve;
        private InventoryItemData selectedInventoryItem;

        public void SetReferences(PipeLabProjectClient client, PipeLabProjectRenderer renderer, BlockyInventoryUI inventory = null)
        {
            if (projectRenderer != null) projectRenderer.ComponentSelected -= OnComponentSelected;
            if (projectClient != null) projectClient.StatusChanged -= OnStatusChanged;
            if (componentInventory != null) componentInventory.ItemDropped -= OnInventoryItemDropped;
            if (componentInventory != null) componentInventory.ItemSelected -= OnInventoryItemSelected;
            projectClient = client;
            projectRenderer = renderer;
            componentInventory = inventory;
            if (projectRenderer != null) projectRenderer.ComponentSelected += OnComponentSelected;
            if (projectClient != null)
            {
                projectClient.StatusChanged += OnStatusChanged;
                lastStatus = projectClient.Status;
            }
            if (componentInventory != null)
            {
                componentInventory.ItemDropped += OnInventoryItemDropped;
                componentInventory.ItemSelected += OnInventoryItemSelected;
            }
        }

        private void Awake()
        {
            ResolveReferences();
        }

        private void Start() { ResolveReferences(); }

        private void ResolveReferences()
        {
            if (projectClient == null) projectClient = FindObjectOfType<PipeLabProjectClient>();
            if (projectRenderer == null) projectRenderer = FindObjectOfType<PipeLabProjectRenderer>();
            if (componentInventory == null) componentInventory = FindObjectOfType<BlockyInventoryUI>();
            if (projectRenderer != null)
            {
                projectRenderer.ComponentSelected -= OnComponentSelected;
                projectRenderer.ComponentSelected += OnComponentSelected;
            }
            if (projectClient != null)
            {
                projectClient.StatusChanged -= OnStatusChanged;
                projectClient.StatusChanged += OnStatusChanged;
                lastStatus = projectClient.Status;
            }
            if (componentInventory != null)
            {
                componentInventory.ItemDropped -= OnInventoryItemDropped;
                componentInventory.ItemDropped += OnInventoryItemDropped;
                componentInventory.ItemSelected -= OnInventoryItemSelected;
                componentInventory.ItemSelected += OnInventoryItemSelected;
            }
        }

        private void OnDestroy()
        {
            if (projectRenderer != null) projectRenderer.ComponentSelected -= OnComponentSelected;
            if (projectClient != null) projectClient.StatusChanged -= OnStatusChanged;
            if (componentInventory != null)
            {
                componentInventory.ItemDropped -= OnInventoryItemDropped;
                componentInventory.ItemSelected -= OnInventoryItemSelected;
            }
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
                projectClient?.FetchSnapshot();

            if (selectedInventoryItem != null && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame &&
                !IsPointerOverUi(Mouse.current.position.ReadValue()))
                PlaceSelectedInventoryItem(Mouse.current.position.ReadValue());
        }

        private void OnInventoryItemSelected(int slot, InventoryItemData item)
        {
            selectedInventoryItem = item;
            if (item != null)
            {
                lastStatus = "Placing " + item.displayName + " at the center of the project view.";
                PlaceSelectedInventoryItem(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));
            }
        }

        private void OnComponentSelected(PipeLabComponentDto component)
        {
            if (component == null) { selectedComponentId = null; selectedIsValve = false; selectedSummary = "Select a component"; return; }
            selectedComponentId = component.id;
            selectedIsValve = component.type == "valve" || component.type == "tap";
            selectedSummary = component.name + "  |  " + component.type +
                              ((component.type == "valve" || component.type == "tap")
                                  ? "  |  " + (component.open ? "Open" : "Closed")
                                  : "");
        }

        private void OnStatusChanged(string status) { lastStatus = status; }

        private bool OnInventoryItemDropped(InventoryItemData item, Vector2 screenPosition)
        {
            bool placed = PlaceInventoryItem(item, screenPosition);
            if (placed && selectedInventoryItem != null && selectedInventoryItem.id == item.id)
                selectedInventoryItem = null;
            return placed;
        }

        private static bool IsPointerOverUi(Vector2 screenPosition)
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) return false;
            var pointer = new PointerEventData(eventSystem) { position = screenPosition };
            var results = new List<RaycastResult>();
            eventSystem.RaycastAll(pointer, results);
            foreach (RaycastResult result in results)
                if (result.module is GraphicRaycaster) return true;
            return false;
        }

        private bool PlaceSelectedInventoryItem(Vector2 screenPosition)
        {
            if (selectedInventoryItem == null) return false;
            bool placed = PlaceInventoryItem(selectedInventoryItem, screenPosition);
            if (placed)
            {
                componentInventory?.RemoveItem(selectedInventoryItem.id);
                selectedInventoryItem = null;
            }
            return placed;
        }

        private bool PlaceInventoryItem(InventoryItemData item, Vector2 screenPosition)
        {
            if (item == null || projectClient == null || projectRenderer == null) return false;
            if (projectClient.CurrentProject == null)
            {
                lastStatus = "Waiting for the shared website project to load.";
                return false;
            }
            string type;
            switch (item.id)
            {
                case "pvc_pipe": type = "pipe"; break;
                case "elbow_90": type = "curved-pipe"; break;
                case "ball_valve": type = "valve"; break;
                case "outlet_tap": type = "tap"; break;
                case "pressure_gauge": type = "custom"; break;
                default:
                    lastStatus = "This inventory item is not a network component.";
                    return false;
            }

            if (!projectRenderer.TryGetProjectPosition(screenPosition, out float[] position))
            {
                lastStatus = "Drop over the project view to place a component.";
                return false;
            }
            projectClient.CreateComponent(type, item.displayName, position);
            return true;
        }

        private void OnGUI()
        {
            const int pad = 16;
            GUI.Box(new Rect(pad, pad, 480, showKeyboardHelp ? 154 : 120), "PipeLab Unity Client");
            GUI.Label(new Rect(pad + 12, pad + 28, 450, 24), lastStatus);
            GUI.Label(new Rect(pad + 12, pad + 52, 450, 24), selectedSummary);
            if (GUI.Button(new Rect(pad + 12, pad + 78, 112, 28), "Refresh"))
                projectClient?.FetchSnapshot();
            if (GUI.Button(new Rect(pad + 132, pad + 78, 136, 28), "Run flow simulation"))
                projectClient?.RunSimulation();
            if (selectedIsValve && GUI.Button(new Rect(pad + 276, pad + 78, 190, 28), "Toggle valve"))
                projectClient?.ToggleValve(selectedComponentId);
            if (showKeyboardHelp)
                GUI.Label(new Rect(pad + 12, pad + 110, 450, 28), "Click a hotbar part to place at center, or drag it into position  |  R: refresh");
        }
    }
}
