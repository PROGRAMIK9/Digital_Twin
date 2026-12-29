using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using System;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Bar at the front of the network. One hand moves and turns everything; two hands also scale it.
    /// This changes the local view only, never the shared project.
    /// </summary>
    public sealed class PipeLabTableHandle : MonoBehaviour
    {
        private const float MinRootScale = 0.02f;
        private const float MaxRootScale = 1f;

        private Transform contentRoot;
        private BoxCollider grabCollider;
        private ObjectManipulator manipulator;
        private Vector3 startPosition;
        private Quaternion startRotation;
        private Vector3 startScale;
        private uint sourceId;
        private bool hasSource;
        private bool releasing;

        public bool IsHeld { get; private set; }
        public event Action Released;

        public static PipeLabTableHandle Create(Transform root)
        {
            var bar = new GameObject("PipeLab table handle");
            bar.transform.SetParent(root, false);
            var handle = bar.AddComponent<PipeLabTableHandle>();
            handle.Build(root);
            return handle;
        }

        private void Build(Transform root)
        {
            contentRoot = root;
            // The mesh is one unit long and stretched by Place(), so the shape is built once.
            PipeLabMeshes.Part(transform, "Bar", PipeLabMeshes.RoundedBox(new Vector3(1f, 1f, 1f), 0.2f),
                PipeLabMaterials.Get("Steel"), Vector3.zero, Quaternion.identity);
            grabCollider = gameObject.AddComponent<BoxCollider>();
            grabCollider.size = new Vector3(1f, 2f, 2f);
            gameObject.AddComponent<NearInteractionGrabbable>();

            manipulator = gameObject.AddComponent<ObjectManipulator>();
            manipulator.HostTransform = contentRoot;
            manipulator.ManipulationType = ManipulationHandFlags.OneHanded | ManipulationHandFlags.TwoHanded;
            manipulator.TwoHandedManipulationType = TransformFlags.Move | TransformFlags.Rotate | TransformFlags.Scale;
            gameObject.AddComponent<PipeLabYawConstraint>();
            var limits = gameObject.AddComponent<MinMaxScaleConstraint>();
            limits.RelativeToInitialState = false;
            limits.ScaleMinimum = MinRootScale;
            limits.ScaleMaximum = MaxRootScale;
            manipulator.OnManipulationStarted.AddListener(OnGrabbed);
            manipulator.OnManipulationEnded.AddListener(OnReleased);
        }

        /// <summary>Puts the bar in front of the network. Bounds are in content space.</summary>
        public void Place(Bounds bounds)
        {
            float metre = 1f / Mathf.Max(0.0001f, contentRoot.lossyScale.x);
            float thickness = 0.025f * metre;
            transform.localPosition = new Vector3(bounds.center.x, bounds.min.y, bounds.min.z - 0.07f * metre);
            transform.localRotation = Quaternion.identity;
            // Long enough for two hands, short enough to stay in view.
            transform.localScale = new Vector3(Mathf.Clamp(bounds.size.x * 0.5f, 0.3f * metre, 0.7f * metre), thickness, thickness);
        }

        private void OnGrabbed(ManipulationEventData data)
        {
            IsHeld = true;
            releasing = false;
            startPosition = contentRoot.position;
            startRotation = contentRoot.rotation;
            startScale = contentRoot.localScale;
            hasSource = data.Pointer?.InputSourceParent != null;
            sourceId = hasSource ? data.Pointer.InputSourceParent.SourceId : 0;
        }

        private void OnReleased(ManipulationEventData data) { releasing = IsHeld; }

        /// <summary>
        /// Only the last hand to go is a cancelled grab. If another hand still holds the bar, MRTK carries on with it.
        /// </summary>
        public void SourceLost(uint lostSourceId)
        {
            if (releasing && hasSource && sourceId == lostSourceId)
            {
                contentRoot.SetPositionAndRotation(startPosition, startRotation);
                contentRoot.localScale = startScale;
            }
        }

        private void LateUpdate()
        {
            if (!releasing) return;
            End();
        }

        private void End()
        {
            releasing = false;
            IsHeld = false;
            Released?.Invoke();
        }

        private void OnDisable()
        {
            if (!IsHeld) return;
            manipulator.ForceEndManipulation();
            End();
        }

        private void OnDestroy()
        {
            if (manipulator == null) return;
            manipulator.OnManipulationStarted.RemoveListener(OnGrabbed);
            manipulator.OnManipulationEnded.RemoveListener(OnReleased);
        }
    }
}
