using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Limits a grab to turning about the vertical axis, so parts and the table stay level.
    /// ExtraYaw lets a mouse user turn a held part from the keyboard.
    /// </summary>
    public sealed class PipeLabYawConstraint : TransformConstraint
    {
        public float ExtraYaw { get; set; }

        public override TransformFlags ConstraintType => TransformFlags.Rotate;

        public override void Initialize(MixedRealityTransform worldPose)
        {
            base.Initialize(worldPose);
            ExtraYaw = 0f;
        }

        public override void ApplyConstraint(ref MixedRealityTransform transform)
        {
            Quaternion start = worldPoseOnManipulationStart.Rotation;
            float yaw = PipeLabSnapMath.Yaw(transform.Rotation * Quaternion.Inverse(start)) + ExtraYaw;
            transform.Rotation = Quaternion.AngleAxis(yaw, Vector3.up) * start;
        }
    }
}
