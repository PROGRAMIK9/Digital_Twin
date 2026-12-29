using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PipeLab.Integration
{
    /// <summary>
    /// One bar per part, in the order the water travels from the tanks. Each bar shows pressure as a
    /// share of that part's own limit, against a solid line at the limit and a dashed one at the
    /// server's warning level. More parts than fit are paged.
    /// </summary>
    internal sealed class PipeLabLoadChart
    {
        /// <summary>The server warns above this share of a part's limit.</summary>
        internal const float WarnAt = 0.82f;
        internal const float Height = 92f;

        private const int MaxBars = 8;
        private const int BarsWhenPaged = 7;
        private const float ScaleWidth = 26f;
        private const float PagerWidth = 36f;
        private const float WidestBar = 60f;
        private const float TrackTop = 8f;
        private const float TrackHeight = 46f;
        private const float TrackWidth = 22f;

        private sealed class Bar
        {
            public PipeLabButton button;
            public RectTransform rect, track;
            public PipeLabBarFill fill;
            public Image mark;
            public TextMeshProUGUI reading, name;
            public string id;
            public bool selected;
            public float width;
        }

        private readonly float width;
        private readonly Action<string> select;
        private readonly Bar[] bars = new Bar[MaxBars];
        private readonly TextMeshProUGUI empty;
        private readonly TextMeshProUGUI pageLabel;
        private readonly Button previousButton;
        private readonly Button nextButton;
        private readonly GameObject scale;
        private readonly RectTransform lines;
        private readonly GameObject pager;

        // Parts joined to a tank come first, then the loose ones.
        private readonly List<PipeLabComponentDto> parts = new List<PipeLabComponentDto>();
        private readonly Dictionary<string, int> depths = new Dictionary<string, int>();
        private readonly Dictionary<string, int> places = new Dictionary<string, int>();
        private readonly Queue<string> queue = new Queue<string>();
        private readonly Comparison<PipeLabComponentDto> byFlow;
        private int joined;
        private bool running;
        private string selectedId;
        private int page;

        internal PipeLabLoadChart(Transform parent, Vector2 position, float chartWidth, Action<string> onSelect)
        {
            width = chartWidth;
            select = onSelect;
            byFlow = CompareFlow;
            RectTransform plate = PipeLabUiTheme.Panel(parent, "Loads", position, new Vector2(width, Height), PipeLabUiTheme.SurfaceRaised);
            empty = PipeLabUiTheme.Label(plate, "Empty", "Each part gets a bar here", Vector2.zero, new Vector2(width, Height),
                PipeLabUiTheme.FontBody, PipeLabUiTheme.TextMuted, TextAlignmentOptions.Center);

            for (int i = 0; i < MaxBars; i++) bars[i] = BuildBar(plate, i);

            RectTransform scaleRect = PipeLabUiTheme.Group(plate, "Scale", Vector2.zero, new Vector2(width, Height));
            scale = scaleRect.gameObject;
            ScaleLabel(scaleRect, "Limit", TrackTop - 1.5f);
            ScaleLabel(scaleRect, "82%", TrackTop + (1f - WarnAt) * TrackHeight + 1.5f);
            lines = PipeLabUiTheme.Group(scaleRect, "Lines", new Vector2(ScaleWidth, TrackTop), new Vector2(width - ScaleWidth, TrackHeight));
            lines.gameObject.AddComponent<PipeLabLimitLines>().raycastTarget = false;

            RectTransform pagerRect = PipeLabUiTheme.Group(plate, "Pages", new Vector2(width - PagerWidth, 0f), new Vector2(PagerWidth, Height));
            pager = pagerRect.gameObject;
            previousButton = PipeLabUiTheme.Button(pagerRect, "Earlier parts", "<", new Vector2(0f, 2f), new Vector2(34f, 34f),
                PipeLabUiTheme.ButtonStyle.Secondary, () => TurnPage(-1));
            pageLabel = PipeLabUiTheme.Label(pagerRect, "Page", string.Empty, new Vector2(0f, 38f), new Vector2(34f, 16f),
                PipeLabUiTheme.FontCaption, PipeLabUiTheme.TextMuted, TextAlignmentOptions.Center);
            nextButton = PipeLabUiTheme.Button(pagerRect, "Later parts", ">", new Vector2(0f, Height - 36f), new Vector2(34f, 34f),
                PipeLabUiTheme.ButtonStyle.Secondary, () => TurnPage(1));
            Draw();
        }

        /// <summary>The joined part with the lowest limit, or null.</summary>
        internal PipeLabComponentDto Weakest { get; private set; }

        /// <summary>The joined part closest to its limit, or null.</summary>
        internal PipeLabComponentDto Hardest { get; private set; }

        internal static float Load(PipeLabComponentDto part) => part.pressure / Mathf.Max(1f, part.max_pressure);

        internal void Show(PipeLabProjectSnapshot project, bool simulated)
        {
            running = simulated;
            Order(project);
            Draw();
        }

        internal void SetSelected(string id)
        {
            if (selectedId == id) return;
            selectedId = id;
            // Bring a part that was selected on the model into view.
            int index = id == null ? -1 : parts.FindIndex(part => part.id == id);
            if (index >= 0 && parts.Count > MaxBars) page = index / BarsWhenPaged;
            Draw();
        }

        private void Order(PipeLabProjectSnapshot project)
        {
            parts.Clear();
            depths.Clear();
            places.Clear();
            queue.Clear();
            joined = 0;
            Weakest = Hardest = null;
            if (project?.components == null) return;

            foreach (PipeLabComponentDto part in project.components)
            {
                if (part == null || string.IsNullOrEmpty(part.id) || places.ContainsKey(part.id)) continue;
                places[part.id] = parts.Count;
                parts.Add(part);
                if (part.type != "tank") continue;
                depths[part.id] = 0;
                queue.Enqueue(part.id);
            }
            while (queue.Count > 0 && project.connections != null)
            {
                string id = queue.Dequeue();
                foreach (PipeLabConnectionDto edge in project.connections)
                {
                    if (edge == null) continue;
                    string other = edge.from_component == id ? edge.to_component : edge.to_component == id ? edge.from_component : null;
                    if (other == null || !places.ContainsKey(other) || depths.ContainsKey(other)) continue;
                    // A joint that does not meet end to end feeds nothing.
                    if (!PipeLabJoints.IsSealed(project, edge)) continue;
                    depths[other] = depths[id] + 1;
                    queue.Enqueue(other);
                }
            }
            parts.Sort(byFlow);
            joined = depths.Count;
            for (int i = 0; i < joined; i++)
            {
                if (Weakest == null || parts[i].max_pressure < Weakest.max_pressure) Weakest = parts[i];
                if (Hardest == null || Load(parts[i]) > Load(Hardest)) Hardest = parts[i];
            }
        }

        private int CompareFlow(PipeLabComponentDto a, PipeLabComponentDto b)
        {
            int depthA = depths.TryGetValue(a.id, out int foundA) ? foundA : int.MaxValue;
            int depthB = depths.TryGetValue(b.id, out int foundB) ? foundB : int.MaxValue;
            return depthA != depthB ? depthA.CompareTo(depthB) : places[a.id].CompareTo(places[b.id]);
        }

        private void TurnPage(int direction)
        {
            page += direction;
            Draw();
        }

        private void Draw()
        {
            bool paged = parts.Count > MaxBars;
            int perPage = paged ? BarsWhenPaged : MaxBars;
            int pages = Mathf.Max(1, (parts.Count + perPage - 1) / perPage);
            page = Mathf.Clamp(page, 0, pages - 1);
            int first = page * perPage;
            int slots = paged ? BarsWhenPaged : Mathf.Max(1, parts.Count);
            float area = width - ScaleWidth - (paged ? PagerWidth + 6f : 4f);
            float slot = Mathf.Min(WidestBar, area / slots);

            for (int i = 0; i < MaxBars; i++)
            {
                int index = first + i;
                bool used = i < perPage && index < parts.Count;
                if (bars[i].rect.gameObject.activeSelf != used) bars[i].rect.gameObject.SetActive(used);
                if (used) DrawBar(bars[i], parts[index], index >= joined, i, slot);
                else bars[i].id = null;
            }

            empty.gameObject.SetActive(parts.Count == 0);
            scale.SetActive(parts.Count > 0);
            pager.SetActive(paged);
            lines.sizeDelta = new Vector2(slots * slot, TrackHeight);
            if (!paged) return;
            previousButton.interactable = page > 0;
            nextButton.interactable = page < pages - 1;
            pageLabel.text = (page + 1) + "/" + pages;
        }

        private void DrawBar(Bar bar, PipeLabComponentDto part, bool loose, int position, float slot)
        {
            bar.id = part.id;
            float barWidth = slot - 2f;
            if (!Mathf.Approximately(bar.width, barWidth))
            {
                bar.width = barWidth;
                PipeLabUiTheme.Place(bar.rect, new Vector2(ScaleWidth + position * slot + 1f, 0f), new Vector2(barWidth, Height));
                PipeLabUiTheme.Place(bar.track, new Vector2((barWidth - TrackWidth) * 0.5f, TrackTop), new Vector2(TrackWidth, TrackHeight));
                PipeLabUiTheme.Place(bar.reading.rectTransform, new Vector2(0f, 55f), new Vector2(barWidth, 13.4f));
                PipeLabUiTheme.Place(bar.name.rectTransform, new Vector2(0f, 68f), new Vector2(barWidth, 20f));
                PipeLabUiTheme.Place(bar.mark.rectTransform, new Vector2(2f, Height - 3f), new Vector2(barWidth - 4f, 3f));
            }

            bool live = running && !loose;
            float load = live ? Load(part) : 0f;
            bool failed = live && (part.burst || part.status == "failed");
            bool warned = live && part.status == "warning";
            if (failed) bar.fill.Show(load, PipeLabUiTheme.Fault, PipeLabUiTheme.Fault);
            else if (warned) bar.fill.Show(load, PipeLabUiTheme.Warning, PipeLabUiTheme.Warning);
            else bar.fill.Show(load, PipeLabUiTheme.WaterDeep, PipeLabUiTheme.Water);
            bar.name.text = string.IsNullOrWhiteSpace(part.name) ? "Part" : part.name;
            bar.reading.text = loose ? "Loose"
                : live && part.burst ? "Burst"
                : live ? Mathf.RoundToInt(load * 100f).ToString(CultureInfo.InvariantCulture) + "%"
                : "Max " + part.max_pressure.ToString("0", CultureInfo.InvariantCulture);

            bool selected = part.id == selectedId;
            if (bar.selected != selected)
            {
                bar.selected = selected;
                // A dark tint and an underline: large bright areas glare on a headset.
                bar.mark.enabled = selected;
                ColorBlock colors = bar.button.colors;
                colors.normalColor = colors.selectedColor = selected ? PipeLabUiTheme.SelectedFill : PipeLabUiTheme.SurfaceRaised;
                bar.button.colors = colors;
            }
            bar.reading.color = failed ? PipeLabUiTheme.Error : warned ? PipeLabUiTheme.Warning
                : loose ? PipeLabUiTheme.TextMuted : PipeLabUiTheme.Text;
        }

        private Bar BuildBar(Transform plate, int index)
        {
            var bar = new Bar();
            bar.button = (PipeLabButton)PipeLabUiTheme.Button(plate, "Load bar " + (index + 1), string.Empty, Vector2.zero,
                new Vector2(PipeLabUiTheme.MinTouchTarget, Height), PipeLabUiTheme.ButtonStyle.Secondary, () => { if (bar.id != null) select(bar.id); });
            bar.rect = (RectTransform)bar.button.transform;
            // The button's own label fades with it when it is disabled.
            bar.name = bar.button.GetComponentInChildren<TextMeshProUGUI>(true);
            bar.name.fontSize = 8.5f;
            bar.name.alignment = TextAlignmentOptions.Top;
            bar.name.enableWordWrapping = true;
            bar.name.lineSpacing = -30f;
            bar.reading = PipeLabUiTheme.Label(bar.rect, "Reading", string.Empty, Vector2.zero, Vector2.one, PipeLabUiTheme.FontCaption,
                PipeLabUiTheme.Text, TextAlignmentOptions.Center);
            // "Max 200" is a little too wide when eight bars share the chart.
            bar.reading.enableAutoSizing = true;
            bar.reading.fontSizeMin = 8f;
            bar.reading.fontSizeMax = PipeLabUiTheme.FontCaption;

            bar.track = PipeLabUiTheme.Group(bar.rect, "Track", Vector2.zero, Vector2.zero);
            BarLayer(bar.track, "Groove").Show(1f, PipeLabUiTheme.Track, PipeLabUiTheme.Track);
            bar.fill = BarLayer(bar.track, "Fill");
            bar.mark = Block(bar.rect, "Selected mark", PipeLabUiTheme.Accent);
            bar.mark.enabled = false;
            return bar;
        }

        private static PipeLabBarFill BarLayer(Transform track, string name)
        {
            RectTransform rect = PipeLabUiTheme.Group(track, name, Vector2.zero, Vector2.zero);
            PipeLabUiTheme.Stretch(rect);
            var layer = rect.gameObject.AddComponent<PipeLabBarFill>();
            layer.raycastTarget = false;
            return layer;
        }

        private static Image Block(Transform parent, string name, Color color)
        {
            RectTransform rect = PipeLabUiTheme.Group(parent, name, Vector2.zero, Vector2.zero);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private static void ScaleLabel(Transform parent, string text, float centre)
        {
            PipeLabUiTheme.Label(parent, "Scale " + text, text, new Vector2(1f, centre - 5f), new Vector2(ScaleWidth - 4f, 10f), 8.5f,
                PipeLabUiTheme.TextMuted, TextAlignmentOptions.Right).overflowMode = TextOverflowModes.Overflow;
        }
    }

    /// <summary>
    /// A rounded bar filled from the bottom. The filled part is cut out of the full rounded shape,
    /// so a low level still follows the corners of its groove without needing a mask.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class PipeLabBarFill : MaskableGraphic
    {
        private const float Corner = 6f;
        private const float Soft = 0.4f;   // width of the smoothed edge
        private const int CornerSteps = 6;

        private float share;
        private Color low = Color.clear, high = Color.clear;

        /// <summary>The colours belong to the bottom and the top of the filled part.</summary>
        internal void Show(float level, Color bottom, Color top)
        {
            level = Mathf.Clamp01(level);
            if (Mathf.Approximately(level, share) && low == bottom && high == top) return;
            share = level;
            low = bottom;
            high = top;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect rect = rectTransform.rect;
            float level = rect.height * share;
            if (level < 0.05f || rect.width <= 0f) return;
            float corner = Mathf.Min(Corner, rect.width * 0.5f, rect.height * 0.5f);

            float previous = 0f;
            for (int i = 1; i <= CornerSteps; i++) Slice(vh, rect, corner, ref previous, corner * Rise(i), level);
            Slice(vh, rect, corner, ref previous, rect.height - corner, level);
            for (int i = CornerSteps - 1; i >= 0; i--) Slice(vh, rect, corner, ref previous, rect.height - corner * Rise(i), level);
        }

        // Steps are close together where the corner curves most.
        private static float Rise(int step) => 1f - Mathf.Cos(step / (float)CornerSteps * Mathf.PI * 0.5f);

        private void Slice(VertexHelper vh, Rect rect, float corner, ref float from, float to, float level)
        {
            float top = Mathf.Min(to, level);
            if (top <= from) return;
            float halfFrom = HalfWidth(rect, corner, from), halfTo = HalfWidth(rect, corner, top);
            float x = rect.center.x, y0 = rect.yMin + from, y1 = rect.yMin + top;
            Color a = Color.Lerp(low, high, from / level), b = Color.Lerp(low, high, top / level);
            Color clearA = a, clearB = b;
            clearA.a = clearB.a = 0f;
            PipeLabDialMesh.Quad(vh, new Vector2(x - halfFrom, y0), new Vector2(x - halfTo, y1), new Vector2(x + halfTo, y1),
                new Vector2(x + halfFrom, y0), a, b, b, a);
            PipeLabDialMesh.Quad(vh, new Vector2(x - halfFrom - Soft, y0), new Vector2(x - halfTo - Soft, y1), new Vector2(x - halfTo, y1),
                new Vector2(x - halfFrom, y0), clearA, clearB, b, a);
            PipeLabDialMesh.Quad(vh, new Vector2(x + halfFrom, y0), new Vector2(x + halfTo, y1), new Vector2(x + halfTo + Soft, y1),
                new Vector2(x + halfFrom + Soft, y0), a, b, clearB, clearA);
            from = top;
        }

        private static float HalfWidth(Rect rect, float corner, float height)
        {
            float into = corner - Mathf.Min(height, rect.height - height);
            float cut = into <= 0f ? 0f : corner - Mathf.Sqrt(Mathf.Max(0f, corner * corner - into * into));
            return rect.width * 0.5f - cut;
        }
    }

    /// <summary>Solid line at the limit and dashed line at the warning level, over the bars.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class PipeLabLimitLines : MaskableGraphic
    {
        private const float Dash = 3.5f;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect rect = rectTransform.rect;
            Line(vh, rect.xMin, rect.xMax, rect.yMax, 0.5f, PipeLabUiTheme.Text);
            float y = rect.yMin + rect.height * PipeLabLoadChart.WarnAt;
            for (float x = rect.xMin; x < rect.xMax; x += Dash * 2f)
                Line(vh, x, Mathf.Min(x + Dash, rect.xMax), y, 0.35f, PipeLabUiTheme.TextMuted);
        }

        private static void Line(VertexHelper vh, float from, float to, float y, float half, Color32 color) =>
            PipeLabDialMesh.Quad(vh, new Vector2(from, y - half), new Vector2(from, y + half), new Vector2(to, y + half), new Vector2(to, y - half),
                color, color, color, color);
    }
}
