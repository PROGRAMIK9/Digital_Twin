using Microsoft.MixedReality.Toolkit;
using UnityEngine;
using UnityEngine.EventSystems;

namespace PipeLab.Integration
{
    /// <summary>Creates the live project view, hand interaction and world-space UI in any loaded scene.</summary>
    public static class PipeLabBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateClient()
        {
            if (Object.FindObjectOfType<PipeLabProjectClient>() != null) return;

            // MRTK's own input module handles hands, rays and the mouse. A second raycaster would
            // select parts twice, so it is only added to scenes that do not use MRTK.
            if (!MixedRealityToolkit.IsInitialized)
                foreach (Camera camera in Object.FindObjectsOfType<Camera>())
                    if (camera.GetComponent<PhysicsRaycaster>() == null)
                        camera.gameObject.AddComponent<PhysicsRaycaster>();

            var root = new GameObject("PipeLab Integration");
            // Must run first, so it only ever finds the scene's own objects.
            PipeLabSensorRig.Create(root);
            var client = root.AddComponent<PipeLabProjectClient>();
            client.ConfigureFromEnvironment(
                System.Environment.GetEnvironmentVariable("PIPELAB_API_URL"),
                System.Environment.GetEnvironmentVariable("PIPELAB_PROJECT_ID"));

            // Interaction and UI subscribe before the first snapshot can create any parts.
            var renderer = root.AddComponent<PipeLabProjectRenderer>();
            var hands = CreateChild<PipeLabManipulation>(root, "Hand interaction");
            hands.SetReferences(client, renderer);
            var controls = CreateChild<PipeLabControlPanel>(root, "Control panel");
            controls.SetReferences(client, renderer);
            var palette = CreateChild<PipeLabPartsPalette>(root, "Parts palette");
            palette.SetReferences(client, renderer);
            CreateChild<PipeLabPlacement>(root, "Placement").SetReferences(client, renderer, hands, controls, palette);
            CreateChild<PipeLabInspector>(root, "Part inspector").SetReferences(client, renderer);
            root.AddComponent<PipeLabFlowBridge>().SetClient(client);
            renderer.SetClient(client);
        }

        private static T CreateChild<T>(GameObject root, string name) where T : Component
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            return child.AddComponent<T>();
        }
    }
}
