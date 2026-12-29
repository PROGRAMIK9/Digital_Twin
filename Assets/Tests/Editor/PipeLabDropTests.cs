using System;
using System.Collections.Generic;
using NUnit.Framework;
using PipeLab.Integration;
using UnityEngine;

namespace PipeLab.Tests
{
    /// <summary>The website's snapping cases, on the same networks, in website coordinates.</summary>
    public sealed class PipeLabDropTests
    {
        private const float Quarter = Mathf.PI * 0.5f;

        [Test]
        public void CornerInTheOldStarterGetsOneElbowAndTheRestFollows()
        {
            PipeLabDrop drop = PipeLabDropPlanner.InsertElbows(Starter());
            Expect(drop, 4, 4, 1);
            Assert.AreEqual("valve,out,tap", string.Join(",", drop.moved.ConvertAll(part => part.Id)));
            Assert.AreEqual(0, PipeLabDropPlanner.InsertElbows(Saved(drop)).elbows.Count, "a second pass changes nothing");
        }

        [Test]
        public void TankDroppedNearItsPipeJoinsAndNothingElseMoves()
        {
            PipeLabDrop drop = Move(Saved(PipeLabDropPlanner.InsertElbows(Starter())), "tank", -3.6f, 1.1f, 0.5f);
            Expect(drop, 5, 5, 0);
            foreach (PipeLabPlacedPart part in drop.moved) Assert.AreEqual("tank", part.Id);
        }

        [Test]
        public void NudgingThePartAtABareCornerAddsTheElbow() => Expect(Move(Starter(), "valve", -2.9f, 3.35f, 0.3f), 4, 4, 1);

        [Test]
        public void LevelPipeOnAnUprightOneKeepsLyingLevel()
        {
            PipeLabProjectSnapshot project = Project(new[] { Part("up", "pipe", 0f, 1.2f, 0f, Quarter), Part("side", "pipe", 5f, 3f, 5f) });
            PipeLabDrop drop = Move(project, "side", 1.3f, 2.4f, 0.2f);
            Expect(drop, 2, 2, 1);
            Assert.Less(Mathf.Abs((drop.Find("side").rotation * Vector3.right).y), 0.001f);
            drop = Move(project, "side", 4f, 2.4f, 3f);
            Assert.IsFalse(drop.snapped);
            Assert.AreEqual(0, drop.added.Count);
            Assert.AreEqual(1, drop.moved.Count);
        }

        [Test]
        public void EndThatOnlyLooksCloseFromTheCameraCounts()
        {
            PipeLabProjectSnapshot project = Project(new[] { Part("a", "pipe", 0f, 1f, 0f), Part("b", "pipe", 9f, 9f, 9f) });
            PipeLabDrop drop = Move(project, "b", 2f, 1.4f, 2f, PipeLabCoordinates.ToUnity(new[] { 1f, 3f, 10f }));
            Expect(drop, 1, 1, 0);
            Assert.Less(Vector3.Distance(drop.Find("b").position, new Vector3(2f, 1f, 0f)), 0.0001f);
            Assert.IsFalse(Move(project, "b", 2f, 1.4f, 2f).snapped, "without the camera it is too far");
        }

        [TestCase("valve")]
        [TestCase("out")]
        [TestCase("rise")]
        [TestCase("tap")]
        public void NudgingAPartKeepsEveryJoint(string id) => Expect(Nudge(Full(), id, 0.3f, 0.3f), 5, 5, 0);

        [Test]
        public void PullingPartsAwayOpensTheirJoints()
        {
            PipeLabDrop drop = Nudge(Full(), "tap", 2f, 2f);
            Expect(drop, 4, 4, 0);
            Assert.AreEqual(1, drop.moved.Count);
            drop = Nudge(Full(), "valve", 0f, 4f);
            Assert.AreEqual(3, drop.connections.Count);
            Assert.AreEqual(2, drop.removed.Count);
            Assert.AreEqual(1, drop.moved.Count);
        }

        [Test]
        public void TankUnderALevelPipeGetsAnElbowAndStaysUpright()
        {
            PipeLabProjectSnapshot project = Project(new[] { Part("p", "pipe", 0f, 2.5f, 0f), Part("t", "tank", 5f, 1.1f, 5f) });
            PipeLabDrop drop = Move(project, "t", -1.6f, 2.1f, 0.1f);
            Expect(drop, 2, 2, 1);
            Assert.Greater((drop.Find("t").rotation * Vector3.up).y, 0.99999f);
        }

        [TestCase(0f)]
        [TestCase(1.2f)]
        [TestCase(-1f)]
        public void DraggedElbowTurnsToFitInsteadOfGettingAnother(float yaw)
        {
            PipeLabComponentDto elbow = Part("b", "curved-pipe", 1.8f, 0.2f, 0.3f);
            elbow.rotation = yaw;
            elbow.rotation3 = new[] { 0f, yaw, 0f };
            Expect(Move(Project(new[] { Part("a", "pipe", 0f, 0f, 0f), elbow }), "b", 1.8f, 0.2f, 0.3f), 1, 1, 0);
        }

        [Test]
        public void TapSpoutsAndPartsInAnotherHandAreNotTargets()
        {
            PipeLabProjectSnapshot project = Project(new[] { Part("a", "tap", 0f, 0f, 0f), Part("b", "pipe", 9f, 0f, 0f) });
            Assert.IsFalse(Move(project, "b", 1.9f, 0f, 0.23f).snapped);
            project = Project(new[] { Part("a", "pipe", 0f, 0f, 0f), Part("b", "pipe", 9f, 0f, 0f) });
            Assert.IsTrue(Move(project, "b", 2.3f, 0f, 0f).snapped);
            Assert.IsFalse(Move(project, "b", 2.3f, 0f, 0f, null, id => id == "a").snapped);
        }

