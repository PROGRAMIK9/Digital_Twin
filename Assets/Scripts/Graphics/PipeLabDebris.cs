using UnityEngine;
using UnityEngine.Rendering;

namespace PipeLab.Integration
{
    /// <summary>
    /// The pieces of one burst part: chips of its wall, and the lever of a valve. They fly out once and stay where they
    /// land. Where a piece is follows from the time alone, so there is no physics and nothing to do after landing.
    /// </summary>
    internal sealed class PipeLabDebris
    {
        private const float Gravity = 9.8f;
        private const int Chips = 11;

        private struct Piece
        {
            public Transform transform;
            public float height;            // of its origin above the floor when it lies still
            public Vector3 start, velocity, end, axis;
            public Quaternion rest;
            public float land, spin;
        }

        private readonly GameObject root;
        private readonly Piece[] pieces;
        private readonly int seed;
        private float began, longest;
        private float placedFloor;
        private bool placed;

        public bool Flying { get; private set; }

        /// <param name="lever">Taken over from the model, or null.</param>
        public PipeLabDebris(Transform content, int seed, float scale, Material material, Transform lever)
        {
            this.seed = seed;
            root = new GameObject("Burst pieces");
            root.transform.SetParent(content, false);
            pieces = new Piece[Chips + (lever != null ? 1 : 0)];
            var random = new System.Random(seed);
            for (int i = 0; i < Chips; i++)
            {
                GameObject chip = PipeLabMeshes.Part(root.transform, "Chip", PipeLabBurstModels.Chip(i), material, Vector3.zero, Quaternion.identity);
                chip.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
                float size = scale * (0.55f + 0.9f * (float)random.NextDouble());
                chip.transform.localScale = Vector3.one * size;
                pieces[i] = new Piece { transform = chip.transform, height = 0.027f * size };
            }
            if (lever == null) return;
            lever.SetParent(root.transform, false);
            pieces[Chips] = new Piece { transform = lever, height = -Lowest(lever) + 0.005f };
        }

        /// <summary>
        /// Throws the pieces out of the opening, or lays them down at once. They stay where they fell when the part is
        /// moved later, so further calls only follow the floor. All in content units.
        /// </summary>
        public void Place(Vector3 part, Vector3 opening, Vector3 direction, float floor, bool fly)
        {
            if (placed)
            {
                if (Mathf.Abs(floor - placedFloor) < 0.001f) return;
                for (int i = 0; i < pieces.Length; i++) pieces[i].end.y += floor - placedFloor;
                placedFloor = floor;
                if (!Flying) Pose(longest);
                return;
            }
            placed = true;
            placedFloor = floor;
            began = Time.time;
            longest = 0f;
            var random = new System.Random(seed);
            float Next() => (float)random.NextDouble();
            for (int i = 0; i < pieces.Length; i++)
            {
                Piece piece = pieces[i];
                bool lever = i == Chips;
                piece.start = opening;
                piece.velocity = lever ? new Vector3(0f, 2.2f, 0f)
                    : direction * (1.2f + 1.8f * Next()) + new Vector3(Next() - 0.5f, 0.7f * Next(), Next() - 0.5f) * 3.2f;
                float drop = Mathf.Max(0f, opening.y - floor - piece.height), up = piece.velocity.y;
                piece.land = (up + Mathf.Sqrt(Mathf.Max(0f, up * up + 2f * Gravity * drop))) / Gravity;
                if (lever)
                {
                    // It always comes down at the same place beside the valve.
                    piece.velocity.x = (part.x + 0.35f - opening.x) / Mathf.Max(0.05f, piece.land);
                    piece.velocity.z = (part.z - 0.75f - opening.z) / Mathf.Max(0.05f, piece.land);
                }
                piece.end = opening + piece.velocity * piece.land;
                piece.end.y = floor + piece.height;
                piece.rest = Quaternion.AngleAxis(lever ? -51.6f : 360f * Next(), Vector3.up);
                piece.axis = new Vector3(Next() - 0.5f, Next() - 0.5f, 0.6f).normalized;
                piece.spin = lever ? 260f : 340f + 800f * Next();
                longest = Mathf.Max(longest, piece.land);
                pieces[i] = piece;
            }
            Flying = fly;
            Pose(fly ? 0f : longest);
        }

        /// <summary>Call every frame while <see cref="Flying"/>.</summary>
        public void Tick()
        {
            float time = Time.time - began;
            Flying = time < longest;
            Pose(time);
        }

        public void Destroy()
        {
            if (root != null) Object.Destroy(root);
        }

        private void Pose(float time)
        {
            for (int i = 0; i < pieces.Length; i++)
            {
                Piece piece = pieces[i];
                if (piece.transform == null) continue;
                bool down = time >= piece.land;
                Vector3 position = piece.start + piece.velocity * time;
                position.y -= 0.5f * Gravity * time * time;
                piece.transform.localPosition = down ? piece.end : position;
                piece.transform.localRotation = down ? piece.rest : piece.rest * Quaternion.AngleAxis(piece.spin * (piece.land - time), piece.axis);
            }
        }

        private static float Lowest(Transform item)
        {
            float lowest = 0f;
            foreach (MeshFilter filter in item.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                Bounds bounds = filter.sharedMesh.bounds;
                Matrix4x4 matrix = item.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i >> 2) * 2 - 1));
                    lowest = Mathf.Min(lowest, matrix.MultiplyPoint3x4(corner).y);
                }
            }
            return lowest;
        }
    }
}
