using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

internal sealed partial class LivePlaybackInfo
{
    private readonly TabControl performanceTabs = new TabControl();
    private readonly ListView renderStages = new ListView();
    private readonly HistoryChart renderChart = new HistoryChart(AccentColor, Milliseconds, false);
    private readonly HistoryChart cacheDuration = new HistoryChart(Color.FromArgb(117, 212, 195), Seconds, true);
    private readonly HistoryChart cacheRate = new HistoryChart(AccentColor, BytesPerSecond, true);
    private readonly HistoryChart cacheSize = new HistoryChart(Color.FromArgb(231, 194, 131), Bytes, true);
    private bool updatingStages;
    private bool sizingStageColumns;

    private sealed class PerformanceSnapshot
    {
        public RenderPass[] Render { get; set; }
        public CachePoint[] Cache { get; set; }
    }

    private sealed class RenderPass
    {
        public string Kind { get; set; }
        public int Index { get; set; }
        public string Name { get; set; }
        public double? Last { get; set; }
        public double? Avg { get; set; }
        public double? Peak { get; set; }
        public double[] Samples { get; set; }

        internal string Label { get { return Kind == "redraw" ? "重繪" : "新畫面"; } }

        internal bool Matches(RenderPass other)
        {
            return other != null && Kind == other.Kind && Index == other.Index && Name == other.Name;
        }
    }

    private sealed class CachePoint
    {
        public double Time { get; set; }
        public double? Seconds { get; set; }
        public double? BytesPerSecond { get; set; }
        public double? Bytes { get; set; }
    }

    private struct ChartPoint
    {
        internal readonly double X;
        internal readonly double? Value;

        internal ChartPoint(double x, double? value)
        {
            X = x;
            Value = value;
        }
    }

