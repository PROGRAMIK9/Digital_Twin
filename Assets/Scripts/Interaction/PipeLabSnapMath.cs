using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Pure port-alignment maths, matching the website's src/domain/placement.ts.
    /// Poses are in content space: local to the renderer's ContentRoot, before its own scale.
    /// </summary>
    public static class PipeLabSnapMath
    {
        /// <summary>A tap's outlet is a spout, so nothing can connect to it.</summary>
        public static bool IsConnectable(string type, string portId) => PipeLabJoints.IsConnectable(type, portId);

        /// <summary>Outward direction of a port in the part's local Unity space.</summary>
        public static Vector3 PortDirection(string type, PipeLabPortDto port) => PipeLabJoints.LocalDirection(type, port);

        /// <summary>Turns a part so that localDirection points along goal, without tipping horizontal parts.</summary>
        public static Quaternion Orient(Quaternion current, Vector3 localDirection, Vector3 goal)
        {
            Vector3 from = (current * localDirection).normalized;
            Vector3 to = goal.normalized;
            Quaternion turn = Mathf.Abs(from.y) < 1e-3f && Mathf.Abs(to.y) < 1e-3f
                ? Quaternion.AngleAxis(Vector3.SignedAngle(from, to, Vector3.up), Vector3.up)
                : FromTo(from, to);
            return turn * current;
        }

        /// <summary>Shortest turn between two unit vectors. Turns right round about the same axis as the website does.</summary>
        public static Quaternion FromTo(Vector3 from, Vector3 to)
        {
            if (Vector3.Dot(from, to) > -0.99999f) return Quaternion.FromToRotation(from, to);
            Vector3 axis = Mathf.Abs(from.x) > Mathf.Abs(from.z) ? new Vector3(-from.y, from.x, 0f) : new Vector3(0f, -from.z, from.y);
            return Quaternion.AngleAxis(180f, axis);
        }

        /// <summary>Pose that makes a part's port meet and face a target port.</summary>
        public static Pose Align(string type, Quaternion current, Vector3 portLocal, Vector3 portDirection,
            Vector3 targetPosition, Vector3 targetOutward, float partScale)
        {
            // Tanks stay upright; only their position follows the target.
            Quaternion rotation = type == "tank" ? current : Orient(current, portDirection, -targetOutward);
            return new Pose(targetPosition - rotation * portLocal * partScale, rotation);
        }

        /// <summary>Signed rotation about the vertical axis, in degrees.</summary>
        public static float Yaw(Quaternion q)
        {
            if (Mathf.Abs(q.y) < 1e-6f && Mathf.Abs(q.w) < 1e-6f) return 0f;
            return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(q.y, q.w) * Mathf.Rad2Deg);
        }
    }
}
