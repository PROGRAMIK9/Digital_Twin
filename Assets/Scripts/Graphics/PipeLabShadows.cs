using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Calculated soft shadows for headsets. Parts are approximated by capsules in a small fixed array, in content
    /// space. Each part is given only the few capsules of other parts that can shade it, so most pixels test none.
    /// Works in preallocated arrays; nothing is allocated when it is updated.
    /// </summary>
    internal sealed class PipeLabShadows
    {
        public const int MaxCapsules = 32;        // PIPELAB_MAX_CAPSULES in PipeLabCapsules.cginc
        public const int MaxShadowers = 3;        // xyz of _PipeLabShadowers
        private const int MaxCandidates = 256;
        private const int SamplesPerCapsule = 5;

        public static readonly int ShadowersId = Shader.PropertyToID("_PipeLabShadowers");
        /// <summary>No shadowers. W marks something that belongs to the network.</summary>
        public static readonly Vector4 None = new Vector4(-1f, -1f, -1f, 1f);

        private static readonly int CapsuleAId = Shader.PropertyToID("_PipeLabCapsuleA");
        private static readonly int CapsuleBId = Shader.PropertyToID("_PipeLabCapsuleB");
        private static readonly int CountId = Shader.PropertyToID("_PipeLabCapsuleCount");

        private readonly Vector4[] a = new Vector4[MaxCapsules];
        private readonly Vector4[] b = new Vector4[MaxCapsules];
        private readonly int[] owners = new int[MaxCapsules];
        private readonly Vector4[] candidateA = new Vector4[MaxCandidates];
        private readonly Vector4[] candidateB = new Vector4[MaxCandidates];
        private readonly int[] candidateOwners = new int[MaxCandidates];
        private readonly float[] candidateDistances = new float[MaxCandidates];
        private int candidates;
        private int count;
        private Vector3 viewer;

        /// <summary>Starts a new set. Where there are too many capsules, those nearest to the viewer are kept.</summary>
        public void Begin(Vector3 viewerInContent)
        {
            candidates = 0;
            viewer = viewerInContent;
        }

        public void Add(int owner, Vector3 from, Vector3 to, float radius)
        {
            if (candidates >= MaxCandidates) return;
            // Round ends would stick out of a flat pipe end and shade the neighbour it is joined to.
            Vector3 axis = to - from;
            float length = axis.magnitude;
            if (length > 0.0001f)
            {
                Vector3 inset = axis / length * Mathf.Min(radius * 0.5f, length * 0.45f);
                from += inset;
                to -= inset;
            }
            candidateA[candidates] = new Vector4(from.x, from.y, from.z, radius);
            candidateB[candidates] = to;
            candidateOwners[candidates] = owner;
            candidateDistances[candidates] = ((from + to) * 0.5f - viewer).sqrMagnitude;
            candidates++;
        }

        public void End()
        {
            count = Mathf.Min(candidates, MaxCapsules);
            for (int i = 0; i < count; i++)
            {
                int best = i;
                if (candidates > MaxCapsules)
                    for (int j = i + 1; j < candidates; j++)
                        if (candidateDistances[j] < candidateDistances[best]) best = j;
                a[i] = candidateA[best];
                b[i] = candidateB[best];
                owners[i] = candidateOwners[best];
                candidateA[best] = candidateA[i];
                candidateB[best] = candidateB[i];
                candidateOwners[best] = candidateOwners[i];
                candidateDistances[best] = candidateDistances[i];
            }
            Shader.SetGlobalVectorArray(CapsuleAId, a);
            Shader.SetGlobalVectorArray(CapsuleBId, b);
            Shader.SetGlobalFloat(CountId, count);
        }

        /// <summary>
        /// The capsules of other parts that lie between a part and the sun, most important first. A part whose own
        /// capsules were left out of a very large network gets none.
        /// </summary>
        public Vector4 FindShadowers(int owner, Vector3 towardsSun)
        {
            Vector4 result = None;
            float worst0 = float.MaxValue, worst1 = float.MaxValue, worst2 = float.MaxValue;
            for (int k = 0; k < count; k++)
            {
                if (owners[k] == owner) continue;
                float gap = float.MaxValue;
                for (int own = 0; own < count; own++)
                {
                    if (owners[own] != owner) continue;
                    for (int s = 0; s < SamplesPerCapsule; s++)
                    {
                        Vector3 point = Vector3.Lerp(a[own], b[own], s / (SamplesPerCapsule - 1f));
                        gap = Mathf.Min(gap, Gap(point, a[own].w, k, towardsSun));
                    }
                }
                if (gap > 0f) continue;
                if (gap < worst0)
                {
                    result.z = result.y; worst2 = worst1;
                    result.y = result.x; worst1 = worst0;
                    result.x = k; worst0 = gap;
                }
                else if (gap < worst1)
                {
                    result.z = result.y; worst2 = worst1;
                    result.y = k; worst1 = gap;
                }
                else if (gap < worst2) { result.z = k; worst2 = gap; }
            }
            return result;
        }

        // Below zero when the capsule, including its soft edge, can shade a ball at the point. Same maths as the shader.
        private float Gap(Vector3 point, float ballRadius, int k, Vector3 sun)
        {
            Vector3 start = a[k];
            Vector3 axis = (Vector3)b[k] - start;
            Vector3 toPoint = point - start;
            float along = Vector3.Dot(sun, axis);
            float s = Mathf.Clamp01((Vector3.Dot(toPoint, axis) - Vector3.Dot(toPoint, sun) * along) /
                Mathf.Max(axis.sqrMagnitude - along * along, 0.0001f));
            Vector3 towards = axis * s - toPoint;
            float t = Vector3.Dot(towards, sun);
            // Wholly on the far side from the sun.
            if (t < -ballRadius) return float.MaxValue;
            t = Mathf.Max(t, 0f);
            return (towards - sun * t).magnitude - a[k].w - ballRadius - 0.5f * (0.06f + 0.35f * (t + ballRadius));
        }
    }
}
