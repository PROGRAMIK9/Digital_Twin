using NUnit.Framework;
using PipeLab.Integration;
using UnityEngine;

// Lives in an Editor folder without an asmdef on purpose: the game scripts have no asmdef either,
// and an asmdef assembly cannot reference the predefined Assembly-CSharp.
namespace PipeLab.Tests
{
    public sealed class PipeLabCoordinatesTests
    {
        private const float Tolerance = 0.0005f;

        [Test]
        public void PositionNegatesOnlyZAndRoundTrips()
        {
            float[] website = { 1.5f, -0.2f, 3f };
            Vector3 unity = PipeLabCoordinates.ToUnity(website);
            AssertClose(new Vector3(1.5f, -0.2f, -3f), unity);
            CollectionAssert.AreEqual(website, PipeLabCoordinates.ToProject(unity));
        }

        [Test]
        public void MissingPositionIsZero()
        {
            Assert.AreEqual(Vector3.zero, PipeLabCoordinates.ToUnity(null));
            Assert.AreEqual(Vector3.zero, PipeLabCoordinates.ToUnity(new[] { 1f, 2f }));
        }

        [Test]
        public void WebsiteYawTurnsTheOtherWayInUnity()
        {
            // three.js: +90 degrees about Y takes +X to website -Z, which is Unity +Z.
            Quaternion rotation = PipeLabCoordinates.ToUnityRotation(Mathf.PI / 2f, null);
            AssertClose(Vector3.forward, rotation * Vector3.right);
            Assert.AreEqual(270f, rotation.eulerAngles.y, 0.01f);
        }

        // Columns of Rx * Ry * Rz in website space, calculated outside Unity with plain matrices.
        [TestCase(0.3f, -0.7f, 1.1f, 0.346929f, 0.765048f, 0.542533f, -0.681633f, 0.603004f, -0.414442f, -0.644218f, -0.226026f, 0.730682f)]
        [TestCase(-1.2f, 0.4f, -2.5f, -0.737902f, 0.073917f, 0.670848f, 0.551229f, -0.507518f, 0.662248f, 0.389418f, 0.858465f, 0.333754f)]
        public void Rotation3UsesThreeJsXyzOrder(float x, float y, float z,
            float ax, float ay, float az, float bx, float by, float bz, float cx, float cy, float cz)
        {
            Quaternion rotation = PipeLabCoordinates.ToUnityRotation(99f, new[] { x, y, z });
            AssertClose(Flip(ax, ay, az), rotation * Flip(1f, 0f, 0f));
            AssertClose(Flip(bx, by, bz), rotation * Flip(0f, 1f, 0f));
            AssertClose(Flip(cx, cy, cz), rotation * Flip(0f, 0f, 1f));
        }

        [Test]
        public void RotationRoundTripsIncludingGimbalLock()
        {
            float[] angles = { -3f, -Mathf.PI / 2f, -0.8f, 0f, 0.4f, Mathf.PI / 2f, 2.6f };
            foreach (float x in angles)
                foreach (float y in angles)
                    foreach (float z in angles)
                    {
                        Quaternion before = PipeLabCoordinates.ToUnityRotation(0f, new[] { x, y, z });
                        PipeLabCoordinates.ToProjectRotation(before, out float yaw, out float[] euler);
                        Quaternion after = PipeLabCoordinates.ToUnityRotation(yaw, euler);
                        Assert.Less(Quaternion.Angle(before, after), 0.3f, $"({x}, {y}, {z})");
                    }
        }

        [Test]
        public void YawOnlyRotationsStayYawOnlyPastNinetyDegrees()
        {
            for (int degrees = -175; degrees <= 175; degrees += 25)
            {
                float expected = degrees * Mathf.Deg2Rad;
                PipeLabCoordinates.ToProjectRotation(PipeLabCoordinates.ToUnityRotation(expected, null),
                    out float yaw, out float[] euler);
                Assert.AreEqual(expected, yaw, Tolerance);
                Assert.AreEqual(0f, euler[0]);
                Assert.AreEqual(expected, euler[1], Tolerance);
                Assert.AreEqual(0f, euler[2]);
            }
        }

        [Test]
        public void ConnectedPortsMeetAfterConversion()
        {
            // Pipe at the origin; elbow yawed 90 degrees so its (0, 0, -0.62) outlet meets the pipe's (1, 0, 0) port.
            // Website: Ry(90) * (0, 0, -0.62) = (-0.62, 0, 0), so the elbow sits at x = 1.62.
            Vector3 pipePort = PipeLabCoordinates.ToUnity(new[] { 1f, 0f, 0f });
            Vector3 elbowPort = PipeLabCoordinates.ToUnity(new[] { 1.62f, 0f, 0f }) +
                PipeLabCoordinates.ToUnityRotation(Mathf.PI / 2f, null) * PipeLabCoordinates.ToUnity(new[] { 0f, 0f, -0.62f });
            AssertClose(pipePort, elbowPort);
        }

        private static Vector3 Flip(float x, float y, float z) => new Vector3(x, y, -z);

        private static void AssertClose(Vector3 expected, Vector3 actual)
        {
            Assert.Less(Vector3.Distance(expected, actual), Tolerance, $"expected {expected:F5}, got {actual:F5}");
        }
    }
}