        [Test]
        public void PlanningLeavesTheProjectAloneAndListsOpenEnds()
        {
            PipeLabProjectSnapshot project = Project(new[] { Part("a", "pipe", 0f, 0f, 0f), Part("b", "pipe", 9f, 0f, 0f) });
            PipeLabDrop drop = Move(project, "b", 2.3f, 0f, 0f);
            Assert.AreEqual(9f, project.components[1].position[0]);
            Assert.AreEqual(0, project.connections.Length);
            var ends = new List<Vector3>();
            PipeLabDropPlanner.CollectOpenEnds(drop, null, ends);
            Assert.AreEqual(2, ends.Count);
        }

        private static void Expect(PipeLabDrop drop, int joined, int connections, int elbows)
        {
            Assert.AreEqual(elbows, drop.elbows.Count, "elbows");
            Assert.AreEqual(connections, drop.connections.Count, "connections");
            Assert.AreEqual(joined, drop.connections.FindAll(edge => PipeLabDropPlanner.IsSealed(drop.parts, edge)).Count, "sealed");
            // What is saved must be sealed too, after the round trip through website angles.
            PipeLabProjectSnapshot saved = Saved(drop);
            Assert.AreEqual(joined, Array.FindAll(saved.connections, edge => PipeLabJoints.IsSealed(saved, edge)).Length, "sealed once saved");
        }

        private static PipeLabProjectSnapshot Full() =>
            Saved(Move(Saved(PipeLabDropPlanner.InsertElbows(Starter())), "tank", -3.6f, 1.1f, 0.5f));

        private static PipeLabDrop Nudge(PipeLabProjectSnapshot project, string id, float x, float z)
        {
            float[] at = PipeLabJoints.Find(project, id).position;
            return Move(project, id, at[0] + x, at[1], at[2] + z);
        }

        private static PipeLabDrop Move(PipeLabProjectSnapshot project, string id, float x, float y, float z, Vector3? eye = null,
            Func<string, bool> unavailable = null)
        {
            PipeLabComponentDto part = PipeLabJoints.Find(project, id);
            var pose = new Pose(PipeLabCoordinates.ToUnity(new[] { x, y, z }), PipeLabCoordinates.ToUnityRotation(part.rotation, part.rotation3));
            return PipeLabDropPlanner.Drop(project, id, pose, eye, unavailable);
        }

        private static PipeLabProjectSnapshot Saved(PipeLabDrop drop)
        {
            PipeLabComponentDto[] parts = drop.parts.ConvertAll(part =>
            {
                PipeLabCoordinates.ToProjectRotation(part.rotation, out float rotation, out float[] rotation3);
                return new PipeLabComponentDto
                {
                    id = part.Id, type = part.dto.type, ports = part.dto.ports, open = true,
                    position = PipeLabCoordinates.ToProject(part.position), rotation = rotation, rotation3 = rotation3
                };
            }).ToArray();
            return new PipeLabProjectSnapshot { id = "test", components = parts, connections = drop.connections.ToArray() };
        }

        private static PipeLabProjectSnapshot Starter() => Project(new[]
            {
                Part("tank", "tank", -4.43f, 1.1f, 1.967f), Part("rise", "pipe", -3.41f, 2.35f, 0f, Quarter),
                Part("valve", "valve", -3.02f, 3.35f, 0f), Part("out", "pipe", -1.63f, 3.35f, 0f), Part("tap", "tap", -0.13f, 3.35f, 0f)
            }, Joint("1", "rise", "valve"), Joint("2", "valve", "out"), Joint("3", "out", "tap"));

        private static PipeLabProjectSnapshot Project(PipeLabComponentDto[] parts, params PipeLabConnectionDto[] joints) =>
            new PipeLabProjectSnapshot { id = "test", components = parts, connections = joints };

        private static PipeLabConnectionDto Joint(string id, string from, string to) =>
            new PipeLabConnectionDto { id = id, from_component = from, from_port = "outlet", to_component = to, to_port = "inlet" };

        private static PipeLabComponentDto Part(string id, string type, float x, float y, float z, float rz = 0f)
        {
            PipeLabPortDto[] ports;
            switch (type)
            {
                case "curved-pipe": ports = PipeLabDropPlanner.ElbowPorts(); break;
                case "tank": ports = new[] { Port("inlet", 0.59f, 0.25f, 0f) }; break;
                case "tap": ports = new[] { Port("inlet", -0.5f, 0f, 0f), Port("outlet", 0.34f, 0f, 0.23f) }; break;
                case "valve": ports = new[] { Port("inlet", -0.39f, 0f, 0f), Port("outlet", 0.39f, 0f, 0f) }; break;
                default: ports = new[] { Port("inlet", -1f, 0f, 0f), Port("outlet", 1f, 0f, 0f) }; break;
            }
            return new PipeLabComponentDto { id = id, type = type, position = new[] { x, y, z }, rotation3 = new[] { 0f, 0f, rz }, ports = ports, open = true };
        }

        private static PipeLabPortDto Port(string id, float x, float y, float z) => new PipeLabPortDto
        {
            id = id, position = new[] { x, y, z }, vector = new[] { x == 0f ? 0f : Mathf.Sign(x), 0f, z == 0f ? 0f : Mathf.Sign(z) }
        };
    }
}
