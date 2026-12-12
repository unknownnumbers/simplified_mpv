using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--folder-entries")
            return PlaylistPanel.WriteFolderEntries(args[1], args[2]);

        if (args.Length == 2 && args[0] == "--media-info")
        {
            string path = args[1];
            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (!Uri.TryCreate(path, UriKind.Absolute, out uri) || !uri.IsFile) return 2;
                path = uri.LocalPath;
            }
            if (!Path.IsPathRooted(path)) return 2;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var report = PlaylistPanel.CreateStandaloneMediaInfo(path))
                Application.Run(report);
            return 0;
        }
        int playerProcessId = 0;
        if (args.Length < 1 || args.Length > 2 || string.IsNullOrWhiteSpace(args[0]) || args[0].Length > 240
            || args[0].IndexOfAny(new[] { '\\', '/', '\0' }) >= 0)
            return 2;
        if (args.Length == 2 && (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out playerProcessId)
            || playerProcessId <= 0))
            return 2;

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string stateFile = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "playlist-panel-window.json"));
        var panel = new PlaylistPanel(args[0], playerProcessId, stateFile);
        Application.Run(panel);
        return panel.ClosedByPlayer ? 10 : 0;
    }
}

internal sealed partial class PlaylistPanel : Form
{
    internal bool ClosedByPlayer { get; private set; }

    private const int DefaultDpi = 96;
    private const int RowHeight = 34;
    private const int ColumnOuterPadding = 16;
    private const int ColumnInnerPadding = 6;
    private const TextFormatFlags RowTextFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
        | TextFormatFlags.VerticalCenter;
    private static readonly Color WindowColor = Color.FromArgb(24, 27, 33);
    private static readonly Color SurfaceColor = Color.FromArgb(32, 37, 46);
    private static readonly Color BorderColor = Color.FromArgb(54, 62, 75);
    private static readonly Color HoverColor = Color.FromArgb(44, 52, 65);
    private static readonly Color SelectedColor = Color.FromArgb(48, 65, 86);
    private static readonly Color TextColor = Color.FromArgb(242, 245, 250);
    private static readonly Color MutedColor = Color.FromArgb(171, 181, 194);
    private static readonly Color AccentColor = Color.FromArgb(137, 198, 255);

