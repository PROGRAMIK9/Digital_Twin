using System.Collections.Generic;
using NUnit.Framework;
using PipeLab.Integration;
using UnityEngine;

namespace PipeLab.Tests
{
    /// <summary>The joint rule shared with the server and the website, and the snapping built on it.</summary>
    public sealed class PipeLabJointTests
    {
        private const float Quarter = Mathf.PI * 0.5f;

        [Test]
        public void StraightPairIsSealed()
        {
            Assert.IsTrue(PipeLabJoints.IsSealed(Pipe("a", 0f, 0f, 0f), "outlet", Pipe("b", 2f, 0f, 0f), "inlet"));
        }

        [Test]
        public void PairAtNinetyDegreesIsNotSealedEvenWhenThePortsTouch()
        {
            // The old starter network: the top of a rising pipe at the inlet of a horizontal valve.
            PipeLabComponentDto rising = Pipe("a", 0f, 1f, 0f, 0f, 0f, Quarter);
            PipeLabComponentDto valve = Part("b", "valve", new[] { 0.39f, 2f, 0f }, Port("inlet", -0.39f, 0f), Port("outlet", 0.39f, 0f));
            Assert.IsTrue(PipeLabJoints.TryGetPort(rising, "outlet", out Vector3 top, out Vector3 up));
            Assert.IsTrue(PipeLabJoints.TryGetPort(valve, "inlet", out Vector3 inlet, out _));
            Assert.Less(Vector3.Distance(top, inlet), 0.001f, "the test needs ports that touch");
            Assert.Greater(up.y, 0.999f);
            Assert.IsFalse(PipeLabJoints.IsSealed(rising, "outlet", valve, "inlet"));
        }

        [TestCase(0.19f, true)]
        [TestCase(0.3f, false)]
        public void GapDecidesWhetherAStraightPairIsSealed(float gap, bool expected)
        {
            Assert.AreEqual(expected, PipeLabJoints.IsSealed(Pipe("a", 0f, 0f, 0f), "outlet", Pipe("b", 2f + gap, 0f, 0f), "inlet"));
        }

        [Test]
        public void TankNozzleUnderARisingPipeIsSealedWhateverItsVectorSays()
        {
            PipeLabComponentDto rising = Pipe("a", 0.59f, 1.25f, 0f, 0f, 0f, Quarter);
            Assert.IsTrue(PipeLabJoints.IsSealed(Tank("t"), "inlet", rising, "inlet"));
            Assert.IsFalse(PipeLabJoints.IsSealed(Tank("t"), "inlet", rising, "outlet"));
        }

        [Test]
        public void MissingPartsAndPortsAreNotSealed()
        {
            Assert.IsFalse(PipeLabJoints.IsSealed(null, "outlet", Pipe("b", 2f, 0f, 0f), "inlet"));
            Assert.IsFalse(PipeLabJoints.IsSealed(Pipe("a", 0f, 0f, 0f), "nowhere", Pipe("b", 2f, 0f, 0f), "inlet"));
        }

        [Test]
        public void SealedPortsAreTakenAndUnsealedOnesAreFree()
        {
            var targets = new List<PipeLabSnapPort>();
            PipeLabComponentDto a = Pipe("a", 0f, 0f, 0f), b = Pipe("b", 2f, 0f, 0f), c = Pipe("c", 9f, 0f, 0f);
            PipeLabProjectSnapshot project = Project(new[] { a, b, c }, Joint("1", "a", "outlet", "b", "inlet"));
            PipeLabSnapPlanner.CollectTargets(project, "c", null, targets);
            Assert.AreEqual(2, targets.Count, "only the two outer ends are free");
            b.position = new[] { 2.5f, 0f, 0f };
            PipeLabSnapPlanner.CollectTargets(project, "c", null, targets);
            Assert.AreEqual(4, targets.Count, "a joint with a gap occupies nothing");
        }

