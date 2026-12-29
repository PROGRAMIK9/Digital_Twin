using System.Collections;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Shows or hides the scene's original ESP32 rig, which stands where the pipe network appears.
    /// Only renderers, canvases and colliders are switched. Objects and scripts stay active, so
    /// the sensor connection keeps running while the rig is hidden.
    /// </summary>
    public sealed class PipeLabSensorRig : MonoBehaviour
    {
        private const string PreferenceKey = "PipeLab.SensorRigVisible";

        private readonly List<GameObject> rigRoots = new List<GameObject>();
        // Exactly the components this script switched off, so nothing else is ever switched on.
        private readonly List<Component> switchedOff = new List<Component>();
        private bool visible = true;

        public static PipeLabSensorRig Instance { get; private set; }

        /// <summary>False when the scene has no content of its own to show.</summary>
        public bool HasContent => rigRoots.Count > 0;

        public bool Visible
        {
            get => visible;
            set
            {
                if (visible == value) return;
                Apply(value);
                PlayerPrefs.SetInt(PreferenceKey, value ? 1 : 0);
                PlayerPrefs.Save();
            }
        }

        /// <summary>Call before creating anything else, while the scene holds only its own content.</summary>
        public static PipeLabSensorRig Create(GameObject root)
        {
            var rig = root.AddComponent<PipeLabSensorRig>();
            Instance = rig;
            foreach (GameObject candidate in root.scene.GetRootGameObjects())
                if (candidate != root && IsRigContent(candidate)) rig.rigRoots.Add(candidate);
            rig.Apply(PlayerPrefs.GetInt(PreferenceKey, 0) == 1);
            return rig;
        }

        private static bool IsRigContent(GameObject candidate)
        {
            if (candidate.name.StartsWith("MixedReality") || candidate.name.StartsWith("Spatial Awareness")) return false;
            if (candidate.GetComponentInChildren<MixedRealityToolkit>(true) != null ||
                candidate.GetComponentInChildren<Camera>(true) != null ||
                candidate.GetComponentInChildren<IotConnection1>(true) != null) return false;
            return candidate.GetComponentInChildren<Renderer>(true) != null ||
                   candidate.GetComponentInChildren<Canvas>(true) != null ||
                   candidate.GetComponentInChildren<Collider>(true) != null;
        }

        private IEnumerator Start()
        {
            // Some of the rig's own scripts add visuals in their Start.
            yield return null;
            if (!visible) SwitchOff();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Apply(bool show)
        {
            visible = show;
            if (!show) { SwitchOff(); return; }
            foreach (Component component in switchedOff) SetEnabled(component, true);
            switchedOff.Clear();
        }

        private void SwitchOff()
        {
            foreach (GameObject root in rigRoots)
            {
                if (root == null) continue;
                foreach (Renderer item in root.GetComponentsInChildren<Renderer>(true)) if (item.enabled) switchedOff.Add(item);
                foreach (Canvas item in root.GetComponentsInChildren<Canvas>(true)) if (item.enabled) switchedOff.Add(item);
                foreach (Collider item in root.GetComponentsInChildren<Collider>(true)) if (item.enabled) switchedOff.Add(item);
            }
            foreach (Component component in switchedOff) SetEnabled(component, false);
        }

        private static void SetEnabled(Component component, bool value)
        {
            switch (component)
            {
                case Renderer item when item != null: item.enabled = value; break;
                case Canvas item when item != null: item.enabled = value; break;
                case Collider item when item != null: item.enabled = value; break;
            }
        }
    }
}
