using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// The only place that converts between website (three.js) and Unity coordinates.
    /// three.js is right-handed and Unity is left-handed, so Z is negated. Website
    /// rotations are radians, applied in three.js "XYZ" order (Rx * Ry * Rz).
    /// </summary>
    public static class PipeLabCoordinates
    {
        /// <summary>Website position, offset or direction to Unity (unscaled).</summary>
        public static Vector3 ToUnity(float[] project)
        {
            return project != null && project.Length >= 3
                ? new Vector3(project[0], project[1], -project[2]) : Vector3.zero;
        }

        /// <summary>Unity position, offset or direction (unscaled) to website.</summary>
        public static float[] ToProject(Vector3 unity)
        {
            return new[] { unity.x, unity.y, unity.z == 0f ? 0f : -unity.z };
        }

        /// <summary>Uses rotation3 when it is present, otherwise yaw only, like the website.</summary>
        public static Quaternion ToUnityRotation(float rotation, float[] rotation3)
        {
            bool full = rotation3 != null && rotation3.Length >= 3;
            float x = full ? rotation3[0] : 0f;
            float y = full ? rotation3[1] : rotation;
            float z = full ? rotation3[2] : 0f;
            Quaternion three = new Quaternion(Mathf.Sin(x * 0.5f), 0f, 0f, Mathf.Cos(x * 0.5f)) *
                               new Quaternion(0f, Mathf.Sin(y * 0.5f), 0f, Mathf.Cos(y * 0.5f)) *
                               new Quaternion(0f, 0f, Mathf.Sin(z * 0.5f), Mathf.Cos(z * 0.5f));
            return Mirror(three);
        }

        /// <summary>Unity rotation to website yaw plus three.js XYZ Euler angles, in radians.</summary>
        public static void ToProjectRotation(Quaternion unity, out float rotation, out float[] rotation3)
        {
            Quaternion q = Mirror(unity.normalized);
            if (Mathf.Abs(q.x) < 0.0005f && Mathf.Abs(q.z) < 0.0005f)
            {
                rotation = Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(q.y, q.w) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
                rotation3 = new[] { 0f, rotation, 0f };
                return;
            }

            float m11 = 1f - 2f * (q.y * q.y + q.z * q.z);
            float m12 = 2f * (q.x * q.y - q.z * q.w);
            float m13 = Mathf.Clamp(2f * (q.x * q.z + q.y * q.w), -1f, 1f);
            float m22 = 1f - 2f * (q.x * q.x + q.z * q.z);
            float m23 = 2f * (q.y * q.z - q.x * q.w);
            float m32 = 2f * (q.y * q.z + q.x * q.w);
            float m33 = 1f - 2f * (q.x * q.x + q.y * q.y);
            float y = Mathf.Asin(m13);
            bool gimbal = Mathf.Abs(m13) > 0.99999f;
            float x = gimbal ? Mathf.Atan2(m32, m22) : Mathf.Atan2(-m23, m33);
            float z = gimbal ? 0f : Mathf.Atan2(-m12, m11);
            rotation = y;
            rotation3 = new[] { x, y, z };
        }

        // Reflecting Z flips the X and Y parts of a rotation. The operation is its own inverse.
        private static Quaternion Mirror(Quaternion q) => new Quaternion(-q.x, -q.y, q.z, q.w);
    }
}
