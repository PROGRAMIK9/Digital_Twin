using System;
using System.Collections.Generic;
using UnityEngine;

namespace PipeLab.Integration
{
    /// <summary>
    /// Shared, cached materials. While playing they are built once from the Surfaces table for the PipeLab/Part
    /// shader. Where that shader cannot run, and in the editor outside Play mode, the MRTK Standard .mat assets
    /// in Resources/PipeLab/Materials are used, and the Specs table stands in for a missing asset.
    /// </summary>
    public static class PipeLabMaterials
    {
        private const string ResourceFolder = "PipeLab/Materials/";
        private const string DefaultName = "PVC";

        private readonly struct Spec
        {
            public readonly Color color;
            public readonly float metallic;
            public readonly float smoothness;
            public readonly float emission;
            public readonly float rim;

            public Spec(float r, float g, float b, float a, float metallic, float smoothness, float emission, float rim)
            {
                color = new Color(r, g, b, a);
                this.metallic = metallic;
                this.smoothness = smoothness;
                this.emission = emission;
                this.rim = rim;
            }
        }

        // Keep in step with the .mat assets. Metals stay mostly diffuse on purpose: MRTK Standard scales a metal
        // by its reflections, and with no probe in the scene that means black, which is invisible on a HoloLens.
        // A little emission and a rim keep shaded sides and edges visible.
        private static readonly Dictionary<string, Spec> Specs = new Dictionary<string, Spec>(StringComparer.OrdinalIgnoreCase)
        {
            { "PVC", new Spec(0.9f, 0.92f, 0.93f, 1f, 0f, 0.5f, 0.08f, 0f) },
            { "Brass", new Spec(0.95f, 0.76f, 0.3f, 1f, 0.18f, 0.72f, 0.14f, 0.45f) },
            { "Chrome", new Spec(0.9f, 0.95f, 1f, 1f, 0.3f, 0.86f, 0.16f, 0.7f) },
            { "Steel", new Spec(0.77f, 0.81f, 0.86f, 1f, 0.2f, 0.7f, 0.14f, 0.5f) },
            { "Copper", new Spec(0.96f, 0.56f, 0.38f, 1f, 0.18f, 0.72f, 0.14f, 0.45f) },
            { "Cast iron", new Spec(0.5f, 0.53f, 0.57f, 1f, 0.08f, 0.5f, 0.16f, 0.35f) },
            { "Glass", new Spec(0.72f, 0.88f, 0.95f, 0.28f, 0f, 0.92f, 0.1f, 0.4f) },
            { "Rubber", new Spec(0.27f, 0.28f, 0.31f, 1f, 0f, 0.3f, 0.15f, 0.2f) },
            { "Water", new Spec(0.13f, 0.55f, 0.88f, 0.72f, 0f, 0.85f, 0.4f, 0f) },
            { "HandleRed", new Spec(0.92f, 0.16f, 0.12f, 1f, 0f, 0.55f, 0.15f, 0f) },
            { "HandleBlue", new Spec(0.16f, 0.45f, 0.95f, 1f, 0f, 0.55f, 0.15f, 0f) },
            { "DialFace", new Spec(0.96f, 0.96f, 0.93f, 1f, 0f, 0.35f, 0.15f, 0f) },
            { "Torn", new Spec(0.42f, 0.1f, 0.08f, 1f, 0f, 0.3f, 0.35f, 0f) },
            { "Selected", new Spec(1f, 0.72f, 0.16f, 1f, 0f, 0.5f, 0.5f, 0f) },
            { "Warning", new Spec(1f, 0.62f, 0.05f, 1f, 0f, 0.5f, 0.6f, 0f) },
            { "Error", new Spec(0.95f, 0.12f, 0.08f, 1f, 0f, 0.5f, 0.7f, 0f) },
            { "Flow", new Spec(0.2f, 0.78f, 1f, 1f, 0f, 0.6f, 0.8f, 0f) },
        };

        /// <summary>One look for the PipeLab/Part shader. Colours are sRGB; detail repeats per website unit.</summary>
        private struct Surface
        {
            public Color color;
            public float metallic, roughness, tiling, stretch, normal, roughVariation, cavity, translucency, rim, emission, highlight;
            public bool water;
        }

