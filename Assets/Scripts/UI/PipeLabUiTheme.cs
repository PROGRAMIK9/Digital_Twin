using System;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Input.Utilities;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// Shared look for every PipeLab panel, matching the website's graphite studio. Panels are
    /// opaque and dark with no large bright areas, which is what Microsoft recommends for HoloLens.
    ///
    /// Panels are laid out with 1 canvas pixel = 1 mm, so sizes below are also millimetres when
    /// MakeWorldCanvas is called with widthMetres = sizePixels.x / 1000. Positions passed to the
    /// factories are measured from the parent's top-left corner, X right and Y down.
    /// </summary>
    public static class PipeLabUiTheme
    {
        public enum ButtonStyle { Primary, Secondary, Danger, Selected }

        // Surfaces. A step lighter than on the website: a headset shows near-black as see-through.
        public static readonly Color Surface = Hex("#2B323D");
        public static readonly Color SurfaceRaised = Hex("#3B4452");
        public static readonly Color SurfaceHover = Hex("#4B5667");
        /// <summary>Groove behind a level bar.</summary>
        public static readonly Color Track = Hex("#1B2129");
        public static readonly Color Border = Hex("#8C98AA");
        // Actions
        public static readonly Color Primary = Hex("#2A63E0");
        public static readonly Color PrimaryHover = Hex("#3E76F0");
        public static readonly Color PrimaryPressed = Hex("#2050BD");
        public static readonly Color Danger = Hex("#C8323A");
        public static readonly Color DangerHover = Hex("#DB444B");
        /// <summary>Selection. Text on it must use TextOnAccent.</summary>
        public static readonly Color Accent = Hex("#6EA8FF");
        public static readonly Color AccentHover = Hex("#93BEFF");
        public static readonly Color AccentPressed = Hex("#4F8BEA");
        /// <summary>Quiet fill behind something selected. Normal text is readable on it.</summary>
        public static readonly Color SelectedFill = Hex("#2E4570");
        // Text
        public static readonly Color Text = Hex("#F1F4F8");
        public static readonly Color TextMuted = Hex("#BAC3D1");
        public static readonly Color TextDisabled = Hex("#8D98A8");
        public static readonly Color TextOnAccent = Hex("#10151D");
        // State. These are readable as text; Fault is for filled marks.
        public static readonly Color Good = Hex("#4FD39A");
        public static readonly Color Warning = Hex("#FFBE55");
        public static readonly Color Error = Hex("#FF9A9A");
        public static readonly Color Fault = Hex("#F0555A");
        // Water, from deep to shallow
        public static readonly Color Water = Hex("#5CC4FF");
        public static readonly Color WaterDeep = Hex("#2F7DF6");

        // Type scale, millimetres
        public const float FontTitle = 18f;
        public const float FontValue = 16f;
        public const float FontBody = 12f;
        public const float FontCaption = 10f;
        /// <summary>Height of one line of Geist, with a little to spare, as a share of the font size.</summary>
        private const float LineHeight = 1.32f;
        // Spacing, millimetres
        public const float Padding = 10f;
        public const float Gap = 8f;
        public const float MinTouchTarget = 32f;
        public const float ControlHeight = 36f;
        public const float CornerRadius = 9f;
        /// <summary>Corners of a whole panel.</summary>
        public const float CardRadius = 16f;

        private const int SpriteSize = 64;
        private const int SpriteRadius = 24;
        private static Sprite roundedSprite;
        private const string FontResource = "PipeLab/Fonts/Geist-SemiBold";
        private static TMP_FontAsset font;
        private static bool usingGeist;

        /// <summary>Geist SemiBold, as on the website, or TextMeshPro's own font if it cannot be loaded.</summary>
        public static TMP_FontAsset Font
        {
            get
            {
                if (font != null) return font;
                TMP_FontAsset standard = TMP_Settings.defaultFontAsset;
                if (standard == null) standard = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
                font = CreateGeist(standard);
                usingGeist = font != null;
                if (font == null) font = standard;
                return font;
            }
        }

        private static TMP_FontAsset CreateGeist(TMP_FontAsset fallback)
        {
            try
            {
                var source = Resources.Load<Font>(FontResource);
                if (source == null) return null;
                TMP_FontAsset asset = TMP_FontAsset.CreateFontAsset(source, 72, 8, GlyphRenderMode.SDFAA, 1024, 1024);
                if (asset == null) return null;
                // Drawn once here, so no panel has to wait for its letters later.
                var characters = new System.Text.StringBuilder("\u00B0\u00D7\u2212\u2026");
                for (char c = ' '; c <= '~'; c++) characters.Append(c);
                if (!asset.TryAddCharacters(characters.ToString(), out string missing))
                {
                    Debug.LogWarning("PipeLab: Geist could not supply \"" + missing + "\", so the panels use the standard font.");
                    return null;
                }
                asset.name = "Geist SemiBold (runtime)";
                // Project and part names can hold letters that Geist lacks.
                if (fallback != null) asset.fallbackFontAssetTable = new List<TMP_FontAsset> { fallback };
                asset.hideFlags = asset.material.hideFlags = HideFlags.HideAndDontSave;
                foreach (Texture2D atlas in asset.atlasTextures) if (atlas != null) atlas.hideFlags = HideFlags.HideAndDontSave;
                return asset;
            }
            catch (Exception error)
            {
                Debug.LogWarning("PipeLab: the panels use the standard font. " + error.Message);
                return null;
            }
        }

        /// <summary>Rounded rectangle sprite, sliced so it can be used at any size.</summary>
        public static Sprite RoundedSprite
        {
            get
            {
                if (roundedSprite != null) return roundedSprite;
                var texture = new Texture2D(SpriteSize, SpriteSize, TextureFormat.RGBA32, false)
                {
                    name = "PipeLab rounded rect",
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                var pixels = new Color32[SpriteSize * SpriteSize];
                float half = SpriteSize * 0.5f;
                for (int y = 0; y < SpriteSize; y++)
                    for (int x = 0; x < SpriteSize; x++)
                    {
                        float dx = Mathf.Max(Mathf.Abs(x + 0.5f - half) - (half - SpriteRadius), 0f);
                        float dy = Mathf.Max(Mathf.Abs(y + 0.5f - half) - (half - SpriteRadius), 0f);
                        float coverage = Mathf.Clamp01(SpriteRadius - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                        pixels[y * SpriteSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(coverage * 255f));
                    }
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                roundedSprite = Sprite.Create(texture, new Rect(0f, 0f, SpriteSize, SpriteSize), Vector2.one * 0.5f, 100f,
                    0, SpriteMeshType.FullRect, Vector4.one * SpriteRadius);
                roundedSprite.name = texture.name;
                roundedSprite.hideFlags = HideFlags.HideAndDontSave;
                return roundedSprite;
            }
        }

        /// <summary>
        /// Turns a canvas into a world-space panel that works with hand touch, hand rays and the mouse.
        /// Call it once MRTK is initialised, e.g. from Awake or Start after the scene has loaded.
        /// </summary>
        public static void MakeWorldCanvas(Canvas canvas, Vector2 sizePixels, float widthMetres)
        {
            if (canvas == null) throw new ArgumentNullException(nameof(canvas));
            canvas.renderMode = RenderMode.WorldSpace;
            var rect = (RectTransform)canvas.transform;
            // MRTK measures touch distance from the centre, so the pivot has to stay there.
            rect.pivot = Vector2.one * 0.5f;
            rect.sizeDelta = sizePixels;
            rect.localScale = Vector3.one * (widthMetres / Mathf.Max(1f, sizePixels.x));

            GameObject target = canvas.gameObject;
            if (target.GetComponent<GraphicRaycaster>() == null) target.AddComponent<GraphicRaycaster>();
            if (CoreServices.InputSystem != null)
            {
                canvas.worldCamera = null; // CanvasUtility assigns MRTK's UI raycast camera in Start.
                if (target.GetComponent<CanvasUtility>() == null) target.AddComponent<CanvasUtility>();
                var touchable = target.GetComponent<NearInteractionTouchableUnityUI>();
                if (touchable == null) touchable = target.AddComponent<NearInteractionTouchableUnityUI>();
                touchable.EventsToReceive = TouchableEventType.Pointer;
            }
            else if (canvas.worldCamera == null)
            {
                canvas.worldCamera = Camera.main;
            }
        }

        /// <summary>Positions a rect by its top-left corner inside its parent.</summary>
        public static void Place(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(position.x, -position.y);
            rect.sizeDelta = size;
        }

        /// <summary>Makes a rect fill its parent.</summary>
        public static void Stretch(RectTransform rect, float inset = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = Vector2.one * 0.5f;
            rect.offsetMin = Vector2.one * inset;
            rect.offsetMax = Vector2.one * -inset;
        }

        /// <summary>Empty rect for grouping, for example the pages of a panel.</summary>
        public static RectTransform Group(Transform parent, string name, Vector2 position, Vector2 size)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            Place(rect, position, size);
            return rect;
        }

        /// <summary>Rounded surface. Its Image blocks rays, so pointers do not reach parts behind it.</summary>
        public static RectTransform Panel(Transform parent, string name, Vector2 position, Vector2 size, Color color)
        {
            RectTransform rect = Group(parent, name, position, size);
            AddRounded(rect.gameObject, color, CornerRadius);
            return rect;
        }

        /// <summary>Panel with a border, which keeps its edge visible on an additive display.</summary>
        public static RectTransform BorderedPanel(Transform parent, string name, Vector2 position, Vector2 size, Color color,
            float radius = CornerRadius, float borderWidth = 0.7f)
        {
            RectTransform outer = Group(parent, name, position, size);
            AddRounded(outer.gameObject, Border, radius);
            var inner = (RectTransform)new GameObject("Fill", typeof(RectTransform)).transform;
            inner.SetParent(outer, false);
            Stretch(inner, borderWidth);
            AddRounded(inner.gameObject, color, radius - borderWidth).raycastTarget = false;
            return outer;
        }

        public static TextMeshProUGUI Label(Transform parent, string name, string text, Vector2 position, Vector2 size,
            float fontSize, Color color, TextAlignmentOptions alignment = TextAlignmentOptions.Left)
        {
            // TextMeshPro drops a line that is taller than its box. Growing evenly keeps the text in place.
            float missing = size.y > 0f ? Mathf.Max(0f, fontSize * LineHeight - size.y) : 0f;
            RectTransform rect = Group(parent, name, position - new Vector2(0f, missing * 0.5f), size + new Vector2(0f, missing));
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = Font;
            // Geist is already semibold; thin strokes are hard to read on a headset.
            label.fontStyle = usingGeist ? FontStyles.Normal : FontStyles.Bold;
            label.richText = false;
            label.fontSize = fontSize;
            label.color = color;
            label.alignment = alignment;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        /// <summary>Button whose text is its first TextMeshProUGUI child. Sizes under 32 mm are raised to 32 mm.</summary>
        public static Button Button(Transform parent, string name, string text, Vector2 position, Vector2 size,
            ButtonStyle style, UnityAction onClick)
        {
            size = Vector2.Max(size, Vector2.one * MinTouchTarget);
            RectTransform rect = Panel(parent, name, position, size, Color.white);
            var button = rect.gameObject.AddComponent<PipeLabButton>();
            button.targetGraphic = rect.GetComponent<Image>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onClick != null) button.onClick.AddListener(onClick);

            TextMeshProUGUI label = Label(rect, "Label", text, Vector2.zero, size, FontBody, Text, TextAlignmentOptions.Center);
            Stretch(label.rectTransform, 2f);
            button.SetLabel(label);
            SetButtonStyle(button, style);
            return button;
        }

        public static void SetButtonStyle(Button button, ButtonStyle style)
        {
            Color normal, hover, pressed;
            switch (style)
            {
                case ButtonStyle.Primary: normal = Primary; hover = PrimaryHover; pressed = PrimaryPressed; break;
                case ButtonStyle.Danger: normal = Danger; hover = DangerHover; pressed = Color.Lerp(Danger, Color.black, 0.25f); break;
                case ButtonStyle.Selected: normal = Accent; hover = AccentHover; pressed = AccentPressed; break;
                default: normal = SurfaceRaised; hover = SurfaceHover; pressed = Primary; break;
            }
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = colors.selectedColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = pressed;
            colors.disabledColor = Color.Lerp(Surface, normal, 0.35f);
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            if (button is PipeLabButton own) own.SetTextColor(style == ButtonStyle.Selected ? TextOnAccent : Text);
        }

        /// <summary>Horizontal slider with a 32 mm tall grab area.</summary>
        public static Slider Slider(Transform parent, string name, Vector2 position, Vector2 size, float min, float max)
        {
            const float knob = 22f;
            size.y = Mathf.Max(size.y, MinTouchTarget);
            RectTransform root = Group(parent, name, position, size);
            var hitArea = root.gameObject.AddComponent<Image>();
            hitArea.color = Color.clear;

            var track = (RectTransform)new GameObject("Track", typeof(RectTransform)).transform;
            track.SetParent(root, false);
            CentreStrip(track, knob * 0.5f, 6f);
            AddRounded(track.gameObject, SurfaceRaised, 3f).raycastTarget = false;

            var fill = (RectTransform)new GameObject("Fill", typeof(RectTransform)).transform;
            fill.SetParent(track, false);
            fill.sizeDelta = Vector2.zero;
            AddRounded(fill.gameObject, Water, 3f).raycastTarget = false;

            var slideArea = (RectTransform)new GameObject("Handle area", typeof(RectTransform)).transform;
            slideArea.SetParent(root, false);
            CentreStrip(slideArea, knob * 0.5f, knob);
            var handle = (RectTransform)new GameObject("Handle", typeof(RectTransform)).transform;
            handle.SetParent(slideArea, false);
            handle.sizeDelta = new Vector2(knob, 0f);
            Image handleImage = AddRounded(handle.gameObject, Color.white, knob * 0.5f);

            var slider = root.gameObject.AddComponent<Slider>();
            slider.navigation = new Navigation { mode = Navigation.Mode.None };
            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handleImage;
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = colors.selectedColor = Text;
            colors.highlightedColor = Water;
            colors.pressedColor = Accent;
            colors.disabledColor = new Color(TextMuted.r, TextMuted.g, TextMuted.b, 0.5f);
            slider.colors = colors;
            slider.minValue = min;
            slider.maxValue = max;
            return slider;
        }

        /// <summary>
        /// Text entry. TMP opens the HoloLens system keyboard by itself on Unity 2019.3 and later,
        /// and takes normal key input on desktop.
        /// </summary>
        public static TMP_InputField InputField(Transform parent, string name, string placeholder, Vector2 position, Vector2 size)
        {
            size.y = Mathf.Max(size.y, MinTouchTarget);
            RectTransform root = BorderedPanel(parent, name, position, size, SurfaceRaised);

            var viewport = (RectTransform)new GameObject("Text area", typeof(RectTransform), typeof(RectMask2D)).transform;
            viewport.SetParent(root, false);
            Stretch(viewport);
            viewport.offsetMin = new Vector2(8f, 4f);
            viewport.offsetMax = new Vector2(-8f, -4f);

            TextMeshProUGUI hint = Label(viewport, "Placeholder", placeholder, Vector2.zero, size, FontBody, TextMuted);
            Stretch(hint.rectTransform);
            TextMeshProUGUI value = Label(viewport, "Text", string.Empty, Vector2.zero, size, FontBody, Text);
            value.overflowMode = TextOverflowModes.Overflow;
            Stretch(value.rectTransform);

            var field = root.gameObject.AddComponent<TMP_InputField>();
            field.targetGraphic = root.GetComponent<Image>();
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.textViewport = viewport;
            field.textComponent = value;
            field.placeholder = hint;
            field.fontAsset = Font;
            field.pointSize = FontBody;
            field.richText = false;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.customCaretColor = true;
            field.caretColor = Accent;
            field.caretWidth = 1;
            field.selectionColor = new Color(Primary.r, Primary.g, Primary.b, 0.8f);
            return field;
        }

        private static void CentreStrip(RectTransform rect, float sideInset, float height)
        {
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = Vector2.one * 0.5f;
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(-2f * sideInset, height);
        }

        private static Image AddRounded(GameObject target, Color color, float radius)
        {
            var image = target.AddComponent<Image>();
            image.sprite = RoundedSprite;
            image.type = Image.Type.Sliced;
            // Sliced borders are radius pixels wide at multiplier 1 (sprite and canvas both use 100 ppu).
            image.pixelsPerUnitMultiplier = SpriteRadius / Mathf.Max(0.5f, radius);
            image.color = color;
            return image;
        }

        private static Color Hex(string value) => ColorUtility.TryParseHtmlString(value, out Color color) ? color : Color.magenta;
    }

    /// <summary>Reports when a press on a control ends, so values are sent once and not on every tick.</summary>
    [DisallowMultipleComponent]
    public sealed class PipeLabReleaseNotifier : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public event Action Released;
        public bool Held { get; private set; }

        public void OnPointerDown(PointerEventData eventData) => Held = true;

        public void OnPointerUp(PointerEventData eventData) => Release();

        // The pointer-up event never arrives if the control is hidden mid-drag.
        private void OnDisable() => Release();

        private void Release()
        {
            if (!Held) return;
            Held = false;
            Released?.Invoke();
        }
    }
}
