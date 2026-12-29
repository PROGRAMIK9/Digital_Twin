using System.Collections.Generic;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Shows what letting go would do: see-through copies of the parts where they will land, any elbow that will be
    /// added, the end that is being joined, and every end that is still open. Nothing here changes the project.
    /// </summary>
    public sealed class PipeLabSnapPreview
    {
        private readonly Dictionary<string, GameObject> ghosts = new Dictionary<string, GameObject>();
        private readonly HashSet<string> shown = new HashSet<string>();
        private readonly List<GameObject> elbows = new List<GameObject>();
        private readonly List<GameObject> ends = new List<GameObject>();
        private readonly List<Vector3> openEnds = new List<Vector3>();
        private GameObject marker;

        /// <param name="origin">Project point the content root stands on; poses in the drop are project positions.</param>
        public void Show(PipeLabDrop drop, string heldId, PipeLabProjectRenderer renderer, Vector3 origin)
        {
            Transform root = renderer.ContentRoot;
            shown.Clear();
            // Without a snap the held part lands where it is already seen.
            if (drop.snapped) ShowGhost(drop.Find(heldId), renderer, root, origin);
            foreach (PipeLabPlacedPart part in drop.moved)
                if (part.Id != heldId) ShowGhost(part, renderer, root, origin);
            foreach (KeyValuePair<string, GameObject> ghost in ghosts)
                if (!shown.Contains(ghost.Key)) SetActive(ghost.Value, false);

            for (int i = 0; i < drop.elbows.Count; i++)
            {
                if (i == elbows.Count)
                {
                    var elbow = new GameObject("PipeLab elbow preview");
                    elbow.transform.SetParent(root, false);
                    PipeLabPipeModels.Build(elbow.transform, drop.elbows[i].dto);
                    // A preview must never take the pointer away from the held part.
                    foreach (Collider collider in elbow.GetComponentsInChildren<Collider>(true)) { collider.enabled = false; Object.Destroy(collider); }
                    elbows.Add(elbow);
                }
                Place(elbows[i], drop.elbows[i], origin);
            }
            for (int i = drop.elbows.Count; i < elbows.Count; i++) SetActive(elbows[i], false);

            if (drop.snapped)
            {
                if (marker == null) marker = CreateMarker("PipeLab snap port", root, "Selected", 0.34f);
                marker.transform.localPosition = drop.target - origin;
            }
            SetActive(marker, drop.snapped);

            // The held part's own ends move with the hand, so they are only marked once its place is known.
            PipeLabDropPlanner.CollectOpenEnds(drop, drop.snapped ? null : heldId, openEnds);
            for (int i = 0; i < openEnds.Count; i++)
            {
                if (i == ends.Count) ends.Add(CreateMarker("PipeLab open end", root, "Flow", 0.3f));
                ends[i].transform.localPosition = openEnds[i] - origin;
                SetActive(ends[i], true);
            }
            for (int i = openEnds.Count; i < ends.Count; i++) SetActive(ends[i], false);
        }

        public void Clear()
        {
            foreach (GameObject ghost in ghosts.Values) Destroy(ghost);
            foreach (GameObject elbow in elbows) Destroy(elbow);
            foreach (GameObject end in ends) Destroy(end);
            Destroy(marker);
            ghosts.Clear();
            elbows.Clear();
            ends.Clear();
            marker = null;
        }

        private void ShowGhost(PipeLabPlacedPart part, PipeLabProjectRenderer renderer, Transform root, Vector3 origin)
        {
            if (part == null) return;
            if (!ghosts.TryGetValue(part.Id, out GameObject ghost) || ghost == null)
            {
                if (!renderer.TryGetView(part.Id, out GameObject view)) return;
                ghosts[part.Id] = ghost = BuildGhost(view.transform, root);
            }
            shown.Add(part.Id);
            Place(ghost, part, origin);
        }

        private static void Place(GameObject item, PipeLabPlacedPart part, Vector3 origin)
        {
            item.transform.localPosition = part.position - origin;
            item.transform.localRotation = part.rotation;
            SetActive(item, true);
        }

        private static void SetActive(GameObject item, bool active)
        {
            if (item != null && item.activeSelf != active) item.SetActive(active);
        }

        private static void Destroy(GameObject item)
        {
            if (item != null) Object.Destroy(item);
        }

        private static GameObject BuildGhost(Transform source, Transform contentRoot)
        {
            Material glass = PipeLabMaterials.Get("Glass");
            var ghost = new GameObject("PipeLab snap preview");
            ghost.transform.SetParent(contentRoot, false);
            ghost.transform.localScale = source.localScale;

            var filters = new List<MeshFilter>();
            source.GetComponentsInChildren(false, filters);
            foreach (MeshFilter filter in filters)
            {
                var original = filter.GetComponent<MeshRenderer>();
                if (filter.sharedMesh == null || original == null || !original.enabled) continue;
                var copy = new GameObject(filter.name);
                copy.transform.SetParent(ghost.transform, false);
                copy.transform.localPosition = source.InverseTransformPoint(filter.transform.position);
                copy.transform.localRotation = Quaternion.Inverse(source.rotation) * filter.transform.rotation;
                Vector3 scale = filter.transform.lossyScale;
                Vector3 parent = source.lossyScale;
                copy.transform.localScale = new Vector3(Ratio(scale.x, parent.x), Ratio(scale.y, parent.y), Ratio(scale.z, parent.z));
                copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                var renderer = copy.AddComponent<MeshRenderer>();
                var materials = new Material[Mathf.Max(1, filter.sharedMesh.subMeshCount)];
                for (int i = 0; i < materials.Length; i++) materials[i] = glass;
                renderer.sharedMaterials = materials;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return ghost;
        }

        private static GameObject CreateMarker(string name, Transform contentRoot, string material, float size)
        {
            GameObject item = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            item.name = name;
            item.transform.SetParent(contentRoot, false);
            item.transform.localScale = Vector3.one * size;
            Collider collider = item.GetComponent<Collider>();
            collider.enabled = false;
            Object.Destroy(collider);
            var renderer = item.GetComponent<Renderer>();
            renderer.sharedMaterial = PipeLabMaterials.Get(material);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return item;
        }

        private static float Ratio(float value, float parent) => Mathf.Abs(parent) > 1e-6f ? value / parent : 1f;
    }
}