        // A product-render look: satin metals, calm colours, and very little surface noise.
        // Metals are real metals here, because the shader brings its own studio to reflect. The little emission
        // keeps the darkest sides visible on a see-through display.
        private static readonly Dictionary<string, Surface> Surfaces = new Dictionary<string, Surface>(StringComparer.OrdinalIgnoreCase)
        {
            { "PVC", Plain(0.87f, 0.875f, 0.87f, 0.46f, 0.3f) },
            { "Brass", Metal(0.78f, 0.66f, 0.43f, 0.4f, 0.03f, 0.6f) },
            { "Chrome", Metal(0.8f, 0.815f, 0.83f, 0.26f, 0.008f, 1f) },
            { "Steel", Metal(0.66f, 0.68f, 0.7f, 0.42f, 0.035f, 0.5f) },
            { "Copper", Metal(0.8f, 0.57f, 0.46f, 0.4f, 0.03f, 0.6f) },
            { "Cast iron", new Surface { color = new Color(0.36f, 0.38f, 0.4f), metallic = 0.45f, roughness = 0.6f, tiling = 3f, stretch = 1f,
                normal = 0.18f, roughVariation = 0.2f, cavity = 0.4f, rim = 0.45f, emission = 0.05f } },
            { "Glass", new Surface { color = new Color(0.72f, 0.88f, 0.95f, 0.2f), roughness = 0.06f, tiling = 1f, stretch = 1f,
                translucency = 0.8f, rim = 0.9f, emission = 0.03f } },
            { "Rubber", new Surface { color = new Color(0.2f, 0.21f, 0.23f), roughness = 0.75f, tiling = 3f, stretch = 1f,
                normal = 0.2f, roughVariation = 0.2f, cavity = 0.5f, rim = 0.5f, emission = 0.12f } },
            { "Water", new Surface { color = new Color(0.1f, 0.5f, 0.85f, 0.7f), roughness = 0.08f, tiling = 0.8f, stretch = 1f,
                normal = 0.15f, translucency = 0.8f, rim = 0.6f, emission = 0.45f, water = true } },
            { "HandleRed", Plain(0.72f, 0.2f, 0.17f, 0.5f, 0.1f) },
            { "HandleBlue", Plain(0.2f, 0.36f, 0.58f, 0.5f, 0.1f) },
            { "DialFace", new Surface { color = new Color(0.95f, 0.95f, 0.92f), roughness = 0.55f, tiling = 1f, stretch = 1f, emission = 0.12f } },
            { "Torn", new Surface { color = new Color(0.42f, 0.09f, 0.075f), roughness = 0.8f, tiling = 3f, stretch = 1f,
                normal = 0.25f, roughVariation = 0.1f, cavity = 0.3f, rim = 0.2f, emission = 0.3f } },
            { "Selected", Signal(1f, 0.68f, 0.05f, 0.7f, 1f) },
            { "Warning", Signal(1f, 0.4f, 0.06f, 0.6f, 0f) },
            { "Error", Signal(0.95f, 0.13f, 0.09f, 0.8f, 0f) },
            { "Flow", Signal(0.12f, 0.68f, 1f, 1.3f, 0f) },
        };

        private static Surface Metal(float r, float g, float b, float roughness, float normal, float stretch) => new Surface
        {
            color = new Color(r, g, b), metallic = 1f, roughness = roughness, tiling = 2f, stretch = stretch, normal = normal,
            roughVariation = roughness * 0.35f, cavity = 0.2f, rim = 0.45f, emission = 0.03f
        };

        private static Surface Plain(float r, float g, float b, float roughness, float translucency) => new Surface
        {
            color = new Color(r, g, b), roughness = roughness, tiling = 2f, stretch = 1f, normal = 0.025f,
            roughVariation = 0.1f, cavity = 0.15f, translucency = translucency, rim = 0.3f, emission = 0.03f
        };

        private static Surface Signal(float r, float g, float b, float emission, float highlight) => new Surface
        {
            color = new Color(r, g, b), roughness = 0.5f, tiling = 1f, stretch = 1f, rim = 0.2f, emission = emission, highlight = highlight
        };

        private static readonly Dictionary<string, Material> Cache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Shared material for a website material or a visual role. Longer website names such as
        /// "Galvanized Steel" match on the word they contain; anything unknown is PVC.
        /// Never modify the result; tint renderers with a MaterialPropertyBlock.
        /// </summary>
        public static Material Get(string materialName)
        {
            string requested = string.IsNullOrWhiteSpace(materialName) ? DefaultName : materialName;
            if (Cache.TryGetValue(requested, out Material cached) && cached != null) return cached;

            string resolved = Resolve(requested);
            if (!Cache.TryGetValue(resolved, out Material material) || material == null)
            {
                Shader shader = Application.isPlaying ? PipeLabGraphics.PartShader : null;
                material = shader != null ? CreateSurface(resolved, shader) : Resources.Load<Material>(ResourceFolder + resolved);
                if (material == null) material = CreateFallback(resolved);
                Cache[resolved] = material;
            }
            Cache[requested] = material;
            return material;
        }

