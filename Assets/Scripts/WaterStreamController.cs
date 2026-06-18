using UnityEngine;

public class WaterStreamController : MonoBehaviour
{
    private Material waterMaterial;
    private float currentOffset = 0f;

    [Header("Current Status")]
    public float activeFlowRate = 0f;
    public float maxFlowRate = 100f;

    // --- THE COLOR TARGETS ---
    // Pure white and completely transparent (so it shows the empty pipe)
    private Color emptyColor = new Color(1f, 1f, 1f, 0f);
    // Deep blue and mostly solid (0.8f alpha) for the rushing water
    private Color waterBlue = new Color(0.12f, 0.56f, 1.0f, 0.8f);

    void Start()
    {
        MeshRenderer rend = GetComponent<MeshRenderer>();
        if (rend == null) { Destroy(this); return; }

        waterMaterial = rend.material;

        // 1. Generate Grayscale Striped Texture
        Texture2D tex = new Texture2D(256, 256);
        Color baseWhite = Color.white;
        Color lightGray = new Color(0.85f, 0.85f, 0.85f, 1f);

        for (int y = 0; y < 256; y++)
        {
            Color rowColor = (y % 32 < 10) ? lightGray : baseWhite;
            for (int x = 0; x < 256; x++)
            {
                tex.SetPixel(x, y, rowColor);
            }
        }
        tex.Apply();
        tex.wrapMode = TextureWrapMode.Repeat;

        if (waterMaterial.HasProperty("_MainTex"))
        {
            waterMaterial.SetTexture("_MainTex", tex);
        }

        // --- MAGIC FIX: Force Material to Transparent Mode via Code ---
        // This guarantees the "emptyColor" fading works without touching the Inspector!
        waterMaterial.SetFloat("_Mode", 2); // 2 = Fade Mode
        waterMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        waterMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        waterMaterial.SetInt("_ZWrite", 0);
        waterMaterial.DisableKeyword("_ALPHATEST_ON");
        waterMaterial.EnableKeyword("_ALPHABLEND_ON");
        waterMaterial.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        waterMaterial.renderQueue = 3000;
    }

    void Update()
    {
        if (waterMaterial == null) return;

        // Calculate percentage of flow (0.0 to 1.0)
        float flowRatio = Mathf.Clamp01(activeFlowRate / maxFlowRate);

        if (activeFlowRate > 0.5f)
        {
            // 1. Animate the stripes (Faster flow = faster animation speed!)
            currentOffset -= flowRatio * Time.deltaTime * 3f;
            if (waterMaterial.HasProperty("_MainTex"))
            {
                waterMaterial.SetTextureOffset("_MainTex", new Vector2(0, currentOffset));
            }

            // 2. Smoothly blend from Invisible White -> Animated Blue
            if (waterMaterial.HasProperty("_Color"))
            {
                Color currentColor = Color.Lerp(emptyColor, waterBlue, flowRatio);
                waterMaterial.SetColor("_Color", currentColor);
            }
        }
        else
        {
            // 3. Flow is off: Lock it to completely invisible white
            if (waterMaterial.HasProperty("_Color"))
            {
                waterMaterial.SetColor("_Color", emptyColor);
            }
        }
    }
}