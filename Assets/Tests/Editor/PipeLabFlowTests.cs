using System.Collections.Generic;
using NUnit.Framework;
using PipeLab.Integration;

namespace PipeLab.Tests
{
    /// <summary>How far water gets. The server decides the values; this decides where Unity draws water.</summary>
    public sealed class PipeLabFlowTests
    {
        [Test]
        public void WaterReachesEveryJoinedPart() => Assert.AreEqual("tank,a,b,c", Reached(Line()));

        [TestCase("pipe")]
        [TestCase("curved-pipe")]
        [TestCase("valve")]
        public void WaterStopsAtABurstPart(string type)
        {
            PipeLabProjectSnapshot project = Line();
            project.components[2].type = type;
            project.components[2].burst = true;
            Assert.AreEqual("tank,a,b", Reached(project));
            project.components[2].burst = false;
            Assert.AreEqual("tank,a,b,c", Reached(project), "mended");
        }

        [Test]
        public void OnlyPipesElbowsAndValvesCanBurst()
        {
            PipeLabProjectSnapshot project = Line();
            project.components[2].type = "custom";
            project.components[2].burst = true;
            Assert.AreEqual("tank,a,b,c", Reached(project));
        }

        [Test]
        public void WaterStopsAtAClosedValveAndAnOpenJoint()
        {
            PipeLabProjectSnapshot project = Line();
            project.components[1].type = "valve";
            project.components[1].open = false;
            Assert.AreEqual("tank,a", Reached(project));
            project.components[1].open = true;
            Assert.AreEqual("tank,a,b", Reached(project, "b-c"));
        }

        private static string Reached(PipeLabProjectSnapshot project, string openJoint = null)
        {
            Dictionary<string, int> levels = PipeLabFlowGraph.Levels(project, joint => joint.id != openJoint);
            var reached = new List<string>();
            foreach (PipeLabComponentDto part in project.components)
                if (levels.TryGetValue(part.id, out int level))
                {
                    Assert.AreEqual(reached.Count, level, "each part is one joint further");
                    reached.Add(part.id);
                }
            return string.Join(",", reached);
        }

        private static PipeLabProjectSnapshot Line() => new PipeLabProjectSnapshot
        {
            id = "test", components = new[] { Part("tank", "tank"), Part("a", "pipe"), Part("b", "pipe"), Part("c", "pipe") },
            connections = new[] { Joint("tank", "a"), Joint("b", "a"), Joint("b", "c") }
        };

        private static PipeLabComponentDto Part(string id, string type) =>
            new PipeLabComponentDto { id = id, type = type, position = new[] { 0f, 0f, 0f }, open = true };

        private static PipeLabConnectionDto Joint(string from, string to) =>
            new PipeLabConnectionDto { id = from + "-" + to, from_component = from, from_port = "outlet", to_component = to, to_port = "inlet" };
    }
}
