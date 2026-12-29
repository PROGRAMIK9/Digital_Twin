using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// Pressure gauge like the one on the website: an arc that fills with the pressure, the number in
    /// the middle, and a thin red line that starts at the weakest part's limit. It only updates while
    /// the arc is moving.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PipeLabDial : MonoBehaviour
    {
        private const float EaseRate = 9f;

        private float maximum;
        private float target;
        private float shown;
        private PipeLabDialTrack track;
        private PipeLabDialValue arc;
        private TextMeshProUGUI number;

        internal static PipeLabDial Create(Transform parent, Vector2 position, float diameter, float maximum)
        {
            RectTransform root = PipeLabUiTheme.Group(parent, "Pressure dial", position, Vector2.one * diameter);
            var dial = root.gameObject.AddComponent<PipeLabDial>();
            dial.Build(root, diameter, maximum);
            return dial;
        }

        /// <summary>Null means there is no reading.</summary>
        internal void SetValue(float? value)
        {
            target = Mathf.Clamp(value ?? 0f, 0f, maximum);
            number.text = value.HasValue ? value.Value.ToString("0.#", CultureInfo.InvariantCulture) : "\u2212";
            enabled = !Mathf.Approximately(shown, target);
        }

        /// <summary>Start of the red line. Null or a value beyond the scale hides it.</summary>
        internal void SetLimit(float? limit)
        {
            float share = limit.HasValue ? Mathf.Clamp01(limit.Value / maximum) : 1f;
            track.SetLimit(share);
            arc.SetLimit(share);
        }

        private void Update()
        {
            shown = Mathf.Lerp(shown, target, 1f - Mathf.Exp(-EaseRate * Time.unscaledDeltaTime));
            if (Mathf.Abs(shown - target) < maximum * 0.0005f)
            {
                shown = target;
                enabled = false;
            }
            arc.SetShare(shown / maximum);
        }

        private void Build(RectTransform root, float diameter, float max)
        {
            maximum = max;
            track = Layer<PipeLabDialTrack>(root, "Track");
            arc = Layer<PipeLabDialValue>(root, "Value");
            number = AddText(root, diameter, new Vector2(0f, diameter * 0.02f), new Vector2(diameter * 0.62f, 30f), "\u2212", 26f, PipeLabUiTheme.Text);
            AddText(root, diameter, new Vector2(0f, -diameter * 0.17f), new Vector2(40f, 13f), "PSI", 10f, PipeLabUiTheme.TextMuted);
            AddText(root, diameter, new Vector2(-diameter * 0.275f, -diameter * 0.41f), new Vector2(24f, 12f), "0", 9f, PipeLabUiTheme.TextMuted);
            AddText(root, diameter, new Vector2(diameter * 0.275f, -diameter * 0.41f), new Vector2(24f, 12f),
                max.ToString("0", CultureInfo.InvariantCulture), 9f, PipeLabUiTheme.TextMuted);
            enabled = false;
        }

        private static TextMeshProUGUI AddText(Transform root, float diameter, Vector2 centre, Vector2 size, string text, float fontSize, Color color)
        {
            var corner = new Vector2(diameter * 0.5f + centre.x - size.x * 0.5f, diameter * 0.5f - centre.y - size.y * 0.5f);
            return PipeLabUiTheme.Label(root, "Mark " + text, text, corner, size, fontSize, color, TextAlignmentOptions.Center);
        }

        private static T Layer<T>(Transform parent, string name) where T : MaskableGraphic
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            PipeLabUiTheme.Stretch(rect);
            var graphic = rect.gameObject.AddComponent<T>();
            graphic.raycastTarget = false;
            return graphic;
        }
    }

    /// <summary>The still parts of the gauge. Rebuilt only when the limit moves.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class PipeLabDialTrack : MaskableGraphic
    {
        private float limit = 1f;

        internal void SetLimit(float share)
        {
            if (Mathf.Approximately(share, limit)) return;
            limit = share;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect rect = rectTransform.rect;
            float radius = Mathf.Min(rect.width, rect.height) * 0.5f;
            PipeLabDialMesh.Arc(vh, rect.center, 0f, 1f, radius * PipeLabDialMesh.ArcInner, radius * PipeLabDialMesh.ArcOuter,
                PipeLabUiTheme.SurfaceHover, PipeLabUiTheme.SurfaceHover);
            if (limit < 0.999f)
                PipeLabDialMesh.Arc(vh, rect.center, limit, 1f, radius * 0.935f, radius * 0.98f, PipeLabUiTheme.Fault, PipeLabUiTheme.Fault);
        }
    }

    /// <summary>The filled part of the gauge: blue, or red above the weakest part's limit.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class PipeLabDialValue : MaskableGraphic
    {
        private float share;
        private float limit = 1f;

        internal void SetShare(float value)
        {
            if (Mathf.Approximately(share, value)) return;
            share = value;
            SetVerticesDirty();
        }

        internal void SetLimit(float value)
        {
            if (Mathf.Approximately(limit, value)) return;
            limit = value;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (share < 0.002f) return;
            Rect rect = rectTransform.rect;
            float radius = Mathf.Min(rect.width, rect.height) * 0.5f;
            bool over = share > limit + 0.0005f;
            Color start = over ? PipeLabUiTheme.Fault : PipeLabUiTheme.WaterDeep;
            Color end = over ? PipeLabUiTheme.Fault : Color.Lerp(PipeLabUiTheme.WaterDeep, PipeLabUiTheme.Water, share);
            PipeLabDialMesh.Arc(vh, rect.center, 0f, share, radius * PipeLabDialMesh.ArcInner, radius * PipeLabDialMesh.ArcOuter, start, end);
        }
    }

    /// <summary>Small mesh helpers. Angles are degrees clockwise from straight up.</summary>
    internal static class PipeLabDialMesh
    {
        internal const float ArcInner = 0.70f;
        internal const float ArcOuter = 0.87f;

        private const float DegreesPerSegment = 5f;
        private const float Soft = 0.4f;   // width of the smoothed edge

        /// <summary>Three quarters of a turn, with zero at the lower left.</summary>
        internal static float Angle(float share) => -135f + Mathf.Clamp01(share) * 270f;

        internal static Vector2 Direction(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
        }

        private static void Ring(VertexHelper vh, Vector2 centre, float from, float to, float inner, float outer,
            Color32 innerColor, Color32 outerColor, float step)
        {
            int segments = Mathf.Max(1, Mathf.CeilToInt((to - from) / step));
            Vector2 previous = Direction(from);
            for (int i = 1; i <= segments; i++)
            {
                Vector2 next = Direction(Mathf.Lerp(from, to, i / (float)segments));
                Quad(vh, centre + previous * inner, centre + previous * outer, centre + next * outer, centre + next * inner,
                    innerColor, outerColor, outerColor, innerColor);
                previous = next;
            }
        }

        /// <summary>Part of the gauge's sweep with round ends and smoothed edges. Shares run from 0 to 1.</summary>
        internal static void Arc(VertexHelper vh, Vector2 centre, float from, float to, float inner, float outer, Color start, Color end)
        {
            float first = Angle(from), last = Angle(to);
            float half = (outer - inner) * 0.5f, middle = inner + half;
            int segments = Mathf.Max(1, Mathf.CeilToInt((last - first) / DegreesPerSegment));
            for (int i = 0; i < segments; i++)
            {
                float a = i / (float)segments, b = (i + 1f) / segments;
                Vector2 u = Direction(Mathf.Lerp(first, last, a)), v = Direction(Mathf.Lerp(first, last, b));
                Color ca = Color.Lerp(start, end, a), cb = Color.Lerp(start, end, b);
                Color clearA = Clear(ca), clearB = Clear(cb);
                Quad(vh, centre + u * inner, centre + u * outer, centre + v * outer, centre + v * inner, ca, ca, cb, cb);
                Quad(vh, centre + u * outer, centre + u * (outer + Soft), centre + v * (outer + Soft), centre + v * outer, ca, clearA, clearB, cb);
                Quad(vh, centre + u * (inner - Soft), centre + u * inner, centre + v * inner, centre + v * (inner - Soft), clearA, ca, cb, clearB);
            }
            Cap(vh, centre + Direction(first) * middle, first - 180f, half, start);
            Cap(vh, centre + Direction(last) * middle, last, half, end);
        }

        private static void Cap(VertexHelper vh, Vector2 centre, float from, float radius, Color color)
        {
            const float step = 15f;
            Ring(vh, centre, from, from + 180f, 0f, radius, color, color, step);
            Ring(vh, centre, from, from + 180f, radius, radius + Soft, color, Clear(color), step);
        }

        private static Color Clear(Color color)
        {
            color.a = 0f;
            return color;
        }

        internal static void Quad(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Color32 colorA, Color32 colorB, Color32 colorC, Color32 colorD)
        {
            int first = vh.currentVertCount;
            vh.AddVert(a, colorA, Vector4.zero);
            vh.AddVert(b, colorB, Vector4.zero);
            vh.AddVert(c, colorC, Vector4.zero);
            vh.AddVert(d, colorD, Vector4.zero);
            vh.AddTriangle(first, first + 1, first + 2);
            vh.AddTriangle(first, first + 2, first + 3);
        }
    }
}
