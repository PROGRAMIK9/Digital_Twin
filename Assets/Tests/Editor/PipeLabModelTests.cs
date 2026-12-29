using System.Collections.Generic;
using NUnit.Framework;
using PipeLab.Integration;
using UnityEngine;

namespace PipeLab.Tests
{
    public sealed class PipeLabModelTests
    {
        private GameObject root;

        [SetUp] public void SetUp() { root = new GameObject("PipeLab model test"); }
        [TearDown] public void TearDown() { Object.DestroyImmediate(root); }

        [Test]
        public void TubeReachesBothEndsAndFacesOutwards()
        {
            Mesh mesh = PipeLabMeshes.Tube(new[] { Vector3.left, Vector3.right }, 0.2f, 0.15f, 16);
            AssertValid(mesh);
            Assert.AreEqual(-1f, mesh.bounds.min.x, 0.001f);
            Assert.AreEqual(1f, mesh.bounds.max.x, 0.001f);
            Assert.AreEqual(0.2f, mesh.bounds.max.y, 0.01f);
            Assert.Greater(SignedVolume(mesh), 0f, "triangles are inside out");
        }

        [Test]
        public void LatheAndRoundedBoxAreValid()
        {
            Mesh lathe = PipeLabMeshes.Lathe(new[] { new Vector2(0f, 0f), new Vector2(0.3f, 0f), new Vector2(0.3f, 0.5f), new Vector2(0f, 0.5f) }, 20);
            AssertValid(lathe);
            Assert.Greater(Mathf.Abs(SignedVolume(lathe)), 0.05f);
            Mesh box = PipeLabMeshes.RoundedBox(new Vector3(0.4f, 0.2f, 0.6f), 0.03f);
            AssertValid(box);
            Assert.Less(Vector3.Distance(new Vector3(0.4f, 0.2f, 0.6f), box.bounds.size), 0.005f);
            Assert.Greater(SignedVolume(box), 0f, "triangles are inside out");
        }

        [TestCase("pipe")]
        [TestCase("curved-pipe")]
        [TestCase("valve")]
        [TestCase("tap")]
        [TestCase("tank")]
        [TestCase("custom")]
        public void ModelMeetsItsPortsWithinBudget(string type)
        {
            PipeLabComponentDto part = Part(type);
            Build(part);

            var renderers = root.GetComponentsInChildren<Renderer>();
            Assert.IsNotEmpty(renderers);
            Assert.IsEmpty(root.GetComponentsInChildren<Collider>(), "builders must not add colliders");
            foreach (PipeLabPortDto port in part.ports)
                Assert.Less(DistanceToModel(PipeLabCoordinates.ToUnity(port.position)), 0.03f,
                    $"{type} has no geometry at port {port.id}");

            int triangles = 0;
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
                for (int i = 0; i < filter.sharedMesh.subMeshCount; i++) triangles += (int)(filter.sharedMesh.GetIndexCount(i) / 3);
            Assert.Less(triangles, 8000, $"{type} uses {triangles} triangles");
            foreach (Renderer renderer in renderers) Assert.IsNotNull(renderer.sharedMaterial, renderer.name);
        }

        [Test]
        public void SecondPartReusesMeshesAndMaterials()
        {
            foreach (string type in new[] { "pipe", "valve", "tank" })
            {
                Build(Part(type));
                var meshes = new HashSet<Mesh>();
                var materials = new HashSet<Material>();
                foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>()) meshes.Add(filter.sharedMesh);
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>()) materials.UnionWith(renderer.sharedMaterials);
                Object.DestroyImmediate(root);
                root = new GameObject("PipeLab model test");
                Build(Part(type));
                foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>())
                    Assert.IsTrue(meshes.Contains(filter.sharedMesh), type + " rebuilt mesh " + filter.name);
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                    foreach (Material material in renderer.sharedMaterials)
                        Assert.IsTrue(materials.Contains(material), type + " duplicated material " + material.name);
            }
        }

        [Test]
        public void MaterialsAreCachedAndUnknownNamesFallBackToPvc()
        {
            Assert.AreSame(PipeLabMaterials.Get("Brass"), PipeLabMaterials.Get("Brass"));
            Assert.AreSame(PipeLabMaterials.Get("PVC"), PipeLabMaterials.Get("no such material"));
            Assert.AreSame(PipeLabMaterials.Get("PVC"), PipeLabMaterials.Get(null));
        }

        private void Build(PipeLabComponentDto part)
        {
            if (part.type == "pipe" || part.type == "curved-pipe") PipeLabPipeModels.Build(root.transform, part);
            else
            {
                PipeLabFittingModels.Build(root.transform, part);
                PipeLabFittingModels.ApplyState(root.transform, part);
            }
        }

        // Port layouts copied from the website's src/domain/catalog.ts.
        private static PipeLabComponentDto Part(string type)
        {
            var part = new PipeLabComponentDto
            {
                id = "test", type = type, name = type, material = "PVC", position = new[] { 0f, 0f, 0f },
                diameter = 0.25f, length = 2f, max_pressure = 70f, open = true, opening = 1f, status = "normal"
            };
            switch (type)
            {
                case "curved-pipe": part.length = 1.2f; part.ports = new[] { Port("inlet", -0.62f, 0f), Port("outlet", 0f, -0.62f) }; break;
                case "tank": part.length = 1f; part.ports = new[] { Port("inlet", 0.59f, 1f) }; break;
                case "tap": part.length = 1f; part.ports = new[] { Port("inlet", -0.5f, 0f), Port("outlet", 0.34f, 0.23f) }; break;
                case "valve": part.length = 0.78f; part.ports = new[] { Port("inlet", -0.39f, 0f), Port("outlet", 0.39f, 0f) }; break;
                default: part.ports = new[] { Port("inlet", -1f, 0f), Port("outlet", 1f, 0f) }; break;
            }
            return part;
        }

        private static PipeLabPortDto Port(string id, float x, float z) => new PipeLabPortDto
        {
            id = id, direction = "bidirectional", diameter = 0.25f, position = new[] { x, 0f, z },
            vector = new[] { x == 0f ? 0f : Mathf.Sign(x), 0f, z == 0f ? 0f : Mathf.Sign(z) }
        };

        // Uses bounds only, so it works for procedural and imported models alike.
        private float DistanceToModel(Vector3 point)
        {
            float best = float.MaxValue;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                best = Mathf.Min(best, Mathf.Sqrt(renderer.bounds.SqrDistance(point)));
            return best;
        }

        private static void AssertValid(Mesh mesh)
        {
            Assert.IsNotNull(mesh);
            Assert.Greater(mesh.vertexCount, 0);
            Assert.AreEqual(mesh.vertexCount, mesh.normals.Length);
            foreach (Vector3 vertex in mesh.vertices)
                Assert.IsFalse(float.IsNaN(vertex.x + vertex.y + vertex.z) || float.IsInfinity(vertex.x + vertex.y + vertex.z));
            foreach (Vector3 normal in mesh.normals) Assert.AreEqual(1f, normal.magnitude, 0.01f);
        }

        // Positive when Unity's clockwise-front triangles face away from the inside of a closed mesh.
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
