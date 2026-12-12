using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    private const string PositionColumn = "position";
    private static readonly string[] ColumnKeys = { PositionColumn, "title", "duration", "filename", "extension" };
    private static readonly Dictionary<string, string> ColumnLabels = new Dictionary<string, string> {
        { PositionColumn, "序號" }, { "title", "曲目" }, { "duration", "時長" }, { "filename", "檔名" }, { "extension", "副檔名" }
    };
    private static readonly Dictionary<string, int> MinimumColumnWidths = new Dictionary<string, int> {
        { PositionColumn, 54 }, { "title", 68 }, { "duration", 88 }, { "filename", 68 }, { "extension", 60 }
    };
    private readonly List<string> visibleColumns = new List<string> { PositionColumn, "title", "duration" };
    private readonly Dictionary<string, int> columnWidths = new Dictionary<string, int> {
        { PositionColumn, 65 }, { "title", 220 }, { "duration", 104 }, { "filename", 165 }, { "extension", 76 }
    };
    private readonly ContextMenuStrip columnMenu = new ContextMenuStrip();
    private int resizingColumn = -1, movingColumn = -1, insertionSlot = -1;
    private int[] dragWidths;
    private Point headerPress;
    private bool headerClickCancelled;
    private string activeSortColumn;
    private bool sortDescending;

    private void RestoreColumns(string[] visible, Dictionary<string, int> widths, int legacyDurationWidth)
    {
        if (legacyDurationWidth >= MinimumColumnWidths["duration"] && legacyDurationWidth <= 32768)
            columnWidths["duration"] = legacyDurationWidth;
        foreach (string key in ColumnKeys)
        {
            int width;
            if (widths != null && widths.TryGetValue(key, out width) && width >= MinimumColumnWidths[key] && width <= 32768)
                columnWidths[key] = width;
        }
        if (visible == null) return;
        var restored = new List<string>();
        foreach (string key in visible)
            if (key != null && ColumnLabels.ContainsKey(key) && !restored.Contains(key)) restored.Add(key);
        if (restored.Count > 0)
        {
            // Older layouts have no saved width for the sequence column.
            if ((widths == null || !widths.ContainsKey(PositionColumn)) && !restored.Contains(PositionColumn))
                restored.Insert(0, PositionColumn);
            visibleColumns.Clear();
            visibleColumns.AddRange(restored);
        }
    }

    private void InitializeColumns()
    {
        columns.AccessibleName = "播放清單欄標題";
        SetSortIndicator(null, false);
        columnMenu.Font = panelFont;
        columnMenu.ShowImageMargin = false;
        columnMenu.ShowCheckMargin = true;
        foreach (string key in ColumnKeys)
        {
            var option = new ToolStripMenuItem(ColumnLabels[key]) { Tag = key };
            option.Click += ToggleColumn;
            columnMenu.Items.Add(option);
        }
        columnMenu.Opening += delegate {
            foreach (ToolStripMenuItem option in columnMenu.Items)
            {
                option.Checked = visibleColumns.Contains((string)option.Tag);
                option.Enabled = !option.Checked || visibleColumns.Count > 1;
            }
        };
        columns.ContextMenuStrip = columnMenu;
        columns.Paint += DrawColumnHeaders;
        columns.ClientSizeChanged += delegate { InvalidateColumns(); };
        columns.MouseDown += BeginHeaderDrag;
        columns.MouseMove += MoveHeaderDrag;
        columns.MouseUp += FinishHeaderDrag;
        columns.MouseCaptureChanged += delegate { if (!columns.Capture) ClearHeaderDrag(); };
        columns.MouseLeave += delegate { if (!columns.Capture) SetHeaderCursor(Cursors.Default); };
    }

    private Button CreateColumnMenuButton()
    {
        Button button = null;
        button = CreateButton("欄位", delegate { columnMenu.Show(button, Point.Empty, ToolStripDropDownDirection.AboveRight); });
        return button;
    }

    private void ToggleColumn(object sender, EventArgs e)
    {
        string key = (string)((ToolStripMenuItem)sender).Tag;
        if (visibleColumns.Contains(key))
        {
            if (visibleColumns.Count == 1) return;
            visibleColumns.Remove(key);
        }
        else visibleColumns.Add(key);
        InvalidateColumns();
        SaveWindowPlacement();
    }

    private int ColumnContentWidth
    {
        get { return Math.Min(columns.ClientSize.Width, list.ClientSize.Width); }
    }

    private void SetSortIndicator(string key, bool descending)
    {
        activeSortColumn = key;
        sortDescending = descending;
        string order = key == null ? "" : ColumnLabels[key] + (descending ? "降序. " : "升序. ");
        columns.AccessibleDescription = order + "曲目、時長、檔名和副檔名可點選排序. 拖欄名可換位置.";
        columns.Invalidate();
    }

    private void ClearSortIndicator()
    {
        if (activeSortColumn != null) SetSortIndicator(null, false);
    }

    private int[] LayoutColumnWidths(int width, int dpi)
    {
        var widths = new int[visibleColumns.Count];
        int flex = visibleColumns.IndexOf("title");
        if (flex < 0) flex = visibleColumns.IndexOf("filename");
        if (flex < 0) flex = visibleColumns[0] == PositionColumn && widths.Length > 1 ? 1 : 0;
        int totalMin = 0, desiredExtra = 0;
        for (int i = 0; i < widths.Length; ++i)
        {
            string key = visibleColumns[i];
            widths[i] = ScalePixels(MinimumColumnWidths[key], dpi);
            totalMin += widths[i];
            if (i != flex) desiredExtra += ScalePixels(columnWidths[key], dpi) - widths[i];
        }
        int available = width - totalMin;
        if (available < 0)
        {
            int remaining = width;
            for (int i = 0; i < widths.Length - 1; ++i)
            {
                widths[i] = (int)((long)width * widths[i] / totalMin);
                remaining -= widths[i];
            }
            widths[widths.Length - 1] = remaining;
            return widths;
        }
        // The title (or the filename) takes the spare width. On a narrow
        // window the other columns share the available room above their minima.
        int spare = available;
        for (int i = 0; i < widths.Length; ++i)
        {
            if (i == flex) continue;
            int extra = ScalePixels(columnWidths[visibleColumns[i]], dpi) - widths[i];
            if (desiredExtra > available) extra = (int)((long)extra * available / desiredExtra);
            widths[i] += extra;
            spare -= extra;
        }
        widths[flex] += spare;
        return widths;
    }

    private static int SlotX(int[] widths, int slot)
    {
        int x = 0;
        for (int i = 0; i < slot; ++i) x += widths[i];
        return x;
    }

    private void DrawColumnHeaders(object sender, PaintEventArgs e)
    {
        var bounds = columns.ClientRectangle;
        bounds.Width = ColumnContentWidth;
        int dpi = columns.DeviceDpi;
        DrawCells(e.Graphics, bounds, dpi, null);
        var widths = LayoutColumnWidths(bounds.Width, dpi);
        int inset = ScalePixels(5, dpi);
        using (var pen = new Pen(BorderColor))
        {
            int x = 0;
            for (int i = 0; i < widths.Length - 1; ++i)
            {
                x += widths[i];
                e.Graphics.DrawLine(pen, x, inset, x, bounds.Bottom - inset);
            }
        }
        if (insertionSlot >= 0 && bounds.Width > 0)
        {
            int x = Math.Min(SlotX(widths, insertionSlot), bounds.Width - 1);
            using (var pen = new Pen(AccentColor, ScalePixels(2, dpi)))
                e.Graphics.DrawLine(pen, x, 0, x, bounds.Bottom);
        }
    }

    private void DrawCells(Graphics graphics, Rectangle bounds, int dpi, PlaylistEntry entry)
    {
        int[] widths = LayoutColumnWidths(bounds.Width, dpi);
        int x = bounds.Left;
        for (int i = 0; i < widths.Length; ++i)
        {
            string key = visibleColumns[i];
            int left = x + ScalePixels(i == 0 ? ColumnOuterPadding : ColumnInnerPadding, dpi);
            x += widths[i];
            int right = x - ScalePixels(i == widths.Length - 1 ? ColumnOuterPadding : ColumnInnerPadding, dpi);
            if (right <= left) continue;
            string text = ColumnLabels[key];
            if (entry == null && key == activeSortColumn)
            {
                int half = ScalePixels(4, dpi), midY = bounds.Top + bounds.Height / 2;
                if (right - left > half * 2)
                {
                    int top = midY - half / 2, bottom = top + half;
                    int baseY = sortDescending ? top : bottom;
                    using (var brush = new SolidBrush(AccentColor))
                        graphics.FillPolygon(brush, new[] {
                            new Point(right - half * 2, baseY), new Point(right, baseY),
                            new Point(right - half, sortDescending ? bottom : top)
                        });
                    right -= half * 2 + ScalePixels(3, dpi);
                }
            }
            if (right <= left) continue;
            if (entry != null)
            {
                switch (key)
                {
                    case PositionColumn: text = (entry.FullIndex + 1).ToString(CultureInfo.InvariantCulture); break;
                    case "title": text = entry.Title; break;
                    case "duration": text = DisplayDuration(entry); break;
                    case "filename": text = entry.FileStem; break;
                    case "extension": text = entry.Extension; break;
                }
            }
            var flags = RowTextFlags | TextFormatFlags.EndEllipsis;
            bool numeric = key == "duration" || key == PositionColumn;
            if (numeric) flags |= TextFormatFlags.Right;
            Color color = entry == null || numeric ? MutedColor : TextColor;
            TextRenderer.DrawText(graphics, text ?? "", list.Font,
                Rectangle.FromLTRB(left, bounds.Top, right, bounds.Bottom), color, flags);
        }
    }

    private int DividerAt(int x, int[] widths)
    {
        int edge = 0, hitRange = ScalePixels(5, columns.DeviceDpi);
        for (int i = 0; i < widths.Length - 1; ++i)
        {
            edge += widths[i];
            if (Math.Abs(x - edge) <= hitRange) return i;
        }
        return -1;
    }

    private void BeginHeaderDrag(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.X < 0 || e.X >= ColumnContentWidth) return;
        headerPress = e.Location;
        headerClickCancelled = false;
        dragWidths = LayoutColumnWidths(ColumnContentWidth, columns.DeviceDpi);
        resizingColumn = DividerAt(e.X, dragWidths);
        if (resizingColumn < 0)
        {
            int x = 0;
            for (int i = 0; i < dragWidths.Length; ++i)
            {
                x += dragWidths[i];
                if (e.X < x) { movingColumn = i; break; }
            }
        }
        columns.Capture = true;
    }

    private void MoveHeaderDrag(object sender, MouseEventArgs e)
    {
        if (resizingColumn >= 0)
        {
            int dpi = columns.DeviceDpi;
            int a = resizingColumn, b = a + 1;
            int minA = ScalePixels(MinimumColumnWidths[visibleColumns[a]], dpi);
            int minB = ScalePixels(MinimumColumnWidths[visibleColumns[b]], dpi);
            int delta = Math.Max(minA - dragWidths[a], Math.Min(dragWidths[b] - minB, e.X - headerPress.X));
            for (int i = 0; i < dragWidths.Length; ++i)
            {
                int width = dragWidths[i] + (i == a ? delta : i == b ? -delta : 0);
                string key = visibleColumns[i];
                columnWidths[key] = Math.Max(MinimumColumnWidths[key], ScaleByDpi(width, dpi, DefaultDpi));
            }
            InvalidateColumns();
        }
        else if (movingColumn >= 0)
        {
            if (!InsideClickThreshold(e.Location)) headerClickCancelled = true;
            if (insertionSlot < 0 && Math.Abs(e.X - headerPress.X) < SystemInformation.DragSize.Width / 2) return;
            int x = 0, slot = 0;
            while (slot < dragWidths.Length && e.X >= x + dragWidths[slot] / 2)
                x += dragWidths[slot++];
            insertionSlot = slot;
            SetHeaderCursor(Cursors.SizeAll);
            columns.Invalidate();
        }
        else
        {
            int[] widths = LayoutColumnWidths(ColumnContentWidth, columns.DeviceDpi);
            SetHeaderCursor(DividerAt(e.X, widths) >= 0 ? Cursors.SizeWE : Cursors.Default);
        }
    }

    private bool InsideClickThreshold(Point point)
    {
        Size threshold = SystemInformation.DragSize;
        return Math.Abs(point.X - headerPress.X) < Math.Max(1, threshold.Width / 2)
            && Math.Abs(point.Y - headerPress.Y) < Math.Max(1, threshold.Height / 2);
    }

    private void FinishHeaderDrag(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || dragWidths == null) return;
        bool saveLayout = resizingColumn >= 0;
        string sortKey = null;
        if (movingColumn >= 0 && columns.ClientRectangle.Contains(e.Location) && insertionSlot >= 0)
        {
            string key = visibleColumns[movingColumn];
            int target = insertionSlot > movingColumn ? insertionSlot - 1 : insertionSlot;
            visibleColumns.RemoveAt(movingColumn);
            visibleColumns.Insert(target, key);
            saveLayout = target != movingColumn;
        }
        else if (movingColumn >= 0 && insertionSlot < 0 && !headerClickCancelled && InsideClickThreshold(e.Location)
            && columns.ClientRectangle.Contains(e.Location) && connected && playlist.Count > 1)
        {
            sortKey = visibleColumns[movingColumn];
        }
        ClearHeaderDrag();
        columns.Capture = false;
        if (saveLayout) SaveWindowPlacement();
        if (sortKey != null && sortKey != PositionColumn)
        {
            bool descending = sortKey == activeSortColumn && !sortDescending;
            SetSortIndicator(sortKey, descending);
            RequestQueueSort(sortKey, descending);
        }
    }

    private void ClearHeaderDrag()
    {
        resizingColumn = movingColumn = insertionSlot = -1;
        dragWidths = null;
        SetHeaderCursor(Cursors.Default);
        InvalidateColumns();
    }

    private void SetHeaderCursor(Cursor cursor)
    {
        if (columns.Cursor != cursor) columns.Cursor = cursor;
    }
}
