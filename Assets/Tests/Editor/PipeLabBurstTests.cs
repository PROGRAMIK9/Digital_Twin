using System.Collections.Generic;
using NUnit.Framework;
using PipeLab.Integration;
using UnityEngine;

namespace PipeLab.Tests
{
    public sealed class PipeLabBurstTests
    {
        private GameObject root;

        [SetUp] public void SetUp() { root = new GameObject("PipeLab burst test"); }
        [TearDown] public void TearDown() { Object.DestroyImmediate(root); }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(5)]
        public void TornPipeIsClosedAndNotInsideOut(int seed)
        {
            PipeLabBurstModels.TornTube(new[] { Vector3.left, Vector3.right }, 0.25f, Vector3.up, seed, out Mesh outside, out Mesh inside);
            AssertValid(outside);
            AssertValid(inside);
            // Outside and inside enclose the wall itself: about the volume of a whole tube of 2 units.
            float whole = Mathf.PI * (0.125f * 0.125f - 0.096f * 0.096f) * 2f;
            float volume = SignedVolume(outside) + SignedVolume(inside);
            Assert.Greater(volume, whole * 0.8f);
            Assert.Less(volume, whole * 1.15f);
            Assert.AreEqual(-1f, outside.bounds.min.x, 0.001f);
            Assert.AreEqual(1f, outside.bounds.max.x, 0.001f);
            // Lips reach out on the open side only.
            Assert.Greater(outside.bounds.max.y, 0.14f);
            Assert.Less(outside.bounds.min.y, -0.12f);
            Assert.Greater(outside.bounds.min.y, -0.15f);
            // Beyond the split it is still an ordinary pipe.
            AssertFaces(outside, 1f);
            AssertFaces(inside, -1f);
        }

        [TestCase("pipe")]
        [TestCase("curved-pipe")]
        [TestCase("valve")]
        public void BurstModelMeetsItsPortsAndReusesItsMeshes(string type)
        {
            PipeLabComponentDto part = Part(type);
            HashSet<Mesh> first = Build(part);
            foreach (PipeLabPortDto port in part.ports)
            {
                float best = float.MaxValue;
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                    best = Mathf.Min(best, Mathf.Sqrt(renderer.bounds.SqrDistance(PipeLabCoordinates.ToUnity(port.position))));
                Assert.Less(best, 0.03f, $"{type} has no geometry at port {port.id}");
            }
            Object.DestroyImmediate(root);
            root = new GameObject("PipeLab burst test");
            Assert.IsTrue(first.SetEquals(Build(part)), "bursting again must not create new meshes");
        }

        // Turned as on the website; the split has to be on the side that faces up and to the front.
        [TestCase("pipe", 0f, 0f, 0f, 0.78f, 0.62f)]
        [TestCase("pipe", 0f, 90f, 0f, -0.78f, 0.62f)]
        [TestCase("pipe", 180f, 0f, 0f, -0.78f, -0.62f)]
        [TestCase("curved-pipe", 0f, 0f, 0.44f, 0.78f, 0.44f)]
        [TestCase("curved-pipe", 180f, 0f, 0.44f, -0.78f, 0.44f)]
        [TestCase("valve", 180f, 0f, 0.15f, 1f, 0.2f)]
        public void OpeningIsWhereTheWebsiteHasIt(string type, float turnX, float turnZ, float dx, float dy, float dz)
        {
            PipeLabComponentDto part = Part(type);
            part.rotation3 = new[] { turnX * Mathf.Deg2Rad, 0f, turnZ * Mathf.Deg2Rad };
            PipeLabBurstModels.Opening(part, out Vector3 point, out Vector3 direction, out Vector3 along);
            Vector3 expected = PipeLabCoordinates.ToUnity(new[] { dx, dy, dz }).normalized;
            Assert.Less(Vector3.Distance(expected, direction), 0.01f);
            Vector3 start = type == "valve" ? new Vector3(0f, 0.3f, 0f)
                : (type == "pipe" ? Vector3.zero : new Vector3(-0.151f, 0f, 0.151f)) + expected * 0.11f;
            Assert.Less(Vector3.Distance(start, point), 0.003f);
            Assert.AreEqual(1f, along.magnitude, 0.001f);
        }

        [Test]
        public void ChipsAreSmallAndSolid()
        {
            for (int i = 0; i < PipeLabBurstModels.ChipVariants; i++)
            {
                Mesh chip = PipeLabBurstModels.Chip(i);
                AssertValid(chip);
                Assert.Greater(SignedVolume(chip), 0f, "triangles are inside out");
                Assert.Less(chip.bounds.size.magnitude, 0.25f);
                Assert.Less(chip.triangles.Length / 3, 100);
            }
        }

        private HashSet<Mesh> Build(PipeLabComponentDto part)
        {
            if (part.type == "valve") PipeLabFittingModels.Build(root.transform, part);
            else PipeLabPipeModels.Build(root.transform, part);
            var meshes = new HashSet<Mesh>();
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>()) meshes.Add(filter.sharedMesh);
            Assert.IsNotEmpty(meshes);
            return meshes;
        }

        private static PipeLabComponentDto Part(string type)
        {
            PipeLabPortDto[] ports = type == "curved-pipe" ? new[] { Port("inlet", -0.62f, 0f), Port("outlet", 0f, -0.62f) }
                : type == "valve" ? new[] { Port("inlet", -0.39f, 0f), Port("outlet", 0.39f, 0f) }
                : new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) };
            return new PipeLabComponentDto
            {
                id = "test", type = type, name = type, material = "PVC", position = new[] { 0f, 0f, 0f }, diameter = 0.25f, length = 2f,
                max_pressure = 70f, open = true, opening = 1f, ports = ports, status = "failed", burst = true
            };
        }

        private static PipeLabPortDto Port(string id, float x, float z) => new PipeLabPortDto
        {
            id = id, position = new[] { x, 0f, z }, vector = new[] { x == 0f ? 0f : Mathf.Sign(x), 0f, z == 0f ? 0f : Mathf.Sign(z) }
        };

        private static void AssertValid(Mesh mesh)
        {
            Assert.Greater(mesh.vertexCount, 0);
            foreach (Vector3 vertex in mesh.vertices)
                Assert.IsFalse(float.IsNaN(vertex.x + vertex.y + vertex.z) || float.IsInfinity(vertex.x + vertex.y + vertex.z));
            foreach (Vector3 normal in mesh.normals) Assert.AreEqual(1f, normal.magnitude, 0.01f);
            int[] triangles = mesh.triangles;
            Assert.Greater(triangles.Length, 0);
            Assert.AreEqual(0, triangles.Length % 3);
            foreach (int index in triangles) Assert.IsTrue(index >= 0 && index < mesh.vertexCount);
        }

        // Triangles outside the split, except those at the very ends, must look away from the axis (or towards it).
        private static void AssertFaces(Mesh mesh, float side)
        {
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                Vector3 centre = (a + b + c) / 3f, normal = Vector3.Cross(b - a, c - a).normalized;
                if (Mathf.Abs(centre.x) < 0.43f || Mathf.Abs(centre.x) > 0.999f) continue;
                Assert.Greater(Vector3.Dot(normal, new Vector3(0f, centre.y, centre.z).normalized) * side, 0.9f);
            }
        }

        private static float SignedVolume(Mesh mesh)
        {
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            float volume = 0f;
            for (int i = 0; i < triangles.Length; i += 3)
                volume += Vector3.Dot(vertices[triangles[i]], Vector3.Cross(vertices[triangles[i + 1]], vertices[triangles[i + 2]])) / 6f;
            return volume;
        }
    }
}