    private readonly TextBox filter = new TextBox();
    private readonly QueueListBox list = new QueueListBox();
    private readonly Panel columns = new Panel();
    private readonly Label status = new Label();
    private readonly Button add;
    private readonly Button detachButton;
    private readonly Button attachmentSideButton;
    private readonly ContextMenuStrip attachmentSideMenu;
    private readonly ContextMenuStrip selectionMenu = new ContextMenuStrip();
    private readonly ToolStripMenuItem attachLeft;
    private readonly ToolStripMenuItem attachRight;
    private readonly Button play;
    private readonly Button remove;
    private readonly Button moveUp;
    private readonly Button moveDown;
    private readonly MpvConnection connection;
    private readonly Font panelFont;
    private readonly List<PlaylistEntry> playlist = new List<PlaylistEntry>();
    private readonly Dictionary<string, long> playbackDurations = new Dictionary<string, long>();
    private readonly Dictionary<string, string> playbackTitles = new Dictionary<string, string>();
    private readonly Dictionary<string, LocalMediaInfo> localFiles = new Dictionary<string, LocalMediaInfo>(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<LocalMediaInfo> metadataRequests = new BlockingCollection<LocalMediaInfo>();
    private string workingDirectory;
    private int metadataRepaintQueued;
    private volatile bool stopReadingMetadata;
    private bool connected;
    private bool updating;
    private bool queueSelectionCleared;

    public PlaylistPanel(string pipeName, int playerProcessId, string stateFile)
    {
        SuspendLayout();
        Text = "播放清單 - mpv";
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterScreen;
        panelFont = new Font("Microsoft JhengHei UI", 11f);
        Font = panelFont;
        AutoScaleDimensions = new SizeF(DefaultDpi, DefaultDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = WindowColor;
        ForeColor = TextColor;
        MinimumSize = new Size(350, MinimumFloatingHeight);
        ClientSize = new Size(480, 480);
        InitializeWindowPlacement(playerProcessId, stateFile);

        EnableFileDrop(this);
        EnableFileDrop(list);
        InitializeQueueDrag();
        list.Dock = DockStyle.Fill;
        list.Margin = new Padding(0, 0, 0, 8);
        list.BorderStyle = BorderStyle.None;
        list.BackColor = SurfaceColor;
        list.ForeColor = TextColor;
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.SelectionMode = SelectionMode.MultiExtended;
        list.IntegralHeight = false;
        list.ItemHeight = RowHeight;
        list.HandleCreated += delegate { UpdateRowHeight(); };
        list.DpiChangedAfterParent += delegate { UpdateRowHeight(); };
        list.AccessibleName = "播放清單";
        list.DrawItem += DrawPlaylistEntry;
        list.ClientSizeChanged += delegate { InvalidateColumns(); };
        list.SelectedIndexChanged += delegate
        {
            if (updating) return;
            queueSelectionCleared = list.SelectedIndices.Count == 0;
            UpdateButtons();
        };
        list.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
        {
            int index = list.IndexFromPoint(e.Location);
            if (e.Button == MouseButtons.Left && index >= 0 && connected)
                SendForEntry("play", (PlaylistEntry)list.Items[index]);
        };
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        const int topHeight = 38;
        top.ColumnCount = 4;
        top.RowCount = 1;
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, topHeight));
        top.Controls.Add(new Label {
            Text = "搜尋", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = MutedColor,
            Margin = new Padding(0, 0, 8, 0)
        }, 0, 0);

        var filterSurface = new Panel {
            Dock = DockStyle.Fill, BackColor = SurfaceColor,
            Margin = new Padding(0, 0, 8, 0), Padding = new Padding(8, 10, 8, 0)
        };
        filter.Dock = DockStyle.Top;
        filter.BorderStyle = BorderStyle.None;
        filter.BackColor = SurfaceColor;
        filter.ForeColor = TextColor;
        filter.AccessibleName = "搜尋播放清單";
        filter.TextChanged += delegate { if (showingFiles) RenderFileList(); else RenderPlaylist(false); };
        filterSurface.Controls.Add(filter);
        top.Controls.Add(filterSurface, 1, 0);

        add = CreateButton("加入檔案", delegate { if (showingFiles) AddBrowserFiles(); else Browse(); });
        add.Margin = Padding.Empty;
        add.Dock = DockStyle.Fill;
        add.BackColor = SelectedColor;
        add.FlatAppearance.BorderColor = Color.FromArgb(73, 96, 126);
        add.FlatAppearance.MouseOverBackColor = Color.FromArgb(57, 77, 101);
        top.Controls.Add(CreateButton("全選", SelectVisibleRows), 2, 0);
        top.Controls.Add(add, 3, 0);

        selectionMenu.Font = panelFont;
        selectionMenu.ShowImageMargin = false;
        var selectRows = new ToolStripMenuItem("全選") { ShortcutKeyDisplayString = "Ctrl+A" };
        selectRows.Click += delegate { SelectVisibleRows(); };
        var mediaInfo = new ToolStripMenuItem("顯示媒體資訊...");
        Control contextSource = null;
        mediaInfo.Click += delegate { ShowMediaInfo(contextSource); };
        var randomStart = new ToolStripMenuItem("隨機開始");
        randomStart.Click += delegate {
            connection.Send(new object[] { "script-message-to", "playback_controls", "start-at-random-item" });
        };
        selectionMenu.Items.AddRange(new ToolStripItem[] { mediaInfo, randomStart, new ToolStripSeparator(), selectRows });
        selectionMenu.Opening += delegate {
            contextSource = selectionMenu.SourceControl;
            mediaInfo.Enabled = CanShowMediaInfo(contextSource);
            randomStart.Visible = !showingFiles;
            randomStart.Enabled = connected && playlist.Count > 0;
            selectRows.Enabled = showingFiles ? browserList.Items.Count > 0 : list.Items.Count > 0;
        };
        list.ContextMenuStrip = browserList.ContextMenuStrip = selectionMenu;
        InitializeMediaInfoTargets();

        var attachmentControls = new TableLayoutPanel {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 2, RowCount = 1, Margin = new Padding(8, 0, 0, 0)
        };
        attachmentControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        attachmentControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        detachButton = CreateButton("貼合", ClickAttachmentButton);
        detachButton.Margin = Padding.Empty;
        detachButton.Dock = DockStyle.Fill;
        detachButton.ForeColor = AccentColor;
        attachmentControls.Controls.Add(detachButton, 0, 0);

        attachmentSideButton = CreateButton("▾", ShowAttachmentSideMenu);
        attachmentSideButton.Margin = new Padding(3, 0, 0, 0);
        attachmentSideButton.Padding = new Padding(4, 3, 4, 3);
        attachmentSideButton.Dock = DockStyle.Fill;
        attachmentSideButton.ForeColor = AccentColor;
        attachmentSideButton.AccessibleName = "選擇貼合方向";
        attachmentControls.Controls.Add(attachmentSideButton, 1, 0);

        attachmentSideMenu = new ContextMenuStrip { Font = panelFont, ShowImageMargin = false, ShowCheckMargin = true };
        attachLeft = new ToolStripMenuItem("貼到播放器左側");
        attachLeft.Click += delegate { AttachToPlayer((int)AttachedSide.Left); };
        attachRight = new ToolStripMenuItem("貼到播放器右側");
        attachRight.Click += delegate { AttachToPlayer((int)AttachedSide.Right); };
        attachmentSideMenu.Items.AddRange(new ToolStripItem[] { attachLeft, attachRight });

        columns.Dock = DockStyle.Fill;
        columns.BackColor = SurfaceColor;
        columns.Margin = new Padding(0, 10, 0, 0);
        InitializeColumns();

        var footer = new FlowLayoutPanel {
            Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty
        };
        play = CreateButton("播放", PlaySelected);
        moveUp = CreateButton("上移", MoveSelectedUp);
        moveDown = CreateButton("下移", MoveSelectedDown);
        remove = CreateButton("移除", RemoveSelected);
        footer.Controls.AddRange(new Control[] { play, moveUp, moveDown, remove, CreateColumnMenuButton() });

        status.Dock = DockStyle.Fill;
        status.AutoSize = true;
        status.ForeColor = MutedColor;
        status.Margin = new Padding(1, 7, 0, 0);
        status.Text = "連接 mpv 中...";

        var layout = new TableLayoutPanel();
        layout.Dock = DockStyle.Fill;
        layout.Margin = Padding.Empty;
        layout.ColumnCount = 1;
        layout.RowCount = 4;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(columns, 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(footer, 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(BuildViews(top, attachmentControls, layout));

        connection = new MpvConnection(pipeName, ReceivePacket, ConnectionEnded);
        orderCheck.Tick += CheckSettledOrder;
        Shown += delegate
        {
            list.Focus();
            connection.Start();
            Task.Run((Action)ReadLocalMetadata);
        };
        UpdateButtons();
        ResumeLayout(true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int useImmersiveDarkMode = 20;
        int enabled = 1;
        DwmSetWindowAttribute(Handle, useImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void Dispose(bool disposing)
    {
        if (disposing && connection != null)
        {
            connection.Dispose();
            stopReadingMetadata = true;
            metadataRequests.CompleteAdding();
        }
        if (disposing)
        {
            queueScrollTimer.Dispose();
            if (attachmentSideMenu != null)
                attachmentSideMenu.Dispose();
            columnMenu.Dispose();
            orderCheck.Dispose();
            selectionMenu.Dispose();
            DisposeWindowPlacement();
        }
        base.Dispose(disposing);
        if (disposing && panelFont != null)
            panelFont.Dispose();
    }

    private static Button CreateButton(string text, Action onClick)
    {
        var button = new Button {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            BackColor = SurfaceColor, ForeColor = TextColor, UseVisualStyleBackColor = false,
            Margin = new Padding(0, 0, 6, 0), Padding = new Padding(7, 3, 7, 3)
        };
        button.FlatAppearance.BorderColor = BorderColor;
        button.FlatAppearance.MouseOverBackColor = HoverColor;
        button.FlatAppearance.MouseDownBackColor = SelectedColor;
        button.Click += delegate { onClick(); };
        return button;
    }

    private void ClickAttachmentButton()
    {
        if (attachedSide == AttachedSide.Free)
            AttachToPlayer(0);
        else
            DetachFromPlayer();
    }

    private void ShowAttachmentSideMenu()
    {
        attachLeft.Checked = lastAttachedSide == AttachedSide.Left;
        attachRight.Checked = lastAttachedSide == AttachedSide.Right;
        attachmentSideMenu.Show(attachmentSideButton,
            new Point(attachmentSideButton.ClientSize.Width, attachmentSideButton.ClientSize.Height),
            ToolStripDropDownDirection.BelowLeft);
    }

    private void UpdateAttachmentControls(bool attached)
    {
        detachButton.Text = attached ? "解除貼合" : "貼合";
        attachmentSideButton.Visible = !attached;
    }

    private void DrawPlaylistEntry(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count)
            return;

        var entry = (PlaylistEntry)list.Items[e.Index];
        int dpi = list.DeviceDpi;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var fill = selected ? SelectedColor : SurfaceColor;
        using (var brush = new SolidBrush(fill))
            e.Graphics.FillRectangle(brush, e.Bounds);
        if (entry.Active)
        {
            int inset = ScalePixels(7, dpi);
            using (var brush = new SolidBrush(AccentColor))
                e.Graphics.FillRectangle(brush, e.Bounds.X + ScalePixels(5, dpi), e.Bounds.Y + inset,
                    ScalePixels(3, dpi), e.Bounds.Height - 2 * inset);
        }

        var textBounds = new Rectangle(e.Bounds.X, e.Bounds.Y, ColumnContentWidth, e.Bounds.Height);
        DrawCells(e.Graphics, textBounds, dpi, entry);
        if (selected && list.Focused && (e.State & DrawItemState.Focus) != 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, MutedColor, fill);
        DrawQueueInsertion(e);
    }


    private void InvalidateColumns()
    {
        columns.Invalidate();
        list.Invalidate();
    }

    private void UpdateRowHeight()
    {
        list.ItemHeight = ScalePixels(RowHeight, list.DeviceDpi);
        InvalidateColumns();
    }

    private static int ScalePixels(int pixels, int dpi)
    {
        return (pixels * dpi + DefaultDpi / 2) / DefaultDpi;
    }

    private void OnUiThread(Action update)
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke((Action)delegate
            {
                if (!IsDisposed && !Disposing)
                    update();
            });
        }
        catch (InvalidOperationException)
        {
            // The panel may have closed between checking its handle and invoking.
        }
    }

    private void ReceivePacket(Dictionary<string, object> packet)
    {
        var eventName = Field(packet, "event") as string;
        if (eventName == "property-change" && (Field(packet, "name") as string) == "playlist")
        {
            var entries = Field(packet, "data") as IList;
            OnUiThread(delegate { ShowPlaylist(entries); });
        }
        else if (eventName == "client-message")
        {
            var args = Field(packet, "args") as IList;
            if (args != null && args.Count > 0)
                OnUiThread(delegate { ReceivePanelState(args); });
        }
        else if (Field(packet, "request_id") != null)
        {
            var error = Field(packet, "error") as string;
            if (!string.IsNullOrEmpty(error) && error != "success")
                OnUiThread(delegate { SetStatus("操作未完成 (" + error + ")"); });
        }
    }

    private void ReceivePanelState(IList args)
    {
        switch (args[0] as string)
        {
            case "portable-playlist-panel-close":
                ClosedByPlayer = true;
                Close();
                break;
            case "portable-playlist-panel-focus": // Players started before the toggle update.
                Close();
                break;
            case "portable-playlist-panel-directory":
                if (args.Count == 2)
                {
                    workingDirectory = args[1] as string;
                    UpdateButtons();
                    RequestLocalMetadata();
                    list.Invalidate();
                }
                break;
            case "portable-playlist-panel-duration":
                long seconds;
                if (args.Count == 3 && args[1] is string
                    && long.TryParse(args[2] as string, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
                {
                    playbackDurations[(string)args[1]] = seconds;
                    list.Invalidate();
                    ScheduleOrderCheck();
                }
                break;
            case "portable-playlist-panel-title":
                if (args.Count == 3 && args[1] is string)
                {
                    string id = (string)args[1];
                    string title = args[2] as string;
                    title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
                    playbackTitles[id] = title;
                    var entry = playlist.Find(row => Convert.ToString(row.Id, CultureInfo.InvariantCulture) == id);
                    if (entry != null)
                    {
                        entry.PlaybackTitle = title;
                        RefreshMetadataDisplay();
                    }
                }
                break;
        }
    }

    private void ConnectionEnded(bool hadConnected)
    {
        OnUiThread(delegate
        {
            if (!hadConnected)
                MessageBox.Show(this, "無法連接 mpv 播放清單.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        });
    }

    private void ShowPlaylist(IList entries)
    {
        playlist.Clear();
        PlaylistEntry current = null;
        PlaylistEntry playing = null;
        if (entries != null)
        {
            foreach (var value in entries)
            {
                var entry = value as Dictionary<string, object>;
                if (entry == null)
                    continue;

                var filename = Field(entry, "filename") as string ?? string.Empty;
                var title = Field(entry, "title") as string;
                var row = CreateEntry(filename, title);
                row.Id = Field(entry, "id");
                row.FullIndex = playlist.Count;
                playbackTitles.TryGetValue(Convert.ToString(row.Id, CultureInfo.InvariantCulture), out row.PlaybackTitle);
                if (Equals(Field(entry, "current"), true))
                    current = row;
                if (Equals(Field(entry, "playing"), true))
                    playing = row;
                playlist.Add(row);
            }
        }

        PlaylistEntry active = playing ?? current;
        if (active != null)
            active.Active = true;

        connected = true;
        RequestLocalMetadata();
        RenderPlaylist(true);
        ScheduleOrderCheck();
    }

    private static PlaylistEntry CreateEntry(string filename, string title = null)
    {
        string name = DisplayName(filename);
        int dot = name.LastIndexOf('.');
        bool hasExtension = dot > 0 && dot < name.Length - 1;
        return new PlaylistEntry {
            Filename = filename, Name = name,
            FileStem = hasExtension ? name.Substring(0, dot) : name,
            Extension = hasExtension ? name.Substring(dot) : string.Empty,
            PlaylistTitle = string.IsNullOrWhiteSpace(title) || title == name || title == filename ? null : title.Trim()
        };
    }

    private void RequestLocalMetadata()
    {
        foreach (var entry in playlist)
        {
            string path = LocalMediaPath(entry.Filename);
            if (path == null) continue;
            if (!localFiles.TryGetValue(path, out entry.LocalInfo))
            {
                entry.LocalInfo = new LocalMediaInfo(path);
                localFiles.Add(path, entry.LocalInfo);
                metadataRequests.Add(entry.LocalInfo);
            }
        }
    }

    private string LocalMediaPath(string filename)
    {
        if (filename.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            Uri uri;
            if (!Uri.TryCreate(filename, UriKind.Absolute, out uri) || uri.IsUnc)
                return null;
            filename = uri.LocalPath;
        }
        if (filename.Length == 0 || filename == "-" || filename.Contains("://"))
            return null;
        filename = filename.Replace('/', '\\');
        if (filename.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        try
        {
            if (filename.Length >= 3 && filename[1] == ':' && filename[2] == '\\')
                return Path.GetFullPath(filename);
            if (!string.IsNullOrEmpty(workingDirectory) && filename.IndexOf(':') < 0)
            {
                string path = Path.GetFullPath(Path.Combine(workingDirectory, filename));
                if (path.Length >= 3 && path[1] == ':' && path[2] == '\\')
                    return path;
            }
        }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        catch (PathTooLongException) { }
        return null;
    }

    private void ReadLocalMetadata()
    {
        foreach (var file in metadataRequests.GetConsumingEnumerable())
        {
            if (stopReadingMetadata)
                return;
            try { file.Read(); }
            finally { file.ReadFinished = true; }
            if (Interlocked.Exchange(ref metadataRepaintQueued, 1) == 0)
                OnUiThread(delegate
                {
                    Interlocked.Exchange(ref metadataRepaintQueued, 0);
                    RefreshMetadataDisplay();
                });
        }
    }

    private void RefreshMetadataDisplay()
    {
        ScheduleOrderCheck();
        if ((showingFiles ? playlistFilter : filter.Text).Trim().Length > 0)
            RenderPlaylist(true);
        else
            list.Invalidate();
    }

    private string DisplayDuration(PlaylistEntry entry)
    {
        long seconds = DurationSeconds(entry);
        if (seconds < 0) return "—";

        return string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}:{2:D2}",
            seconds / 3600, seconds / 60 % 60, seconds % 60);
    }

    private void RenderPlaylist(bool keepScroll)
    {
        string query = (showingFiles ? playlistFilter : filter.Text).Trim();
        int topIndex = list.TopIndex;
        object topId = keepScroll && topIndex >= 0 && topIndex < list.Items.Count
            ? ((PlaylistEntry)list.Items[topIndex]).Id : null;
        int previousTop = 0;
        var selectedIds = new HashSet<object>();
        foreach (PlaylistEntry entry in list.SelectedItems)
            selectedIds.Add(entry.Id);
        if (list.Items.Count == 0) queueSelectionCleared = false;
        bool chooseFallback = !queueSelectionCleared || !keepScroll;
        object caretId = QueueMarkerId(GetCaretIndex), anchorId = QueueMarkerId(GetAnchorIndex);
        int caretIndex = -1, anchorIndex = -1;
        int activeIndex = -1;
        updating = true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var entry in playlist)
            {
                if (query.Length > 0 && entry.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0
                    && entry.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0)
                    continue;

                int index = list.Items.Add(entry);
                if (entry.Active)
                    activeIndex = index;
                if (selectedIds.Contains(entry.Id))
                    list.SetSelected(index, true);
                if (Equals(entry.Id, caretId)) caretIndex = index;
                if (Equals(entry.Id, anchorId)) anchorIndex = index;
                if (topId != null && Equals(entry.Id, topId))
                    previousTop = index;
            }

            if (list.Items.Count > 0)
            {
                if (chooseFallback && list.SelectedIndices.Count == 0)
                {
                    int fallback = activeIndex >= 0 ? activeIndex : (query.Length > 0 ? 0 : -1);
                    if (fallback >= 0)
                    {
                        list.SetSelected(fallback, true);
                        caretIndex = anchorIndex = fallback;
                    }
                }
                if (caretIndex < 0) caretIndex = list.SelectedIndex;
                if (anchorIndex < 0) anchorIndex = caretIndex;
                if (anchorIndex >= 0) ListMessage(list.Handle, SetAnchorIndex, new IntPtr(anchorIndex), IntPtr.Zero);
                if (caretIndex >= 0) ListMessage(list.Handle, SetCaretIndex, new IntPtr(caretIndex), IntPtr.Zero);
                list.TopIndex = previousTop;
            }
        }
        finally
        {
            list.EndUpdate();
            updating = false;
            UpdateButtons();
        }

        if (!connected)
            SetStatus("連接 mpv 中...");
        else if (playlist.Count == 0)
            SetStatus("播放清單是空的.");
        else if (list.Items.Count == 0)
            SetStatus("找不到符合的項目.");
        else
            SetStatus(string.Empty);
        columns.Invalidate();
    }

    // A multi-select Windows list has a keyboard caret and a separate Shift range anchor.
    private const int SetAnchorIndex = 0x019c, GetAnchorIndex = 0x019d;
    private const int SetCaretIndex = 0x019e, GetCaretIndex = 0x019f;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ListMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    private int QueueMarkerIndex(int message)
    {
        return list.IsHandleCreated ? ListMessage(list.Handle, message, IntPtr.Zero, IntPtr.Zero).ToInt32() : -1;
    }

    private object QueueMarkerId(int message)
    {
        int index = QueueMarkerIndex(message);
        return index >= 0 && index < list.Items.Count ? ((PlaylistEntry)list.Items[index]).Id : null;
    }

    private void SetStatus(string text)
    {
        status.Text = text;
        status.Visible = text.Length > 0;
    }

    private static object Field(Dictionary<string, object> entry, string key)
    {
        object value;
        return entry.TryGetValue(key, out value) ? value : null;
    }

    private static string DisplayName(string filename)
    {
        Uri uri;
        if (filename.IndexOf("://", StringComparison.Ordinal) >= 0 && Uri.TryCreate(filename, UriKind.Absolute, out uri))
        {
            if (uri.IsFile) filename = uri.LocalPath;
            else
            {
                string path = uri.AbsolutePath.TrimEnd('/');
                return path.Length == 0 ? string.Empty : Uri.UnescapeDataString(path.Substring(path.LastIndexOf('/') + 1));
            }
        }

        int separator = filename.LastIndexOfAny(new[] { '\\', '/' });
        return separator < 0 ? filename : filename.Substring(separator + 1);
    }

    private PlaylistEntry SelectedEntry
    {
        get
        {
            int index = QueueMarkerIndex(GetCaretIndex);
            if (index >= 0 && index < list.Items.Count && list.GetSelected(index))
                return (PlaylistEntry)list.Items[index];
            return list.SelectedItem as PlaylistEntry;
        }
    }

    private void UpdateButtons()
    {
        if (updating)
            return;

        var entry = SelectedEntry;
        bool canAct = connected && entry != null && entry.Id != null;
        if (filesTab != null) filesTab.Enabled = connected && workingDirectory != null;
        add.Enabled = connected && (!showingFiles || HasSelectedBrowserFiles);
        play.Enabled = remove.Enabled = canAct;
        bool single = canAct && list.SelectedIndices.Count == 1;
        moveUp.Enabled = single && entry.FullIndex > 0;
        moveDown.Enabled = single && entry.FullIndex < playlist.Count - 1;
    }

    private void Browse()
    {
        using (var picker = new OpenFileDialog())
        {
            picker.Title = "加入檔案到播放清單";
            picker.Multiselect = true;
            picker.CheckFileExists = true;
            picker.Filter = "媒體檔案|*.mp4;*.mkv;*.webm;*.avi;*.mov;*.m4v;*.ts;*.m2ts;*.mpg;*.mpeg;*.wmv;*.flv;*.3gp;*.flac;*.wav;*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff;*.ape;*.mka;*.m3u;*.m3u8;*.pls|所有檔案|*.*";
            if (picker.ShowDialog(this) != DialogResult.OK)
                return;

            AppendPaths(picker.FileNames, playIfIdle: true);
        }
    }

    private void EnableFileDrop(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += ShowDropEffect;
        target.DragOver += ShowDropEffect;
        target.DragDrop += delegate(object sender, DragEventArgs e)
        {
            ShowDropEffect(sender, e);
            if (e.Effect != DragDropEffects.Copy)
                return;
            var paths = e.Data.GetData(DataFormats.FileDrop, false) as string[];
            if (paths != null)
                AppendPaths(paths);
        };
    }

    private void ShowDropEffect(object sender, DragEventArgs e)
    {
        bool acceptsFiles = connected && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop, false);
        e.Effect = acceptsFiles ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
    }

    private void AppendPaths(string[] paths, bool playIfIdle = false)
    {
        // The IPC writer enumerates the batch in order, so checking a
        // directory or playlist on a network share won't stall the drop.
        connection.Send(AppendCommands(paths, playIfIdle));
    }

    private static IEnumerable<object[]> AppendCommands(string[] paths, bool playIfIdle)
    {
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string command = ExpandPlaylist(path) ? "loadlist" : "loadfile";
            yield return new object[] { command, path, playIfIdle ? "append+play" : "append" };
            playIfIdle = false;
        }
    }

    private static bool ExpandPlaylist(string path)
    {
        if (Directory.Exists(path)) return true;
        string extension = Path.GetExtension(path);
        if (string.Equals(extension, ".pls", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase)) return false;

        // HLS shares the M3U format. Give the manifest to the media demuxer
        // so that its segments and variant streams play as one item.
        try
        {
            using (var reader = File.OpenText(path))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                    if (line.StartsWith("#EXT-X-", StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        return true;
    }

    private void PlaySelected()
    {
        if (play.Enabled)
            SendForEntry("play", SelectedEntry);
    }

    private void RemoveSelected()
    {
        if (!remove.Enabled) return;
        var ids = new List<string>(list.SelectedItems.Count);
        foreach (PlaylistEntry entry in list.SelectedItems)
            if (entry.Id != null) ids.Add(Convert.ToString(entry.Id, CultureInfo.InvariantCulture));
        if (ids.Count > 0)
            connection.Send(new object[] { "script-message-to", "playlist_panel", "remove-items", string.Join(",", ids) });
    }

    private void MoveSelectedUp()
    {
        if (moveUp.Enabled)
            SendForEntry("up", SelectedEntry);
    }

    private void MoveSelectedDown()
    {
        if (moveDown.Enabled)
            SendForEntry("down", SelectedEntry);
    }

    private void SendForEntry(string action, PlaylistEntry entry)
    {
        if (action == "up" || action == "down") ClearSortIndicator();
        if (entry != null && entry.Id != null)
            connection.Send(new object[] { "script-message-to", "playlist_panel", "item", action,
                Convert.ToString(entry.Id, CultureInfo.InvariantCulture) });
    }

    private void SelectVisibleRows()
    {
        updating = true;
        try
        {
            if (showingFiles)
            {
                browserList.Focus();
                browserList.BeginUpdate();
                try { foreach (ListViewItem row in browserList.Items) row.Selected = true; }
                finally { browserList.EndUpdate(); }
            }
            else
            {
                list.Focus();
                int firstVisible = list.TopIndex;
                list.BeginUpdate();
                try
                {
                    for (int i = 0; i < list.Items.Count; ++i) list.SetSelected(i, true);
                    if (firstVisible >= 0 && firstVisible < list.Items.Count) list.TopIndex = firstVisible;
                    queueSelectionCleared = list.Items.Count == 0;
                }
                finally { list.EndUpdate(); }
            }
        }
        finally { updating = false; UpdateButtons(); }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData == Keys.F8)
        {
            Close();
            return true;
        }

        if (keyData == (Keys.Control | Keys.F))
        {
            filter.Focus();
            filter.SelectAll();
            return true;
        }

        if (keyData == (Keys.Control | Keys.A))
        {
            if (filter.Focused) filter.SelectAll();
            else if (showingFiles && folderAddress.Focused) folderAddress.SelectAll();
            else SelectVisibleRows();
            return true;
        }

        if (showingFiles)
            return FileBrowserKey(keyData) || base.ProcessCmdKey(ref message, keyData);

        if (keyData == Keys.Escape && filter.TextLength > 0)
        {
            filter.Clear();
            list.Focus();
            return true;
        }

        if (filter.Focused && keyData == Keys.Down && list.Items.Count > 0)
        {
            list.Focus();
            if (list.SelectedIndex < 0)
                list.SelectedIndex = 0;
            return true;
        }

        if ((list.Focused || filter.Focused) && keyData == Keys.Enter)
        {
            PlaySelected();
            return true;
        }

        if (list.Focused)
        {
            switch (keyData)
            {
                case Keys.Delete: RemoveSelected(); return true;
                case Keys.Alt | Keys.Up: MoveSelectedUp(); return true;
                case Keys.Alt | Keys.Down: MoveSelectedDown(); return true;
            }
        }

        return base.ProcessCmdKey(ref message, keyData);
    }

    private sealed class PlaylistEntry
    {
        public object Id;
        public int FullIndex;
        public string Filename;
        public LocalMediaInfo LocalInfo;
        public string Name;
        public string FileStem, Extension, PlaylistTitle, PlaybackTitle;
        public string Title {
            get { return PlaybackTitle ?? (LocalInfo == null ? null : LocalInfo.Title) ?? PlaylistTitle
                ?? (FileStem.Length > 0 ? FileStem : Filename); }
        }
        public bool Active;

        public override string ToString()
        {
            return Title;
        }
    }
}

internal sealed class LocalMediaInfo
{
    private const uint HandlerPropertiesOnly = 1;
    private const ushort UnsignedLongLong = 21;
    private static readonly Guid MediaPropertySet = new Guid("64440490-4C8B-11D1-8B70-080036B11A03");
    private static readonly Guid SummaryPropertySet = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9");
    private readonly string path;
    public volatile string Title;
    public volatile bool ReadFinished;
    public long Seconds = -1;

    public LocalMediaInfo(string path)
    {
        this.path = path;
    }

    public void Read()
    {
        if (!File.Exists(path))
            return;

        try { ReadShellMetadata(); }
        catch (COMException) { }
        if (Title == null || Interlocked.Read(ref Seconds) < 0)
            PlaylistPanel.MediaInfoReport.ReadMissingMetadata(path, this);
    }

    private void ReadShellMetadata()
    {
        Guid interfaceId = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        int result = SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, HandlerPropertiesOnly, ref interfaceId, out store);
        if (result < 0 || store == null)
            return;

        var key = new PropertyKey { FormatId = MediaPropertySet, PropertyId = 3 };
        var value = new PropVariant();
        try
        {
            result = store.GetValue(ref key, out value);
            if (result >= 0 && value.Type == UnsignedLongLong && value.Ticks != 0)
                Interlocked.Exchange(ref Seconds, (long)(value.Ticks / (ulong)TimeSpan.TicksPerSecond));

            PropVariantClear(ref value);
            key = new PropertyKey { FormatId = SummaryPropertySet, PropertyId = 2 };
            if (store.GetValue(ref key, out value) >= 0 && value.Type == 31 && value.Pointer != IntPtr.Zero)
            {
                string title = Marshal.PtrToStringUni(value.Pointer);
                if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
            }
        }
        finally
        {
            PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public ulong Ticks;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, uint flags,
        ref Guid interfaceId, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}

internal sealed class MpvConnection : IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly BlockingCollection<IEnumerable<object[]>> queue = new BlockingCollection<IEnumerable<object[]>>();
    private readonly Action<Dictionary<string, object>> onPacket;
    private readonly Action<bool> onEnded;
    private int disposed;

    public MpvConnection(string pipeName, Action<Dictionary<string, object>> onPacket, Action<bool> onEnded)
    {
        this.onPacket = onPacket;
        this.onEnded = onEnded;
        pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    }

    public void Start()
    {
        Send(new object[] { "observe_property", 1, "playlist" },
            new object[] { "script-message-to", "playlist_panel", "state" });
        Task.Run((Action)ReadPackets);
    }

    public void Send(params object[][] commands)
    {
        Send((IEnumerable<object[]>)commands);
    }

    public void Send(IEnumerable<object[]> commands)
    {
        try
        {
            queue.Add(commands);
        }
        catch (InvalidOperationException)
        {
            // mpv disconnected while a UI action was in progress.
        }
    }

    private void ReadPackets()
    {
        bool hadConnected = false;
        try
        {
            pipe.Connect(5000);
            hadConnected = true;
            Task.Run((Action)WritePackets);
            var serializer = NewSerializer();
            using (var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Dictionary<string, object> packet;
                    try
                    {
                        packet = serializer.DeserializeObject(line) as Dictionary<string, object>;
                    }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }

                    if (packet != null)
                        onPacket(packet);
                }
            }
        }
        catch (IOException) { }
        catch (TimeoutException) { }
        catch (ObjectDisposedException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            Dispose();
            onEnded(hadConnected);
        }
    }

    private void WritePackets()
    {
        try
        {
            var serializer = NewSerializer();
            int requestId = 0;
            using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true))
            {
                writer.NewLine = "\n";
                writer.AutoFlush = true;
                foreach (var batch in queue.GetConsumingEnumerable())
                {
                    foreach (var command in batch)
                        writer.WriteLine(serializer.Serialize(new { command = command, request_id = ++requestId }));
                }
            }
        }
        catch (IOException) { Dispose(); }
        catch (ObjectDisposedException) { Dispose(); }
    }

    private static JavaScriptSerializer NewSerializer()
    {
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        queue.CompleteAdding();
        pipe.Dispose();
    }
}
