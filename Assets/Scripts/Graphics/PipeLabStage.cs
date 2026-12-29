using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PipeLab.Integration
{
    /// <summary>
    /// Everything around the parts. It feeds the light and placement to the part shader on every device; on
    /// Desktop it also owns the shadows, the floor with its reflection, the backdrop and the image effect.
    /// None of those exist on a headset, which gets a small glowing base with calculated shadows instead. Settings it changes are put back when it stops.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed class PipeLabStage : MonoBehaviour
    {
        public const int MaxWaterSpots = 8;

        private const int ReflectionHeight = 384;
        private const float AnimatedReflectionInterval = 1f / 30f;

        private static readonly int ReflectionId = Shader.PropertyToID("_PipeLabReflection");
        private static readonly int MirrorEyeId = Shader.PropertyToID("_PipeLabMirrorEye");
        private static readonly int WaterSpotsId = Shader.PropertyToID("_PipeLabWaterSpots");
        private static readonly int FloorShapeId = Shader.PropertyToID("_FloorShape");

        private struct Draw
        {
            public Renderer renderer;
            public Material material;
            public int submesh;
        }

        private readonly List<Renderer> renderers = new List<Renderer>();
        private readonly List<Material> materials = new List<Material>();
        private readonly List<Draw> draws = new List<Draw>();
        private readonly Vector4[] waterSpots = new Vector4[MaxWaterSpots];
        private readonly Vector4[] waterTargets = new Vector4[MaxWaterSpots];
        private bool waterSettled = true;
        // Across the network and slightly from the front: along the view, every shadow would hide behind its part.
        private static readonly Vector3 SunDirection = new Vector3(0.52f, -0.84f, 0.12f).normalized;
        private const int BaseCells = 64;

        private MaterialPropertyBlock networkBlock;
        private Vector3 towardsSun = -SunDirection;
        private Quaternion savedSunRotation;

        private Transform content;
        private Light sun;
        private Camera view;
        private PipeLabPostEffect post;
        private Transform floor;
        private Material floorMaterial;
        private Mesh floorMesh;
        private RenderTexture reflection;
        private CommandBuffer commands;
        private int reflectionPass = -1;
        private float floorHeight;                // content units
        private bool hasContent;
        private Bounds contentBounds;
        private bool running;
        private bool desktop;

        // What the last reflection was drawn from.
        private bool reflectionDirty = true;
        private Matrix4x4 lastView, lastProjection, lastContent;
        private float lastReflectionTime;

        // Values to put back.
        private ShadowQuality savedShadows;
        private ShadowResolution savedShadowResolution;
        private ShadowProjection savedShadowProjection;
        private float savedShadowDistance;
        private int savedCascades, savedAntiAliasing;
        private LightShadows savedLightShadows;
        private float savedBias, savedNormalBias, savedStrength;
        private bool sunChanged;
        private Color savedBackground;
        private CameraClearFlags savedClearFlags;
        private DepthTextureMode savedDepthMode;
        private bool savedHdr, savedMsaa;

        /// <summary>Height of the floor in content units.</summary>
        public float FloorHeight => floorHeight;

        /// <summary>True while something in the network moves by itself, such as water or a held part.</summary>
        public bool Animated { get; set; }

        internal static PipeLabStage Create(Transform owner, Transform contentRoot)
        {
            if (PipeLabGraphics.PartShader == null) return null;
            var stage = new GameObject("PipeLab Stage").AddComponent<PipeLabStage>();
            stage.transform.SetParent(owner, false);
            stage.content = contentRoot;
            stage.Begin();
            return stage;
        }

        /// <summary>Call after parts were added, rebuilt, moved or removed. Bounds are in content units.</summary>
        public void ContentChanged(Bounds bounds)
        {
            hasContent = true;
            contentBounds = bounds;
            floorHeight = Mathf.Min(0f, bounds.min.y - 0.02f);
            CollectRenderers();
            PlaceFloor();
        }

        /// <summary>Call when the project was closed. Water and the glowing base go with it.</summary>
        public void ContentCleared()
        {
            hasContent = false;
            draws.Clear();
            ClearWater();
            PlaceFloor();
        }

        private void PlaceFloor()
        {
            reflectionDirty = true;
            if (floor == null) return;
            floor.gameObject.SetActive(hasContent);
            if (!hasContent) return;
            Bounds bounds = contentBounds;
            if (!desktop)
            {
                float reach = new Vector2(bounds.extents.x, bounds.extents.z).magnitude * 1.1f + 0.7f;
                floor.localPosition = new Vector3(bounds.center.x, floorHeight, bounds.center.z);
                floor.localScale = new Vector3(reach * 2f, 1f, reach * 2f);
                floorMaterial.SetVector(FloorShapeId, new Vector4(bounds.center.x, bounds.center.z, reach, floorHeight));
                return;
            }
            // Only just beyond the network, so the floor does not cut through the panels beside it.
            float radius = new Vector2(bounds.extents.x, bounds.extents.z).magnitude * 1.2f + 1f;
            floor.localPosition = new Vector3(bounds.center.x, floorHeight, bounds.center.z);
            floor.localScale = new Vector3(radius * 2f, 1f, radius * 2f);
            floorMaterial.SetVector(FloorShapeId, new Vector4(bounds.center.x, bounds.center.z, radius, 0f));
        }

        /// <summary>Redraws the reflection once, for example after a colour change.</summary>
        public void MarkDirty() => reflectionDirty = true;

        /// <summary>Points the sun across the network. Call when it was placed in front of the viewer.</summary>
        public void AimSun()
        {
            towardsSun = Quaternion.Euler(0f, content.eulerAngles.y, 0f) * -SunDirection;
            if (sun != null) sun.transform.rotation = Quaternion.LookRotation(-towardsSun);
            reflectionDirty = true;
        }

        /// <summary>Direction to the sun in content space.</summary>
        public Vector3 ContentSun => content.InverseTransformDirection(towardsSun);

        public void ClearWater()
        {
            for (int i = 0; i < waterTargets.Length; i++) waterTargets[i].w = 0f;
            waterSettled = false;
        }

        /// <summary>Lights caustics on the floor around a content-space point.</summary>
        public void SetWater(int index, Vector3 position, float radius, float strength)
        {
            if (index < 0 || index >= waterTargets.Length) return;
            waterTargets[index] = new Vector4(position.x, position.z, radius, strength);
            waterSettled = false;
        }

        // Light on the floor comes and goes gradually, with the water that causes it.
        private void FadeWater()
        {
            if (waterSettled) return;
            waterSettled = true;
            for (int i = 0; i < waterSpots.Length; i++)
            {
                Vector4 target = waterTargets[i];
                Vector4 spot = waterSpots[i];
                bool moved = new Vector2(spot.x - target.x, spot.y - target.y).sqrMagnitude > 0.01f;
                float goal = moved && spot.w > 0f ? 0f : target.w;
                float strength = Mathf.MoveTowards(spot.w, goal, Time.deltaTime * 1.4f);
                if (!moved || spot.w <= 0f) spot = target;
                spot.w = strength;
                waterSpots[i] = spot;
                waterSettled &= !moved && strength == target.w;
            }
            ApplyWater();
        }

        private void ApplyWater() => Shader.SetGlobalVectorArray(WaterSpotsId, waterSpots);

        private void OnEnable()
        {
            PipeLabGraphics.TierChanged += Restart;
            if (content != null) Begin();
        }

        private void OnDisable()
        {
            PipeLabGraphics.TierChanged -= Restart;
            End();
        }

        private void Restart()
        {
            End();
            Begin();
        }

        // ---------------------------------------------------------------- start and stop

        private void Begin()
        {
            if (running || content == null) return;
            running = true;
            desktop = PipeLabGraphics.IsDesktop;
            FindSun();
            if (sun != null) savedSunRotation = sun.transform.rotation;
            AimSun();
            PipeLabGraphics.SetDesktopKeyword(desktop);
            PipeLabGraphics.SetToneInShader(true);
            ApplyWater();
            if (desktop)
            {
                BeginShadows();
                BeginFloor();
            }
            else BeginBase();
            CollectRenderers();
            PlaceFloor();
        }

        private void End()
        {
            if (!running) return;
            running = false;
            ReleaseCamera();
            EndFloor();
            if (desktop) EndShadows();
            if (sun != null) sun.transform.rotation = savedSunRotation;
            PipeLabGraphics.SetDesktopKeyword(false);
            PipeLabGraphics.SetToneInShader(true);
        }

        private void FindSun()
        {
            sun = RenderSettings.sun;
            if (sun != null && sun.isActiveAndEnabled) return;
            sun = null;
            foreach (Light candidate in FindObjectsOfType<Light>())
                if (candidate.type == LightType.Directional && candidate.isActiveAndEnabled &&
                    (sun == null || candidate.intensity > sun.intensity)) sun = candidate;
        }

        private void BeginShadows()
        {
            savedShadows = QualitySettings.shadows;
            savedShadowResolution = QualitySettings.shadowResolution;
            savedShadowProjection = QualitySettings.shadowProjection;
            savedShadowDistance = QualitySettings.shadowDistance;
            savedCascades = QualitySettings.shadowCascades;
            savedAntiAliasing = QualitySettings.antiAliasing;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.High;
            QualitySettings.shadowProjection = ShadowProjection.CloseFit;
            QualitySettings.shadowDistance = 4f; // a tabletop needs no more, and a short distance keeps edges fine
            QualitySettings.shadowCascades = 1;
            QualitySettings.antiAliasing = 4;

            sunChanged = sun != null;
            if (!sunChanged) return;
            savedLightShadows = sun.shadows;
            savedBias = sun.shadowBias;
            savedNormalBias = sun.shadowNormalBias;
            savedStrength = sun.shadowStrength;
            sun.shadows = LightShadows.Soft;
            sun.shadowBias = 0.02f;
            sun.shadowNormalBias = 0.2f;
            sun.shadowStrength = 0.85f;
        }

        private void EndShadows()
        {
            QualitySettings.shadows = savedShadows;
            QualitySettings.shadowResolution = savedShadowResolution;
            QualitySettings.shadowProjection = savedShadowProjection;
            QualitySettings.shadowDistance = savedShadowDistance;
            QualitySettings.shadowCascades = savedCascades;
            QualitySettings.antiAliasing = savedAntiAliasing;
            if (!sunChanged || sun == null) return;
            sun.shadows = savedLightShadows;
            sun.shadowBias = savedBias;
            sun.shadowNormalBias = savedNormalBias;
            sun.shadowStrength = savedStrength;
        }

        private void BeginFloor()
        {
            Shader shader = PipeLabGraphics.LoadShader("PipeLabFloor");
            if (shader == null) return;
            floorMaterial = new Material(shader) { name = "PipeLab floor" };
            floorMaterial.SetVector(FloorShapeId, new Vector4(0f, 0f, 3f, 0f));
            CreateFloorObject("PipeLab Floor", 1, true);
            Shader.SetGlobalTexture(ReflectionId, Texture2D.blackTexture);
            commands = new CommandBuffer { name = "PipeLab reflection" };
            reflectionDirty = true;
        }

        private void BeginBase()
        {
            Shader shader = PipeLabGraphics.LoadShader("PipeLabBase");
            if (shader == null) return;
            floorMaterial = new Material(shader) { name = "PipeLab base", enableInstancing = true };
            floorMaterial.SetVector(FloorShapeId, new Vector4(0f, 0f, 3f, 0f));
            CreateFloorObject("PipeLab Base", BaseCells, false);
        }

        // A flat grid one unit wide. Cells outside the disc are left out.
        private void CreateFloorObject(string objectName, int cells, bool receiveShadows)
        {
            int side = cells + 1;
            var vertices = new Vector3[side * side];
            var normals = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = new Vector3((float)(i % side) / cells - 0.5f, 0f, (float)(i / side) / cells - 0.5f);
                normals[i] = Vector3.up;
            }
            var triangles = new List<int>(cells * cells * 6);
            for (int z = 0; z < cells; z++)
                for (int x = 0; x < cells; x++)
                {
                    var middle = new Vector2((x + 0.5f) / cells - 0.5f, (z + 0.5f) / cells - 0.5f);
                    if (cells > 1 && middle.magnitude > 0.5f + 1f / cells) continue;
                    int corner = z * side + x;
                    triangles.Add(corner); triangles.Add(corner + side); triangles.Add(corner + side + 1);
                    triangles.Add(corner); triangles.Add(corner + side + 1); triangles.Add(corner + 1);
                }
            floorMesh = new Mesh { name = objectName, vertices = vertices, normals = normals };
            floorMesh.SetTriangles(triangles, 0);
            floorMesh.RecalculateBounds();
            floor = new GameObject(objectName).transform;
            floor.SetParent(content, false);
            floor.localScale = new Vector3(6f, 1f, 6f);
            floor.gameObject.AddComponent<MeshFilter>().sharedMesh = floorMesh;
            var floorRenderer = floor.gameObject.AddComponent<MeshRenderer>();
            floorRenderer.sharedMaterial = floorMaterial;
            floorRenderer.shadowCastingMode = ShadowCastingMode.Off;
            floorRenderer.receiveShadows = receiveShadows;
        }

        private void EndFloor()
        {
            if (floor != null) Destroy(floor.gameObject);
            if (floorMaterial != null) Destroy(floorMaterial);
            if (floorMesh != null) Destroy(floorMesh);
            floor = null;
            commands?.Release();
            commands = null;
            ReleaseReflection();
        }

        private void ReleaseReflection()
        {
            if (reflection == null) return;
            Shader.SetGlobalTexture(ReflectionId, Texture2D.blackTexture);
            reflection.Release();
            Destroy(reflection);
            reflection = null;
        }

        // ---------------------------------------------------------------- camera

        private void UseCamera(Camera camera)
        {
            ReleaseCamera();
            view = camera;
            if (view == null) return;
            savedBackground = view.backgroundColor;
            savedClearFlags = view.clearFlags;
            savedDepthMode = view.depthTextureMode;
            savedHdr = view.allowHDR;
            savedMsaa = view.allowMSAA;
            Shader shader = PipeLabGraphics.LoadShader("PipeLabPost");
            if (shader != null && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
            {
                view.allowHDR = true;
                view.allowMSAA = true;
                view.depthTextureMode |= DepthTextureMode.Depth;
                post = view.gameObject.AddComponent<PipeLabPostEffect>();
                post.Initialize(shader);
            }
            PipeLabGraphics.SetToneInShader(post == null);
            reflectionDirty = true;
        }

        private void ReleaseCamera()
        {
            if (post != null) Destroy(post);
            post = null;
            if (view != null)
            {
                view.backgroundColor = savedBackground;
                view.clearFlags = savedClearFlags;
                view.depthTextureMode = savedDepthMode;
                view.allowHDR = savedHdr;
                view.allowMSAA = savedMsaa;
            }
            view = null;
        }

        private void KeepBackdrop()
        {
            // The image effect maps this back to the exact backdrop colour.
            Color wanted = post != null ? PipeLabGraphics.BeforeToneMapping(PipeLabGraphics.Backdrop).gamma : PipeLabGraphics.Backdrop;
            if (view.clearFlags != CameraClearFlags.SolidColor) view.clearFlags = CameraClearFlags.SolidColor;
            if (view.backgroundColor != wanted) view.backgroundColor = wanted;
        }

        // ---------------------------------------------------------------- every frame

        private void LateUpdate()
        {
            if (!running || content == null) return;
            PipeLabGraphics.SetClock(PipeLabWater.Clock);
            FadeWater();
            float scale = content.lossyScale.x;
            float floorY = content.TransformPoint(new Vector3(0f, floorHeight, 0f)).y;
            PipeLabGraphics.SetPlacement(scale, floorY);
            PipeLabGraphics.SetSun(towardsSun, sun != null ? sun.color.linear * sun.intensity : Color.white);
            PipeLabGraphics.SetContentSpace(content.worldToLocalMatrix, towardsSun);
            if (!desktop) return;

            Camera camera = Camera.main;
            if (camera != view || view == null) UseCamera(camera);
            if (view == null) return;
            KeepBackdrop();
            if (floor != null && hasContent && ReflectionNeeded(floorY)) DrawReflection(floorY);
        }

        private bool ReflectionNeeded(float floorY)
        {
            if (draws.Count == 0 && !reflectionDirty) return false;
            if (view.transform.position.y <= floorY) return false;
            if (reflectionDirty || reflection == null || view.worldToCameraMatrix != lastView ||
                view.projectionMatrix != lastProjection || content.localToWorldMatrix != lastContent) return true;
            return Animated && Time.unscaledTime - lastReflectionTime >= AnimatedReflectionInterval;
        }

        // The parts drawn once more, mirrored in the floor. No second camera, and only the parts themselves.
        private void DrawReflection(float floorY)
        {
            int width = Mathf.Clamp(Mathf.RoundToInt(ReflectionHeight * view.aspect), 128, 1024);
            if (reflection == null || reflection.width != width)
            {
                ReleaseReflection();
                reflection = new RenderTexture(width, ReflectionHeight, 16, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "PipeLab reflection", useMipMap = true, autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp
                };
                reflection.Create();
                Shader.SetGlobalTexture(ReflectionId, reflection);
            }

            lastView = view.worldToCameraMatrix;
            lastProjection = view.projectionMatrix;
            lastContent = content.localToWorldMatrix;
            lastReflectionTime = Time.unscaledTime;
            reflectionDirty = false;

            Matrix4x4 mirror = Matrix4x4.identity;
            mirror.m11 = -1f;
            mirror.m13 = 2f * floorY;
            // Parts are shaded as seen from below the floor, where the mirrored rays come from.
            Vector3 eye = mirror.MultiplyPoint3x4(view.transform.position);

            commands.Clear();
            commands.SetRenderTarget(reflection);
            commands.ClearRenderTarget(true, true, Color.clear);
            commands.SetViewProjectionMatrices(lastView * mirror, lastProjection);
            commands.SetInvertCulling(true);
            commands.SetGlobalVector(MirrorEyeId, eye);
            for (int i = 0; i < draws.Count; i++)
            {
                Draw draw = draws[i];
                if (draw.renderer == null || !draw.renderer.enabled || !draw.renderer.gameObject.activeInHierarchy) continue;
                commands.DrawRenderer(draw.renderer, draw.material, draw.submesh, reflectionPass);
            }
            commands.SetInvertCulling(false);
            commands.GenerateMips(reflection);
            Graphics.ExecuteCommandBuffer(commands);
        }

        private void CollectRenderers()
        {
            draws.Clear();
            if (!running) return;
            content.GetComponentsInChildren(true, renderers);
            foreach (Renderer item in renderers)
            {
                if (floor != null && item.transform == floor) continue;
                // Which of them really cast a shadow is decided by their material.
                item.shadowCastingMode = desktop ? ShadowCastingMode.On : ShadowCastingMode.Off;
                item.receiveShadows = desktop;
                // Marks everything here as part of the network; parts already carry that with their shadows.
                if (!item.HasPropertyBlock())
                {
                    if (networkBlock == null)
                    {
                        networkBlock = new MaterialPropertyBlock();
                        networkBlock.SetVector(PipeLabShadows.ShadowersId, PipeLabShadows.None);
                    }
                    item.SetPropertyBlock(networkBlock);
                }
                if (floor == null || !desktop) continue;
                item.GetSharedMaterials(materials);
                for (int i = 0; i < materials.Count; i++)
                {
                    Material material = materials[i];
                    if (material == null || material.shader != PipeLabGraphics.PartShader) continue;
                    // Glass would hide what is behind it, because the reflection is drawn without blending.
                    if (material.renderQueue >= (int)RenderQueue.Transparent) continue;
                    if (reflectionPass < 0) reflectionPass = material.FindPass("PIPELABREFLECTION");
                    if (reflectionPass >= 0) draws.Add(new Draw { renderer = item, material = material, submesh = i });
                }
            }
            renderers.Clear();
        }
    }
}
