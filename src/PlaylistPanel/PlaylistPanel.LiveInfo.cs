using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed partial class LivePlaybackInfo : Form
{
    private static readonly Color WindowColor = Color.FromArgb(24, 27, 33);
    private static readonly Color PageColor = Color.FromArgb(32, 37, 46);
    private static readonly Color TextColor = Color.FromArgb(242, 245, 250);
    private static readonly Color LabelColor = Color.FromArgb(182, 193, 209);
    private static readonly Color AccentColor = Color.FromArgb(137, 198, 255);
    private readonly MpvConnection connection;
    private readonly TabControl tabs = new TabControl();
    private readonly Dictionary<string, ListView> sections = new Dictionary<string, ListView>(StringComparer.Ordinal);
    private readonly ContextMenuStrip copyMenu = new ContextMenuStrip();
    private readonly Timer refresh = new Timer { Interval = 1000 };
    private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    private readonly Font panelFont = new Font("Microsoft JhengHei UI", 11f);
    private readonly int playerId;
    private bool grouped;
    private bool topMostOverridden;
    private bool sizingTabs;
    private int exitCode;

    internal static int Run(string pipe, string process)
    {
        int pid;
        if (string.IsNullOrWhiteSpace(pipe) || pipe.Length > 240 || pipe.IndexOfAny(new[] { '\\', '/', '\0' }) >= 0
            || !int.TryParse(process, NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0)
            return 2;

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new LivePlaybackInfo(pipe, pid))
        {
            Application.Run(window);
            return window.exitCode;
        }
    }

    private LivePlaybackInfo(string pipe, int pid)
    {
        playerId = pid;
        Text = "播放資訊 - mpv";
        ShowIcon = false;
        MaximizeBox = false;
        Font = panelFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(665, 500);
        MinimumSize = new Size(390, 270);
        Padding = new Padding(12);
        BackColor = WindowColor;
        ForeColor = TextColor;

        ConfigureTabs(tabs, "播放資訊分類");
        copyMenu.Font = panelFont;
        copyMenu.ShowImageMargin = false;
        var copySelected = new ToolStripMenuItem("複製選取項目", null, delegate { CopyRows(SelectedSection, true); }) {
            ShortcutKeyDisplayString = "Ctrl+C"
        };
        copyMenu.Items.Add(copySelected);
        var copyPage = copyMenu.Items.Add("複製此頁", null, delegate { CopyRows(SelectedSection, false); });
        var pin = new ToolStripMenuItem("資訊視窗置頂", null, delegate { ToggleTopMost(); }) { ShortcutKeyDisplayString = "T" };
        copyMenu.Items.Add(new ToolStripSeparator());
        copyMenu.Items.Add(pin);
        copyMenu.Opening += delegate {
            var rows = SelectedSection;
            copySelected.Enabled = rows != null && rows.SelectedItems.Count > 0;
            copyPage.Enabled = rows != null && rows.Items.Count > 0;
            pin.Checked = TopMost;
        };
        ContextMenuStrip = copyMenu;
        AddSection("playback", "播放");
        AddSection("video", "視訊");
        AddSection("audio", "音訊");
        AddSection("performance", "效能");
        sections["playback"].Items.Add(CreateRow("狀態", "正在連接 mpv..."));
        Controls.Add(tabs);
        InitializeSavedWindow();

        connection = new MpvConnection(pipe, ReceivePacket, delegate(bool connected) {
            Post(delegate { exitCode = connected ? 0 : 3; Close(); });
        });
        refresh.Tick += delegate {
            TryGroupWithPlayer();
            if (WindowState != FormWindowState.Minimized)
                connection.Send(new object[] { "script-message-to", "playback_info", "refresh" });
        };
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        WatchWindowState();
        SizeTabs(tabs);
        foreach (var rows in sections.Values) SizeColumns(rows);
        TryGroupWithPlayer();
        connection.Start(new object[] { "observe_property", 1, "ontop" },
            new object[] { "script-message-to", "playback_info", "window-ready" });
        refresh.Start();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == Keys.I || keyData == (Keys.Shift | Keys.I) || keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (keyData == (Keys.Control | Keys.C))
        {
            CopyRows(SelectedSection, true);
            return true;
        }
        if (keyData == Keys.T || keyData == (Keys.Shift | Keys.T))
        {
            const long previousKeyState = 1L << 30;
            if ((message.LParam.ToInt64() & previousKeyState) == 0) ToggleTopMost();
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    private void ToggleTopMost()
    {
        topMostOverridden = true;
        TopMost = !TopMost;
        SaveWindowState();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            windowSaveTimer.Dispose();
            if (connection != null) connection.Dispose();
            copyMenu.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) panelFont.Dispose();
    }

    private void TryGroupWithPlayer()
    {
        if (grouped) return;
        try
        {
            using (var process = Process.GetProcessById(playerId))
                grouped = PlaylistPanel.GroupHelperWithPlayer(process.MainWindowHandle, Handle);
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private ListView SelectedSection
    {
        get
        {
            var key = tabs.SelectedTab == null ? "playback" : tabs.SelectedTab.Name;
            if (key == "performance" && performanceTabs.SelectedIndex > 0)
                return performanceTabs.SelectedIndex == 1 ? renderStages : null;
            return sections[key];
        }
    }

    private void AddSection(string key, string title)
    {
        var rows = new ListView {
            Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.None,
            BorderStyle = BorderStyle.None, BackColor = PageColor, ForeColor = TextColor,
            FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
            AccessibleName = title + "資訊", ContextMenuStrip = copyMenu
        };
        rows.Columns.Add("項目");
        rows.Columns.Add("內容");
        rows.ClientSizeChanged += delegate { SizeColumns(rows); };
        var page = new TabPage(title) { Name = key, BackColor = PageColor, ForeColor = TextColor, Padding = new Padding(8) };
        if (key == "performance") AddPerformancePages(page, rows); else page.Controls.Add(rows);
        sections.Add(key, rows);
        tabs.TabPages.Add(page);
    }

    private void ConfigureTabs(TabControl control, string name)
    {
        control.Dock = DockStyle.Fill;
        control.SizeMode = TabSizeMode.Fixed;
        control.DrawMode = TabDrawMode.OwnerDrawFixed;
        control.AccessibleName = name;
        control.DrawItem += DrawTab;
        control.ClientSizeChanged += delegate { SizeTabs(control); };
    }

    private void SizeTabs(TabControl control)
    {
        if (sizingTabs) return;
        int width = Math.Max(1, (control.ClientSize.Width - 12) / Math.Max(1, control.TabCount));
        var size = new Size(width, Math.Max(31 * DeviceDpi / 96, Font.Height + 8));
        if (control.ItemSize == size) return;
        sizingTabs = true;
        try { control.ItemSize = size; }
        finally { sizingTabs = false; }
    }

    private void DrawTab(object sender, DrawItemEventArgs e)
    {
        var control = (TabControl)sender;
        bool selected = control.SelectedIndex == e.Index;
        using (var surface = new SolidBrush(selected ? PageColor : WindowColor)) e.Graphics.FillRectangle(surface, e.Bounds);
        if (selected)
        {
            int rule = Math.Max(2, 2 * DeviceDpi / 96);
            using (var accent = new SolidBrush(AccentColor)) e.Graphics.FillRectangle(accent, e.Bounds.X, e.Bounds.Bottom - rule, e.Bounds.Width, rule);
        }
        TextRenderer.DrawText(e.Graphics, control.TabPages[e.Index].Text, Font, e.Bounds, selected ? TextColor : LabelColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }

    private static void SizeColumns(ListView rows)
    {
        int margin = 18 * rows.DeviceDpi / 96;
        int first = TextRenderer.MeasureText("音訊位元率", rows.Font).Width + margin;
        foreach (ListViewItem item in rows.Items)
            first = Math.Max(first, TextRenderer.MeasureText(item.Text, rows.Font).Width + margin);
        first = Math.Min(first, Math.Max(1, rows.ClientSize.Width * 4 / 10));
        int second = Math.Max(60, rows.ClientSize.Width - first - SystemInformation.VerticalScrollBarWidth);
        if (rows.Columns[0].Width != first) rows.Columns[0].Width = first;
        if (rows.Columns[1].Width != second) rows.Columns[1].Width = second;
    }

    private void CopyRows(ListView rows, bool selectedOnly)
    {
        if (rows == null) return;
        IList source = selectedOnly ? (IList)rows.SelectedItems : rows.Items;
        var lines = new List<string>();
        foreach (ListViewItem item in source)
        {
            var cells = new List<string>();
            foreach (ListViewItem.ListViewSubItem cell in item.SubItems) cells.Add(cell.Text);
            lines.Add(string.Join("\t", cells));
        }
        if (lines.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, lines), TextDataFormat.UnicodeText); }
        catch (ExternalException)
        {
            MessageBox.Show(this, "剪貼簿忙碌中, 請再試一次.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void Post(Action action)
    {
        if (!IsHandleCreated || Disposing || IsDisposed) return;
        try { BeginInvoke((Action)delegate { if (!Disposing && !IsDisposed) action(); }); }
        catch (InvalidOperationException) { }
    }

    private void ReceivePacket(Dictionary<string, object> packet)
    {
        object value;
        if (packet.TryGetValue("event", out value) && Equals(value, "property-change")
            && packet.TryGetValue("name", out value) && Equals(value, "ontop")
            && packet.TryGetValue("data", out value) && value is bool)
        {
            bool onTop = (bool)value;
            Post(delegate { if (!topMostOverridden) TopMost = onTop; });
            return;
        }
        var args = packet.TryGetValue("args", out value) ? value as IList : null;
        if (args == null || args.Count == 0) return;
        var name = args[0] as string;
        if (name == "portable-playback-info-close")
        {
            Post(delegate { exitCode = 10; Close(); });
        }
        else if (name == "portable-playback-info-data" && args.Count == 2 && args[1] is string)
        {
            string[][] display;
            try { display = serializer.Deserialize<string[][]>((string)args[1]); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            if (display != null) Post(delegate { ShowRows(display); });
        }
        else if (name == "portable-playback-info-performance" && args.Count == 2 && args[1] is string)
        {
            PerformanceSnapshot detail;
            try { detail = serializer.Deserialize<PerformanceSnapshot>((string)args[1]); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            if (detail != null) Post(delegate { ShowPerformance(detail); });
        }
    }

    private void ShowRows(string[][] display)
    {
        var groupedRows = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
        foreach (var section in sections) groupedRows.Add(section.Key, new List<string[]>());
        foreach (var pair in display)
        {
            if (pair == null || pair.Length < 2 || pair[0] == null || pair[1] == null) continue;
            List<string[]> sectionRows;
            var name = pair.Length >= 3 ? pair[2] : null;
            if (name == null || !groupedRows.TryGetValue(name, out sectionRows)) sectionRows = groupedRows["playback"];
            sectionRows.Add(pair);
        }
        foreach (var section in groupedRows)
        {
            if (section.Value.Count == 0) section.Value.Add(new[] { "狀態", "目前沒有" + tabs.TabPages[section.Key].Text + "資訊" });
            ShowSection(sections[section.Key], section.Value);
        }
    }

    private static ListViewItem CreateRow(string label, string value)
    {
        var item = new ListViewItem(new[] { label, value }) { UseItemStyleForSubItems = false, ForeColor = LabelColor };
        item.SubItems[1].ForeColor = TextColor;
        item.ToolTipText = value;
        return item;
    }

    private static void ShowSection(ListView rows, List<string[]> display)
    {
        var selection = new HashSet<string>(StringComparer.Ordinal);
        foreach (ListViewItem selected in rows.SelectedItems) selection.Add(selected.Text);
        string focused = rows.FocusedItem == null ? null : rows.FocusedItem.Text;
        bool layoutChanged = rows.Items.Count != display.Count;
        rows.BeginUpdate();
        try
        {
            for (int i = 0; i < display.Count; i++)
            {
                var pair = display[i];
                if (i >= rows.Items.Count) rows.Items.Add(CreateRow(pair[0], pair[1]));
                var item = rows.Items[i];
                if (item.Text != pair[0]) { item.Text = pair[0]; layoutChanged = true; }
                if (item.SubItems[1].Text != pair[1])
                {
                    item.SubItems[1].Text = pair[1];
                    item.ToolTipText = pair[1];
                }
            }
            while (rows.Items.Count > display.Count) rows.Items.RemoveAt(rows.Items.Count - 1);
            if (layoutChanged)
            {
                foreach (ListViewItem item in rows.Items)
                {
                    item.Selected = selection.Contains(item.Text);
                    if (item.Text == focused) item.Focused = true;
                }
                SizeColumns(rows);
            }
        }
        finally { rows.EndUpdate(); }
    }
}
