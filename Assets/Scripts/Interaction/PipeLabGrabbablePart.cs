using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>One grab of one part: lock, snap preview, then commit, tap or cancel.</summary>
    public sealed class PipeLabGrabbablePart : MonoBehaviour
    {
        private enum State { Idle, Held, Releasing }

        private const float PreviewSeconds = 0.05f;

        private readonly PipeLabSnapPreview preview = new PipeLabSnapPreview();
        private PipeLabManipulation owner;
        private ObjectManipulator manipulator;
        private PipeLabYawConstraint yaw;
        private string componentId;
        private State state;
        private Vector3 startPosition;
        private Quaternion startRotation;
        private uint sourceId;
        private bool hasSource;
        private bool wasMoved;
        private float tapDistance;
        private Pose previewPose;
        private float nextPreview;

        public string ComponentId => componentId;
        // Content-space units per website unit. The content root's own scale is separate.
        private float PartScale => transform.localScale.x;

        public void Initialize(PipeLabManipulation manipulation, PipeLabComponentDto component)
        {
            owner = manipulation;
            componentId = component.id;

            if (GetComponent<NearInteractionGrabbable>() == null) gameObject.AddComponent<NearInteractionGrabbable>();
            yaw = gameObject.AddComponent<PipeLabYawConstraint>();
            manipulator = gameObject.AddComponent<ObjectManipulator>();
            manipulator.ManipulationType = ManipulationHandFlags.OneHanded;
            manipulator.AllowFarManipulation = true;
            manipulator.OnManipulationStarted.AddListener(OnGrabbed);
            manipulator.OnManipulationEnded.AddListener(OnReleased);
        }

        private void OnGrabbed(ManipulationEventData data)
        {
            if (owner == null || state != State.Idle) return;
            state = State.Held;
            startPosition = transform.localPosition;
            startRotation = transform.localRotation;
            wasMoved = false;
            nextPreview = 0f;

            hasSource = data.Pointer?.InputSourceParent != null;
            sourceId = hasSource ? data.Pointer.InputSourceParent.SourceId : 0;
            Camera camera = CameraCache.Main;
            float distance = camera != null ? Vector3.Distance(camera.transform.position, transform.position) : 0f;
            // Far rays shake more, so the tap allowance grows with distance.
            tapDistance = data.IsNearInteraction ? 0.012f : Mathf.Max(0.012f, distance * 0.015f);

            owner.PartGrabbed(this);
        }

        private void OnReleased(ManipulationEventData data)
        {
            // MRTK reports lost tracking as pointer up, before the source-lost event of the
            // same frame. Waiting for LateUpdate lets a lost hand cancel instead of commit.
            if (state == State.Held) state = State.Releasing;
        }

        /// <summary>The hand or controller disappeared.</summary>
        public void SourceLost(uint lostSourceId)
        {
            if (state != State.Idle && hasSource && sourceId == lostSourceId) Cancel(true);
        }

        /// <summary>The project changed while the part was held.</summary>
        public void ProjectChanged()
        {
            nextPreview = 0f;
            previewPose = default;
        }

        private void LateUpdate()
        {
            if (state == State.Idle || owner == null) return;
            if (owner.Client.FindComponent(componentId) == null ||
                !owner.Renderer.TryGetView(componentId, out GameObject view) || view != gameObject)
            {
                Cancel(false);
                return;
            }

            if (state == State.Held)
            {
                float turn = owner.ReadTurnKeys();
                if (turn != 0f)
                {
                    yaw.ExtraYaw += turn;
                    wasMoved = true;
                }
            }
            if (!wasMoved)
            {
                Vector3 travelled = transform.position - transform.parent.TransformPoint(startPosition);
                wasMoved = travelled.sqrMagnitude > tapDistance * tapDistance ||
                           Quaternion.Angle(transform.localRotation, startRotation) > 8f;
            }

            if (wasMoved && state == State.Held) UpdatePreview();
            if (state == State.Releasing) Finish();
        }

        private void Finish()
        {
            if (!wasMoved)
            {
                RestoreStart();
                End();
                owner.SelectPart(componentId);
                return;
            }

            // Worked out again, because the hand may have moved since the last preview.
            PipeLabDrop drop = PlanDrop();
            PipeLabPlacedPart landed = drop?.Find(componentId);
            if (landed == null)
            {
                RestoreStart();
                End();
                return;
            }
            transform.localPosition = landed.position - owner.Renderer.ContentOrigin;
            transform.localRotation = landed.rotation;
            owner.Client.ApplyDrop(componentId, drop);
            End();
            owner.SelectPart(componentId);
        }

        /// <summary>Where the part is held, in project space, without hand wobble: turns go to 15 degree steps.</summary>
        private Pose SettledPose()
        {
            Vector3 position = transform.localPosition;
            if (Mathf.Abs(position.y - startPosition.y) < 0.15f * PartScale) position.y = startPosition.y;
            float turned = PipeLabSnapMath.Yaw(transform.localRotation * Quaternion.Inverse(startRotation));
            return new Pose(position + owner.Renderer.ContentOrigin,
                Quaternion.AngleAxis(Mathf.Round(turned / 15f) * 15f, Vector3.up) * startRotation);
        }

        private PipeLabDrop PlanDrop()
        {
            if (owner.Client.CurrentProject == null) return null;
            Vector3? eye = null;
            Camera camera = CameraCache.Main;
            if (camera != null)
                eye = owner.Renderer.ContentRoot.InverseTransformPoint(camera.transform.position) + owner.Renderer.ContentOrigin;
            // Another hand may be holding a part, so that one is left alone.
            return PipeLabDropPlanner.Drop(owner.Client.CurrentProject, componentId, SettledPose(), eye,
                id => id != componentId && owner.Client.IsLocked(id));
        }

        private void UpdatePreview()
        {
            if (Time.unscaledTime < nextPreview) return;
            Pose pose = SettledPose();
            if ((pose.position - previewPose.position).sqrMagnitude < 0.0001f && Quaternion.Angle(pose.rotation, previewPose.rotation) < 1f) return;
            nextPreview = Time.unscaledTime + PreviewSeconds;
            previewPose = pose;
            PipeLabDrop drop = PlanDrop();
            if (drop != null) preview.Show(drop, componentId, owner.Renderer, owner.Renderer.ContentOrigin);
        }

        private void RestoreStart()
        {
            transform.localPosition = startPosition;
            transform.localRotation = startRotation;
        }

        /// <summary>Drops the part without sending anything.</summary>
        public void Cancel(bool restore)
        {
            if (state == State.Idle) return;
            End();
            if (manipulator != null) manipulator.ForceEndManipulation();
            if (restore) RestoreStart();
        }

        private void End()
        {
            preview.Clear();
            previewPose = default;
            state = State.Idle;
            hasSource = false;
            if (owner != null) owner.PartReleased(this);
        }

        private void OnDisable() { Cancel(true); }

        private void OnDestroy()
        {
            if (manipulator == null) return;
            manipulator.OnManipulationStarted.RemoveListener(OnGrabbed);
            manipulator.OnManipulationEnded.RemoveListener(OnReleased);
        }
    }
}