        // Scene diameters for DN15, DN20, DN25, DN40 and DN50 (0.25 times the website's variant scales).
        private static readonly float[] VisualDiameters = { 0.18f, 0.215f, 0.25f, 0.31f, 0.35f };

        /// <summary>
        /// Scene diameter for a stored one. The website stores the real bore in metres (DN25 is 0.025)
        /// and draws it sub-linearly, as in its materials.ts; older values above 0.1 mean DN25.
        /// A result can safely be passed in again, so callers need not know who converted it.
        /// </summary>
        public static float VisualDiameter(float diameter)
        {
            if (!(diameter > 0f)) return VisualDiameters[2];
            if (diameter > 0.1f)
            {
                foreach (float size in VisualDiameters)
                    if (Mathf.Abs(size - diameter) < 0.0005f) return size;
                return VisualDiameters[2];
            }
            return VisualDiameters[diameter < 0.0175f ? 0 : diameter < 0.0225f ? 1 : diameter < 0.0325f ? 2 : diameter < 0.045f ? 3 : 4];
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => Cache.Clear();

        private static string Resolve(string name)
        {
            foreach (string key in Specs.Keys)
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return key;
            foreach (string key in Specs.Keys)
                if (name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0) return key;
            if (name.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("metal", StringComparison.OrdinalIgnoreCase) >= 0) return "Steel";
            if (name.IndexOf("bronze", StringComparison.OrdinalIgnoreCase) >= 0) return "Brass";
            return DefaultName;
        }

        private static Material CreateSurface(string name, Shader shader)
        {
            Surface surface = Surfaces[name];
            var material = new Material(shader) { name = name, enableInstancing = true };
            material.SetColor("_Color", surface.color);
            Color emission = surface.color.linear * surface.emission;
            emission.a = surface.highlight;
            material.SetColor("_EmissiveColor", emission);
            material.SetFloat("_Metallic", surface.metallic);
            material.SetFloat("_Roughness", surface.roughness);
            material.SetFloat("_DetailTiling", surface.tiling);
            material.SetFloat("_DetailStretch", surface.stretch);
            material.SetFloat("_NormalStrength", surface.normal);
            material.SetFloat("_RoughVariation", surface.roughVariation);
            material.SetFloat("_Cavity", surface.cavity);
            material.SetFloat("_Translucency", surface.translucency);
            material.SetFloat("_Rim", surface.rim);
            if (surface.water) material.EnableKeyword("PIPELAB_WATER");
            bool transparent = surface.color.a < 1f;
            if (transparent)
            {
                material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_ZWrite", 0f);
                // Drawn after the image effect, so it has to map its own tones.
                material.SetFloat("_ToneInShader", 1f);
                material.SetOverrideTag("RenderType", "Transparent");
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            // Glass must not darken what it covers, and marks and moving water are light, not objects.
            if (transparent || surface.emission >= 0.5f) material.SetShaderPassEnabled("ShadowCaster", false);
            return material;
        }

        private static Material CreateFallback(string name)
        {
            Spec spec = Specs[name];
            Shader shader = Shader.Find("Mixed Reality Toolkit/Standard");
            if (shader == null) shader = Shader.Find("Standard");
            var material = new Material(shader) { name = name, color = spec.color, enableInstancing = true };
            SetFloat(material, "_Metallic", spec.metallic);
            SetFloat(material, "_Smoothness", spec.smoothness);
            SetFloat(material, "_Glossiness", spec.smoothness);
            Color emission = spec.color.linear * spec.emission;
            emission.a = 1f;
            if (material.HasProperty("_EmissiveColor")) material.SetColor("_EmissiveColor", emission);
            if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", emission);
            material.EnableKeyword("_EMISSION");
            if (spec.rim > 0f && material.HasProperty("_RimColor"))
            {
                material.SetColor("_RimColor", spec.color * spec.rim);
                material.SetFloat("_RimPower", 2.5f);
                material.EnableKeyword("_RIM_LIGHT");
            }
            if (spec.color.a < 1f)
            {
                SetFloat(material, "_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                SetFloat(material, "_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                SetFloat(material, "_ZWrite", 0f);
                material.EnableKeyword("_ALPHABLEND_ON");
                material.SetOverrideTag("RenderType", "Transparent");
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            return material;
        }

        private static void SetFloat(Material material, string property, float value)
        {
            if (material.HasProperty(property)) material.SetFloat(property, value);
        }
    }
}
