using System;
using UnityEngine;
using UnityEngine.XR;

namespace PipeLab.Integration
{
    /// <summary>
    /// Graphics quality for the PipeLab scene. Headset keeps everything inside the part shader; Desktop adds
    /// shadows, the reflecting floor and one image effect (see <see cref="PipeLabStage"/>). Without the part
    /// shader everything falls back to the MRTK Standard materials.
    /// </summary>
    public static class PipeLabGraphics
    {
        public enum QualityTier { Headset, Desktop }

        private const string ShaderFolder = "PipeLab/Shaders/";
        private const string DesktopKeyword = "PIPELAB_DESKTOP";

        // Matches the website's backdrop.
        public static readonly Color Backdrop = new Color32(0x1B, 0x1F, 0x26, 0xFF);

        private static readonly int DetailId = Shader.PropertyToID("_PipeLabDetail");
        private static readonly int CausticsId = Shader.PropertyToID("_PipeLabCaustics");
        private static readonly int EnvId = Shader.PropertyToID("_PipeLabEnv");
        private static readonly int EnvMipsId = Shader.PropertyToID("_PipeLabEnvMips");
        private static readonly int ScaleId = Shader.PropertyToID("_PipeLabScale");
        private static readonly int FloorId = Shader.PropertyToID("_PipeLabFloorY");
        private static readonly int ToneId = Shader.PropertyToID("_PipeLabShaderTone");
        private static readonly int SkyId = Shader.PropertyToID("_PipeLabSky");
        private static readonly int GroundId = Shader.PropertyToID("_PipeLabGround");
        private static readonly int BackdropId = Shader.PropertyToID("_PipeLabBackdrop");
        private static readonly int SunDirId = Shader.PropertyToID("_PipeLabSunDir");
        private static readonly int SunColorId = Shader.PropertyToID("_PipeLabSunColor");

        private static readonly int WorldToContentId = Shader.PropertyToID("_PipeLabWorldToContent");
        private static readonly int ContentSunId = Shader.PropertyToID("_PipeLabContentSun");

        private static readonly int ClockId = Shader.PropertyToID("_PipeLabClock");

        private static bool tierChosen;
        private static QualityTier tier;
        private static bool shaderLoaded;
        private static Shader partShader;
        private static Texture2D detail;
        private static Texture2D caustics;
        private static Cubemap studio;

        public static event Action TierChanged;

        /// <summary>Light blur while the camera turns or moves. Desktop only; never used while XR is rendering.</summary>
        public static bool MotionBlur { get; set; } = true;

        public static QualityTier Tier
        {
            get
            {
                if (tierChosen) return tier;
                tierChosen = true;
#if UNITY_WSA && !UNITY_EDITOR
                tier = QualityTier.Headset;
#else
                tier = XRSettings.isDeviceActive ? QualityTier.Headset : QualityTier.Desktop;
#endif
                return tier;
            }
        }

        public static bool IsDesktop => Tier == QualityTier.Desktop;

        /// <summary>Overrides the automatic choice, for example to preview the headset look in the editor.</summary>
        public static void SetTier(QualityTier value)
        {
            if (Tier == value) return;
            tier = value;
            TierChanged?.Invoke();
        }

        /// <summary>The shader for parts, or null when this device cannot run it.</summary>
        public static Shader PartShader
        {
            get
            {
                if (!shaderLoaded)
                {
                    shaderLoaded = true;
                    partShader = LoadShader("PipeLabPart");
                    if (partShader != null) CreateSharedInputs();
                }
                return partShader;
            }
        }

        public static Shader LoadShader(string file)
        {
            var shader = Resources.Load<Shader>(ShaderFolder + file);
            if (shader != null && shader.isSupported) return shader;
            Debug.LogWarning("PipeLab: shader " + file + " is missing or unsupported here; using the simpler look.");
            return null;
        }

        /// <summary>Colour that the ACES curve turns back into <paramref name="color"/>, in linear space.</summary>
        public static Color BeforeToneMapping(Color color)
        {
            Color linear = color.linear;
            return new Color(InverseAces(linear.r), InverseAces(linear.g), InverseAces(linear.b), 1f);
        }

        private static float InverseAces(float y)
        {
            float a = 2.43f * y - 2.51f;
            float b = 0.59f * y - 0.03f;
            float c = 0.14f * y;
            return (-b - Mathf.Sqrt(Mathf.Max(0f, b * b - 4f * a * c))) / (2f * a);
        }

        internal static void SetDesktopKeyword(bool on)
        {
            if (on) Shader.EnableKeyword(DesktopKeyword);
            else Shader.DisableKeyword(DesktopKeyword);
        }

        internal static void SetToneInShader(bool on) => Shader.SetGlobalFloat(ToneId, on ? 1f : 0f);

        internal static void SetPlacement(float scale, float floorY)
        {
            Shader.SetGlobalFloat(ScaleId, scale);
            Shader.SetGlobalFloat(FloorId, floorY);
        }

        /// <summary>Where the network is, for the shadows that are calculated in its own space.</summary>
        internal static void SetContentSpace(Matrix4x4 worldToContent, Vector3 towardsLight)
        {
            Shader.SetGlobalMatrix(WorldToContentId, worldToContent);
            Shader.SetGlobalVector(ContentSunId, worldToContent.MultiplyVector(towardsLight).normalized);
        }

        internal static void SetClock(float seconds) => Shader.SetGlobalFloat(ClockId, seconds);

        internal static void SetSun(Vector3 towardsLight, Color linearColor)
        {
            Shader.SetGlobalVector(SunDirId, towardsLight);
            Shader.SetGlobalVector(SunColorId, linearColor);
        }

        private static void CreateSharedInputs()
        {
            detail = PipeLabTextures.CreateDetail(128);
            caustics = PipeLabTextures.CreateCaustics(128);
            studio = PipeLabTextures.CreateStudio(IsDesktop ? 64 : 32);
            Shader.SetGlobalTexture(DetailId, detail);
            Shader.SetGlobalTexture(CausticsId, caustics);
            Shader.SetGlobalTexture(EnvId, studio);
            Shader.SetGlobalFloat(EnvMipsId, studio.mipmapCount - 1);

            // Vectors reach the shader untouched, so these are linear values.
            Shader.SetGlobalVector(SkyId, new Vector4(0.36f, 0.42f, 0.5f, 1f));
            Shader.SetGlobalVector(GroundId, new Vector4(0.15f, 0.17f, 0.2f, 1f));
            Shader.SetGlobalVector(BackdropId, BeforeToneMapping(Backdrop));
            // Usable values until the stage takes over.
            SetSun(new Vector3(0.35f, 0.8f, -0.48f).normalized, Color.white);
            SetPlacement(0.1f, -10f);
            SetToneInShader(true);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState()
        {
            tierChosen = false;
            shaderLoaded = false;
            partShader = null;
            TierChanged = null;
            MotionBlur = true;
            SetDesktopKeyword(false);
        }
    }
}
