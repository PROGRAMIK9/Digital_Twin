using NUnit.Framework;
using UnityEngine;

namespace PipeLab.Integration.Tests
{
    public sealed class PipeLabPlacementTests
    {
        [TestCase(0f, 40f, 40f)]
        [TestCase(89.9f, 40f, 40f)]   // looking at the feet
        [TestCase(-89.9f, 40f, 40f)]  // looking at the ceiling
        [TestCase(30f, -120f, -120f)]
        public void UprightKeepsTheHeading(float pitch, float yaw, float expected)
        {
            Pose pose = PipeLabPlacement.Upright(Vector3.one, Quaternion.Euler(pitch, yaw, 0f));
            Assert.Less(Quaternion.Angle(pose.rotation, Quaternion.Euler(0f, expected, 0f)), 1f);
            Assert.AreEqual(Vector3.one, pose.position);
        }

        [Test]
        public void CarryKeepsTheArrangementAroundTheUser()
        {
            var item = new GameObject("item").transform;
            try
            {
                var from = new Pose(new Vector3(1f, 1.6f, 0f), Quaternion.Euler(0f, 30f, 0f));
                var to = new Pose(new Vector3(-2f, 1.2f, 4f), Quaternion.Euler(0f, 200f, 0f));
                item.SetPositionAndRotation(from.position + from.rotation * new Vector3(0.3f, -0.1f, 0.8f), from.rotation * Quaternion.Euler(0f, 15f, 0f));
                PipeLabPlacement.Carry(item, from, to);
                Assert.Less(Vector3.Distance(item.position, to.position + to.rotation * new Vector3(0.3f, -0.1f, 0.8f)), 1e-4f);
                Assert.Less(Quaternion.Angle(item.rotation, to.rotation * Quaternion.Euler(0f, 15f, 0f)), 0.1f);
            }
            finally { Object.DestroyImmediate(item.gameObject); }
        }
    }
}
