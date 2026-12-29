using UnityEngine;
using UnityEngine.XR;

namespace PipeLab.Integration
{
    /// <summary>
    /// Desktop only: ambient occlusion, bloom, height fog and ACES in one image effect. It runs before the
    /// transparent queue, so panels and text are not touched. <see cref="PipeLabStage"/> adds and removes it.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class PipeLabPostEffect : MonoBehaviour
    {
        private const int BrightPass = 1, DownPass = 2, UpPass = 3, OcclusionPass = 4, CombinePass = 5;
        private const int BloomLevels = 5;

        private static readonly int BloomId = Shader.PropertyToID("_PipeLabBloom");
        private static readonly int OcclusionId = Shader.PropertyToID("_PipeLabOcclusion");
        private static readonly int OcclusionTexelId = Shader.PropertyToID("_PipeLabOcclusionTexel");
        private static readonly int EyeId = Shader.PropertyToID("_PipeLabEye");
        private static readonly int ViewId = Shader.PropertyToID("_PipeLabView");
        private static readonly int CameraToWorldId = Shader.PropertyToID("_PipeLabCameraToWorld");
        private static readonly int FogId = Shader.PropertyToID("_PipeLabFog");
        private static readonly int PostId = Shader.PropertyToID("_PipeLabPost");

        // The blur is what a shutter open this long would record, whatever the frame rate.
        private const float Exposure = 1f / 100f;
        private const float LongestBlur = 0.025f;   // share of the screen height
        private const float MaxFrameTime = 0.1f, MaxTurn = 20f, MaxMove = 0.25f; // more in one frame is a jump

        private static readonly int PreviousId = Shader.PropertyToID("_PipeLabPreviousViewProjection");
        private static readonly int MotionId = Shader.PropertyToID("_PipeLabMotion");

        public float bloomThreshold = 1.2f;
        public float bloomStrength = 0.14f;
        public float occlusionRadius = 0.05f;
        public float occlusionStrength = 0.9f;
        public float fogDensity = 0.15f;
        public float fogFalloff = 3f;
        public float fogDistance = 4f;
        public float fogSunGlow = 0.8f;

        private readonly RenderTexture[] levels = new RenderTexture[BloomLevels];
        private Camera view;
        private Material material;
        private int lastFrame = -1;
        private Vector3 lastPosition;
        private Quaternion lastRotation;
        private Matrix4x4 lastProjection, lastViewProjection;

        internal void Initialize(Shader shader)
        {
            view = GetComponent<Camera>();
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        private void OnDestroy()
        {
            if (material != null) Destroy(material);
        }

        /// <summary>
        /// How many frames' worth of camera movement to blur over. Zero when still, switched off, in XR, on the
        /// first frame, after a jump, and when the camera is rendered more than once in a frame.
        /// </summary>
        private float MotionLength(Matrix4x4 projection)
        {
            Transform eye = view.transform;
            Vector3 position = eye.position;
            Quaternion rotation = eye.rotation;
            float time = Time.unscaledDeltaTime;
            float turn = Quaternion.Angle(lastRotation, rotation);
            // Angle rounds small turns to zero, and at a high frame rate every turn is small.
            float change = Mathf.Abs(rotation.x - lastRotation.x) + Mathf.Abs(rotation.y - lastRotation.y) +
                Mathf.Abs(rotation.z - lastRotation.z) + Mathf.Abs(rotation.w - lastRotation.w);
            float move = Vector3.Distance(lastPosition, position);
            bool blur = PipeLabGraphics.MotionBlur && PipeLabGraphics.IsDesktop && !XRSettings.isDeviceActive && !view.stereoEnabled &&
                lastFrame >= 0 && Time.frameCount == lastFrame + 1 && projection == lastProjection && time > 0f && time < MaxFrameTime &&
                turn < MaxTurn && move < MaxMove && (change > 0.00001f || move > 0.00002f);
            if (blur) material.SetMatrix(PreviousId, lastViewProjection);

            // After an extra render in the same frame the next frame has nothing reliable to compare with.
            lastFrame = Time.frameCount == lastFrame ? -1 : Time.frameCount;
            lastPosition = position;
            lastRotation = rotation;
            lastProjection = projection;
            lastViewProjection = projection * view.worldToCameraMatrix;
            return blur ? Mathf.Min(Exposure / time, 10f) : 0f;
        }

        [ImageEffectOpaque]
        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (material == null) { Graphics.Blit(source, destination); return; }

            int width = Mathf.Max(1, source.width / 2), height = Mathf.Max(1, source.height / 2);
            Matrix4x4 projection = view.projectionMatrix;
            material.SetVector(ViewId, new Vector4(1f / projection.m00, 1f / projection.m11, 0f, 0f));
            material.SetVector(EyeId, view.transform.position);
            material.SetMatrix(CameraToWorldId, Matrix4x4.Rotate(view.transform.rotation));
            material.SetVector(FogId, new Vector4(fogDensity, fogFalloff, fogDistance, fogSunGlow));
            material.SetVector(PostId, new Vector4(bloomThreshold, bloomStrength, occlusionRadius, occlusionStrength));
            material.SetVector(MotionId, new Vector4(MotionLength(projection), LongestBlur, 0f, 0f));
            material.SetVector(OcclusionTexelId, new Vector4(1f / width, 1f / height, 0f, 0f));

            RenderTexture occlusion = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
            occlusion.filterMode = FilterMode.Bilinear;
            Graphics.Blit(source, occlusion, material, OcclusionPass);

            int count = 0;
            RenderTexture previous = source;
            for (int w = width, h = height; count < BloomLevels && w >= 8 && h >= 8; w /= 2, h /= 2)
            {
                RenderTexture level = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                level.filterMode = FilterMode.Bilinear;
                level.wrapMode = TextureWrapMode.Clamp;
                Graphics.Blit(previous, level, material, count == 0 ? BrightPass : DownPass);
                levels[count++] = level;
                previous = level;
            }
            for (int i = count - 2; i >= 0; i--) Graphics.Blit(levels[i + 1], levels[i], material, UpPass);

            material.SetTexture(OcclusionId, occlusion);
            material.SetTexture(BloomId, count > 0 ? (Texture)levels[0] : Texture2D.blackTexture);
            Graphics.Blit(source, destination, material, CombinePass);

            RenderTexture.ReleaseTemporary(occlusion);
            for (int i = 0; i < count; i++) { RenderTexture.ReleaseTemporary(levels[i]); levels[i] = null; }
        }
    }
}