        [Test]
        public void PartPulledAwayLosesItsJoint()
        {
            PipeLabComponentDto b = Pipe("b", 2f, 0f, 0f);
            PipeLabProjectSnapshot project = Project(new[] { Pipe("a", 0f, 0f, 0f), b }, Joint("1", "a", "outlet", "b", "inlet"));
            Settle(project, "b", 0, 0);
            b.position = new[] { 5f, 0f, 0f };
            Settle(project, "b", 1, 0);
        }

        [Test]
        public void PartDroppedIntoAGapJoinsBothEndsAndReplacesTheStaleJoint()
        {
            // a and c are still recorded as joined although a two-unit gap separates them.
            PipeLabProjectSnapshot project = Project(new[] { Pipe("a", 0f, 0f, 0f), Pipe("b", 2f, 0f, 0f), Pipe("c", 4f, 0f, 0f) },
                Joint("stale", "a", "outlet", "c", "inlet"));
            foreach (PipeLabConnectionDto joint in Settle(project, "b", 1, 2)) Assert.IsTrue(PipeLabJoints.IsSealed(project, joint));
        }

        [Test]
        public void FirstOfTwoPortsWithTheSameIdCounts()
        {
            PipeLabComponentDto twin = Part("b", "pipe", new[] { 2f, 0f, 0f }, Port("inlet", -1f, 0f), Port("inlet", 1f, 0f));
            Assert.IsTrue(PipeLabJoints.IsSealed(Pipe("a", 0f, 0f, 0f), "outlet", twin, "inlet"));
            Assert.IsFalse(PipeLabJoints.IsSealed(Pipe("a", 4f, 0f, 0f), "inlet", twin, "inlet"));
            var own = new List<PipeLabSnapPort>();
            PipeLabSnapPlanner.CollectOwnPorts(twin, own);
            Assert.AreEqual(1, own.Count);
            Assert.Less(own[0].position.x, 0f);
        }

        private static List<PipeLabConnectionDto> Settle(PipeLabProjectSnapshot project, string id, int removed, int added)
        {
            var remove = new List<PipeLabConnectionDto>();
            var add = new List<PipeLabConnectionDto>();
            PipeLabSnapPlanner.PlanJoints(project, id, null, remove, add);
            Assert.AreEqual(removed, remove.Count, "joints removed");
            Assert.AreEqual(added, add.Count, "joints added");
            return add;
        }

        private static PipeLabProjectSnapshot Project(PipeLabComponentDto[] parts, params PipeLabConnectionDto[] joints) =>
            new PipeLabProjectSnapshot { id = "test", components = parts, connections = joints };

        private static PipeLabConnectionDto Joint(string id, string from, string fromPort, string to, string toPort) =>
            new PipeLabConnectionDto { id = id, from_component = from, from_port = fromPort, to_component = to, to_port = toPort };

        private static PipeLabComponentDto Pipe(string id, float x, float y, float z, float rx = 0f, float ry = 0f, float rz = 0f)
        {
            PipeLabComponentDto pipe = Part(id, "pipe", new[] { x, y, z }, Port("inlet", -1f, 0f), Port("outlet", 1f, 0f));
            pipe.rotation = ry;
            pipe.rotation3 = new[] { rx, ry, rz };
            return pipe;
        }

        private static PipeLabComponentDto Tank(string id)
        {
            PipeLabPortDto nozzle = Port("inlet", 0.59f, 0f);
            nozzle.position[1] = 0.25f;
            return Part(id, "tank", new[] { 0f, 0f, 0f }, nozzle);
        }

        private static PipeLabComponentDto Part(string id, string type, float[] position, params PipeLabPortDto[] ports) =>
            new PipeLabComponentDto { id = id, type = type, name = id, position = position, ports = ports, open = true };

        private static PipeLabPortDto Port(string id, float x, float z) => new PipeLabPortDto
        {
            id = id, position = new[] { x, 0f, z }, vector = new[] { x == 0f ? 0f : Mathf.Sign(x), 0f, z == 0f ? 0f : Mathf.Sign(z) }
        };
    }
}