    private void AddPerformancePages(TabPage parent, ListView overview)
    {
        ConfigureTabs(performanceTabs, "效能資訊分類");
        performanceTabs.TabPages.Add(PerformancePage("overview", "總覽", overview));

        renderStages.Dock = DockStyle.Fill;
        renderStages.View = View.Details;
        renderStages.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        renderStages.BorderStyle = BorderStyle.None;
        renderStages.BackColor = PageColor;
        renderStages.ForeColor = TextColor;
        renderStages.FullRowSelect = true;
        renderStages.MultiSelect = false;
        renderStages.HideSelection = false;
        renderStages.ShowItemToolTips = true;
        renderStages.AccessibleName = "渲染階段時間";
        renderStages.ContextMenuStrip = copyMenu;
        renderStages.Columns.Add("類型");
        renderStages.Columns.Add("渲染階段");
        foreach (string label in new[] { "最近 ms", "平均 ms", "峰值 ms" })
            renderStages.Columns.Add(label, 70, HorizontalAlignment.Right);
        renderStages.ClientSizeChanged += delegate { SizeStageColumns(); };
        renderStages.SelectedIndexChanged += delegate { if (!updatingStages) ShowStageChart(); };

        var render = new TableLayoutPanel { ColumnCount = 1, RowCount = 2 };
        render.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        render.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        renderChart.Dock = DockStyle.Fill;
        renderChart.Margin = new Padding(0, 6, 0, 0);
        renderChart.ContextMenuStrip = copyMenu;
        render.Controls.Add(renderStages, 0, 0);
        render.Controls.Add(renderChart, 0, 1);
        performanceTabs.TabPages.Add(PerformancePage("render", "渲染", ScrollablePerformanceView(render, 250)));

        var cache = new TableLayoutPanel { ColumnCount = 1, RowCount = 3 };
        var charts = new[] { cacheDuration, cacheRate, cacheSize };
        for (int i = 0; i < charts.Length; i++)
        {
            cache.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / charts.Length));
            var chart = charts[i];
            chart.Dock = DockStyle.Fill;
            chart.Margin = new Padding(0, 0, 0, i == charts.Length - 1 ? 0 : 6);
            chart.ContextMenuStrip = copyMenu;
            cache.Controls.Add(chart, 0, i);
        }
        performanceTabs.TabPages.Add(PerformancePage("cache", "快取", ScrollablePerformanceView(cache, 330)));
        parent.Controls.Add(performanceTabs);
        ShowPerformance(new PerformanceSnapshot());
    }

    private static TabPage PerformancePage(string key, string title, Control content)
    {
        var page = new TabPage(title) { Name = key, BackColor = PageColor, ForeColor = TextColor, Padding = new Padding(6) };
        page.Controls.Add(content);
        return page;
    }

    private static Panel ScrollablePerformanceView(Control content, int minimumHeight)
    {
        var view = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = PageColor };
        content.Dock = DockStyle.Top;
        view.Controls.Add(content);
        bool fitting = false;
        EventHandler fit = delegate {
            if (fitting) return;
            int height = Math.Max(view.ClientSize.Height, minimumHeight * view.DeviceDpi / 96);
            if (content.Height == height) return;
            fitting = true;
            try { content.Height = height; }
            finally { fitting = false; }
        };
        view.ClientSizeChanged += fit;
        view.DpiChangedAfterParent += fit;
        fit(view, EventArgs.Empty);
        return view;
    }

    private void SizeStageColumns()
    {
        if (sizingStageColumns) return;
        int kind = TextRenderer.MeasureText("新畫面", Font).Width + 10;
        int metric = TextRenderer.MeasureText("最近 ms", Font).Width + 10;
        int width = renderStages.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
        int name = Math.Max(40, width - kind - 3 * metric);
        int[] sizes = { kind, name, metric, metric, metric };
        sizingStageColumns = true;
        try
        {
            for (int i = 0; i < sizes.Length; i++)
                if (renderStages.Columns[i].Width != sizes[i]) renderStages.Columns[i].Width = sizes[i];
        }
        finally { sizingStageColumns = false; }
    }

    private void ShowPerformance(PerformanceSnapshot detail)
    {
        var selected = SelectedRenderPass();
        var passes = detail.Render ?? new RenderPass[0];
        updatingStages = true;
        renderStages.BeginUpdate();
        try
        {
            int index = 0, selection = 0;
            foreach (var pass in passes)
            {
                if (pass == null || string.IsNullOrWhiteSpace(pass.Name)) continue;
                string[] fields = { pass.Label, pass.Name, MillisecondValue(pass.Last), MillisecondValue(pass.Avg), MillisecondValue(pass.Peak) };
                if (index == renderStages.Items.Count) renderStages.Items.Add(new ListViewItem(fields));
                var item = renderStages.Items[index];
                item.Tag = pass;
                item.ToolTipText = pass.Name;
                for (int i = 0; i < fields.Length; i++)
                    if (item.SubItems[i].Text != fields[i]) item.SubItems[i].Text = fields[i];
                if (pass.Matches(selected)) selection = index;
                index++;
            }
            while (renderStages.Items.Count > index) renderStages.Items.RemoveAt(renderStages.Items.Count - 1);
            if (index > 0 && (renderStages.SelectedIndices.Count != 1 || renderStages.SelectedIndices[0] != selection))
            {
                foreach (ListViewItem item in renderStages.Items) item.Selected = item.Index == selection;
                renderStages.Items[selection].Focused = true;
            }
        }
        finally
        {
            renderStages.EndUpdate();
            updatingStages = false;
        }
        ShowStageChart();
        var cache = detail.Cache ?? new CachePoint[0];
        cacheDuration.ShowHistory("預讀時長", CacheHistory(cache, sample => sample.Seconds));
        cacheRate.ShowHistory("輸入速率", CacheHistory(cache, sample => sample.BytesPerSecond));
        cacheSize.ShowHistory("前向緩衝", CacheHistory(cache, sample => sample.Bytes));
    }

    private RenderPass SelectedRenderPass()
    {
        return renderStages.SelectedItems.Count == 0 ? null : (RenderPass)renderStages.SelectedItems[0].Tag;
    }

    private void ShowStageChart()
    {
        var pass = SelectedRenderPass();
        var samples = pass == null ? null : pass.Samples;
        var points = new ChartPoint[samples == null ? 0 : samples.Length];
        for (int i = 0; i < points.Length; i++) points[i] = new ChartPoint(i, samples[i]);
        renderChart.ShowHistory(pass == null ? "渲染階段時間" : pass.Label + " - " + pass.Name, points);
    }

    private static ChartPoint[] CacheHistory(CachePoint[] cache, Func<CachePoint, double?> value)
    {
        var points = new ChartPoint[cache.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var sample = cache[i];
            points[i] = sample == null ? new ChartPoint(i > 0 ? points[i - 1].X : 0, null) : new ChartPoint(sample.Time, value(sample));
        }
        return points;
    }

    private static string MillisecondValue(double? number)
    {
        return number.HasValue ? number.Value.ToString("0.###", CultureInfo.InvariantCulture) : "-";
    }

    private static string Milliseconds(double number) { return MillisecondValue(number) + " ms"; }
    private static string Seconds(double number) { return number.ToString("0.##", CultureInfo.InvariantCulture) + " s"; }

    private static string Bytes(double number)
    {
        if (number >= 1048576) return (number / 1048576).ToString("0.##", CultureInfo.InvariantCulture) + " MiB";
        if (number >= 1024) return (number / 1024).ToString("0.##", CultureInfo.InvariantCulture) + " KiB";
        return number.ToString("0", CultureInfo.InvariantCulture) + " B";
    }

    private static string BytesPerSecond(double number) { return Bytes(number) + "/s"; }

    private sealed class HistoryChart : Control
    {
        private readonly Color trace;
        private readonly Func<double, string> units;
        private readonly bool timeAxis;
        private ChartPoint[] points = new ChartPoint[0];
        private string caption = "";

        internal HistoryChart(Color trace, Func<double, string> units, bool timeAxis)
        {
            this.trace = trace;
            this.units = units;
            this.timeAxis = timeAxis;
            BackColor = WindowColor;
            ForeColor = TextColor;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void ShowHistory(string name, ChartPoint[] updated)
        {
            caption = name;
            points = updated;
            AccessibleName = caption;
            AccessibleDescription = points.Length == 0 || !Valid(points[points.Length - 1].Value)
                ? "目前沒有取樣值" : units(points[points.Length - 1].Value.Value);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = Rectangle.Inflate(ClientRectangle, -8, -5);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            int rowHeight = Font.Height + 4;
            var heading = new Rectangle(bounds.Left, bounds.Top, bounds.Width, rowHeight);
            const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            bool haveSamples = false;
            double maximum = 0;
            foreach (var point in points)
                if (Valid(point.Value)) { maximum = Math.Max(maximum, point.Value.Value); haveSamples = true; }
            if (!haveSamples)
            {
                TextRenderer.DrawText(e.Graphics, caption, Font, heading, ForeColor, left);
                var empty = new Rectangle(bounds.Left, heading.Bottom, bounds.Width, rowHeight);
                TextRenderer.DrawText(e.Graphics, "目前沒有取樣值", Font, empty, LabelColor, left);
                return;
            }

            double? latest = points[points.Length - 1].Value;
            string current = Valid(latest) ? units(latest.Value) : "-";
            int valueWidth = TextRenderer.MeasureText(current, Font).Width + 6;
            TextRenderer.DrawText(e.Graphics, current, Font, heading, trace, right);
            heading.Width = Math.Max(1, heading.Width - valueWidth);
            TextRenderer.DrawText(e.Graphics, caption, Font, heading, ForeColor, left);

            if (maximum == 0) maximum = 1;
            string upper = units(maximum);
            int axisWidth = TextRenderer.MeasureText(upper, Font).Width + 3;
            var area = Rectangle.FromLTRB(bounds.Left + axisWidth, heading.Bottom + rowHeight / 2,
                bounds.Right - 2, bounds.Bottom - rowHeight);
            if (area.Width < 4 || area.Height < 4) return;
            double start = points[0].X, end = points[points.Length - 1].X;
            string startLabel = timeAxis ? "-" + Seconds(Math.Max(0, end - start)) : "較早樣本";
            string endLabel = timeAxis ? "現在" : "最新樣本";
            var labels = new Rectangle(area.Left, area.Bottom, area.Width, rowHeight);
            TextRenderer.DrawText(e.Graphics, startLabel, Font, labels, LabelColor, left);
            TextRenderer.DrawText(e.Graphics, endLabel, Font, labels, LabelColor, right);
            TextRenderer.DrawText(e.Graphics, upper, Font, new Rectangle(bounds.Left, area.Top - rowHeight / 2, axisWidth, rowHeight), LabelColor, right);
            TextRenderer.DrawText(e.Graphics, "0", Font, new Rectangle(bounds.Left, area.Bottom - rowHeight / 2, axisWidth, rowHeight), LabelColor, right);
            using (var grid = new Pen(Color.FromArgb(69, 83, 100)))
            {
                e.Graphics.DrawRectangle(grid, area);
                e.Graphics.DrawLine(grid, area.Left, area.Top + area.Height / 2, area.Right, area.Top + area.Height / 2);
            }
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(trace, 1.6f))
            using (var dot = new SolidBrush(trace))
            {
                PointF? previous = null;
                foreach (var point in points)
                {
                    if (!Valid(point.Value)) { previous = null; continue; }
                    double proportion = end > start ? (point.X - start) / (end - start) : 1;
                    var position = new PointF(area.Left + (float)(area.Width * Math.Max(0, Math.Min(1, proportion))),
                        area.Bottom - (float)(area.Height * point.Value.Value / maximum));
                    if (previous.HasValue) e.Graphics.DrawLine(pen, previous.Value, position);
                    else e.Graphics.FillEllipse(dot, position.X - 1.5f, position.Y - 1.5f, 3, 3);
                    previous = position;
                }
            }
        }

        private static bool Valid(double? value)
        {
            return value.HasValue && value.Value >= 0 && !double.IsInfinity(value.Value);
        }
    }
}
