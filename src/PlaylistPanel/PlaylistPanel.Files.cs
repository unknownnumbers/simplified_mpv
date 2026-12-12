using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    private static readonly HashSet<string> MediaExtensions = new HashSet<string>((
        "aac ac3 aif aiff alac amr ape au dff dsf dts eac3 flac m4a m4b mka mp1 mp2 mp3 mpc oga ogg ogm opus tak thd tta wav weba wma wv " +
        "3g2 3gp asf avi flv iso ivf m2t m2ts m4v mj2 mkv mov mp4 mpeg mpg mts mxf ogv rm rmvb ts vob webm wmv y4m").Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PlaylistExtensions = new HashSet<string>(
        "cue edl m3u m3u8 pls strm".Split(' '), StringComparer.OrdinalIgnoreCase);
    private readonly Panel listPages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TableLayoutPanel filePage = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TextBox folderAddress = new TextBox();
    private const string BrowserFilesFormat = "mpv.PlaylistPanel.BrowserFiles";
    private readonly ListView browserList = new ListView();
    private readonly Label fileStatus = new Label();
    private Button queueTab, filesTab;
    private Control queueView;
    private bool showingFiles, showingDrives;
    private string playlistFilter = "", browserFilter = "", folderPath;
    private List<FileSystemInfo> folderEntries = new List<FileSystemInfo>();
    private int folderRequest;

    private Control BuildViews(Control search, Control attachmentControls, Control queuePage)
    {
        queueView = queuePage;
        var modes = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 4), ColumnCount = 4 };
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        modes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        queueTab = CreateButton("播放清單", delegate { SetFileView(false); });
        queueTab.AllowDrop = true;
        queueTab.DragEnter += QueueTabDragOver;
        queueTab.DragOver += QueueTabDragOver;
        queueTab.DragDrop += QueueTabDrop;
        filesTab = CreateButton("檔案列表", delegate { SetFileView(true); });
        queueTab.BackColor = SelectedColor;
        modes.Controls.Add(queueTab, 0, 0);
        modes.Controls.Add(filesTab, 1, 0);
        modes.Controls.Add(attachmentControls, 3, 0);

        var addressBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 5, 0, 4), ColumnCount = 3 };
        addressBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        addressBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        addressBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        addressBar.Controls.Add(CreateButton("上層", BrowseParent), 0, 0);
        folderAddress.Dock = DockStyle.Fill;
        folderAddress.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        folderAddress.BackColor = SurfaceColor;
        folderAddress.ForeColor = TextColor;
        folderAddress.AccessibleName = "資料夾路徑";
        addressBar.Controls.Add(folderAddress, 1, 0);
        addressBar.Controls.Add(CreateButton("目前檔案位置", BrowsePlayingFolder), 2, 0);

        browserList.Dock = DockStyle.Fill;
        browserList.Margin = Padding.Empty;
        browserList.BorderStyle = BorderStyle.None;
        browserList.View = View.Details;
        browserList.Columns.Add("檔案");
        browserList.HeaderStyle = ColumnHeaderStyle.None;
        browserList.FullRowSelect = true;
        browserList.HideSelection = false;
        browserList.MultiSelect = true;
        browserList.BackColor = SurfaceColor;
        browserList.ForeColor = TextColor;
        browserList.AccessibleName = "資料夾與媒體檔案";
        browserList.OwnerDraw = true;
        var rowImages = new ImageList();
        Action updateRowSize = delegate {
            rowImages.ImageSize = new Size(1, Math.Min(256, ScalePixels(RowHeight, browserList.DeviceDpi)));
            browserList.SmallImageList = rowImages;
        };
        browserList.HandleCreated += delegate { updateRowSize(); };
        browserList.DpiChangedAfterParent += delegate { updateRowSize(); };
        browserList.Disposed += delegate { rowImages.Dispose(); };
        browserList.ClientSizeChanged += delegate { browserList.Columns[0].Width = browserList.ClientSize.Width; };
        browserList.DrawSubItem += DrawBrowserRow;
        browserList.SelectedIndexChanged += delegate { if (showingFiles && !updating) UpdateButtons(); };
        browserList.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
            var row = browserList.GetItemAt(e.X, e.Y);
            if (e.Button == MouseButtons.Left && row != null) OpenBrowserItem((FileSystemInfo)row.Tag);
        };
        browserList.ItemDrag += StartBrowserDrag;
        fileStatus.Dock = DockStyle.Fill;
        fileStatus.AutoSize = true;
        fileStatus.ForeColor = MutedColor;
        filePage.ColumnCount = 1;
        filePage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filePage.RowCount = 3;
        filePage.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filePage.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filePage.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filePage.Controls.Add(addressBar, 0, 0);
        filePage.Controls.Add(browserList, 0, 1);
        filePage.Controls.Add(fileStatus, 0, 2);
        filePage.Visible = false;
        listPages.Controls.Add(queuePage);
        listPages.Controls.Add(filePage);
        var view = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 8), ColumnCount = 1, RowCount = 3 };
        view.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        view.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        view.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        view.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        view.Controls.Add(modes, 0, 0);
        view.Controls.Add(search, 0, 1);
        view.Controls.Add(listPages, 0, 2);
        return view;
    }

    private void SetFileView(bool files, bool focusView = true)
    {
        if (files == showingFiles) return;
        if (files) playlistFilter = filter.Text;
        else browserFilter = filter.Text;
        showingFiles = files;
        queueTab.BackColor = files ? SurfaceColor : SelectedColor;
        filesTab.BackColor = files ? SelectedColor : SurfaceColor;
        queueView.Visible = !files;
        filePage.Visible = files;
        add.Text = files ? "加入清單" : "加入檔案";
        filter.AccessibleName = files ? "搜尋檔案列表" : "搜尋播放清單";
        filter.Text = files ? browserFilter : playlistFilter;
        if (files)
        {
            if (showingDrives) ShowDrives();
            else if (folderPath == null) BrowsePlayingFolder();
            else LoadBrowserFolder(folderPath, null);
            if (focusView) browserList.Focus();
        }
        else if (focusView) list.Focus();
        UpdateButtons();
    }

    private string BrowserMediaPath(string filename)
    {
        string local = LocalMediaPath(filename);
        if (local != null) return local;
        Uri uri;
        if (Uri.TryCreate(filename, UriKind.Absolute, out uri) && uri.IsFile && uri.IsUnc)
            return uri.LocalPath;
        return null;
    }

    private void BrowsePlayingFolder()
    {
        PlaylistEntry active = playlist.Find(entry => entry.Active);
        string playing = active == null ? null : BrowserMediaPath(active.Filename);
        string parent = playing == null ? null : Path.GetDirectoryName(playing);
        LoadBrowserFolder(parent ?? workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), playing);
    }

    private void BrowseParent()
    {
        if (folderPath == null) return;
        var parent = Directory.GetParent(folderPath);
        if (parent != null) LoadBrowserFolder(parent.FullName, folderPath);
        else ShowDrives();
    }

    private void ShowDrives()
    {
        ++folderRequest;
        string previous = folderPath;
        showingDrives = true;
        folderPath = null;
        folderAddress.Text = "";
        folderEntries = new List<FileSystemInfo>();
        foreach (string drive in Directory.GetLogicalDrives())
            folderEntries.Add(new DirectoryInfo(drive));
        RenderFileList(previous);
    }

    private async void LoadBrowserFolder(string path, string selected)
    {
        int request = ++folderRequest;
        fileStatus.Text = "讀取資料夾中...";
        try
        {
            string target = Path.GetFullPath(Path.Combine(folderPath ?? Environment.CurrentDirectory, path.Trim().Trim('"')));
            var entries = await Task.Run(delegate {
                var result = new List<FileSystemInfo>();
                foreach (var item in new DirectoryInfo(target).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    string extension = item.Extension.TrimStart('.');
                    if (item is DirectoryInfo || MediaExtensions.Contains(extension) || PlaylistExtensions.Contains(extension))
                        result.Add(item);
                }
                result.Sort(delegate(FileSystemInfo a, FileSystemInfo b) {
                    bool aDir = a is DirectoryInfo, bDir = b is DirectoryInfo;
                    return aDir == bDir ? StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name) : (aDir ? -1 : 1);
                });
                return result;
            });
            if (IsDisposed || request != folderRequest) return;
            folderEntries = entries;
            showingDrives = false;
            folderPath = target;
            folderAddress.Text = target;
            RenderFileList(selected);
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                    ex is ArgumentException || ex is NotSupportedException)) throw;
            if (!IsDisposed && request == folderRequest)
                fileStatus.Text = "無法開啟資料夾. " + ex.Message;
        }
    }

    private bool HasSelectedBrowserFiles
    {
        get {
            foreach (ListViewItem row in browserList.SelectedItems)
                if (row.Tag is FileInfo) return true;
            return false;
        }
    }

    private void RenderFileList(string selected = null)
    {
        if (!showingFiles) return;
        var selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (selected != null) selection.Add(selected);
        else foreach (ListViewItem row in browserList.SelectedItems)
            selection.Add(((FileSystemInfo)row.Tag).FullName);
        string query = filter.Text.Trim();
        browserList.BeginUpdate();
        try
        {
            browserList.Items.Clear();
            foreach (var item in folderEntries)
            {
                if (item.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                string label = item is DirectoryInfo ? item.Name.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar : item.Name;
                var row = new ListViewItem(label) { Tag = item };
                browserList.Items.Add(row);
                if (selection.Contains(item.FullName)) row.Selected = true;
            }
        }
        finally { browserList.EndUpdate(); }
        fileStatus.Text = browserList.Items.Count > 0 ? "" : (query.Length > 0 ? "找不到符合的項目." : "此資料夾沒有媒體檔案或子資料夾.");
        UpdateButtons();
    }

    private void DrawBrowserRow(object sender, DrawListViewSubItemEventArgs e)
    {
        var entry = (FileSystemInfo)e.Item.Tag;
        bool selected = e.Item.Selected;
        using (var brush = new SolidBrush(selected ? SelectedColor : SurfaceColor))
            e.Graphics.FillRectangle(brush, e.Bounds);
        Rectangle text = Rectangle.Inflate(e.Bounds, -ScalePixels(ColumnOuterPadding, browserList.DeviceDpi), 0);
        TextRenderer.DrawText(e.Graphics, e.Item.Text, browserList.Font, text, entry is DirectoryInfo ? AccentColor : TextColor,
            RowTextFlags | TextFormatFlags.EndEllipsis);
        if (browserList.Focused && e.Item.Focused)
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, TextColor, selected ? SelectedColor : SurfaceColor);
    }

    private void OpenBrowserItem(FileSystemInfo entry)
    {
        if (entry is DirectoryInfo) { LoadBrowserFolder(entry.FullName, null); return; }
        if (entry == null || !connected) return;
        var existing = playlist.Find(row => string.Equals(BrowserMediaPath(row.Filename), entry.FullName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            connection.Send(new object[] { "script-message-to", "playlist_panel", "item", "play", existing.Id.ToString() });
        else
            connection.Send(new object[] { "script-message-to", "playlist_panel", "play-path", entry.FullName,
                MediaExtensions.Contains(entry.Extension.TrimStart('.')) ? "media" : "playlist" });
    }

    private string[] SelectedBrowserFiles()
    {
        var paths = new List<string>();
        foreach (ListViewItem row in browserList.SelectedItems)
        {
            var file = row.Tag as FileInfo;
            if (file != null) paths.Add(file.FullName);
        }
        return paths.ToArray();
    }

    private void AddBrowserFiles()
    {
        if (connected) AppendPaths(SelectedBrowserFiles());
    }

    private bool CanAppendBrowserContext(Control source)
    {
        return connected && source == browserList && source == mediaContextSource && browserContextFiles.Length > 0;
    }

    private void AppendBrowserContext(Control source)
    {
        if (!CanAppendBrowserContext(source)) return;
        AppendPaths(browserContextFiles);
        fileStatus.Text = string.Format("已加入播放清單 ({0})", browserContextFiles.Length);
    }

    private void StartBrowserDrag(object sender, ItemDragEventArgs e)
    {
        var row = e.Item as ListViewItem;
        if (e.Button != MouseButtons.Left || !connected || row == null || !(row.Tag is FileInfo)) return;
        string[] paths = SelectedBrowserFiles();
        if (paths.Length == 0) return;
        var data = new DataObject();
        data.SetData(BrowserFilesFormat, false, paths);
        browserList.DoDragDrop(data, DragDropEffects.Copy);
    }

    private void QueueTabDragOver(object sender, DragEventArgs e)
    {
        if (e.Data != null && e.Data.GetDataPresent(BrowserFilesFormat, false))
            e.Effect = connected ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
        else ShowDropEffect(sender, e);
    }

    private void QueueTabDrop(object sender, DragEventArgs e)
    {
        QueueTabDragOver(sender, e);
        if (e.Effect != DragDropEffects.Copy) return;
        bool fromBrowser = e.Data.GetDataPresent(BrowserFilesFormat, false);
        var paths = e.Data.GetData(fromBrowser ? BrowserFilesFormat : DataFormats.FileDrop, false) as string[];
        if (paths == null || paths.Length == 0) return;
        AppendPaths(paths);
        if (fromBrowser) fileStatus.Text = string.Format("已加入播放清單 ({0})", paths.Length);
    }

    private bool FileBrowserKey(Keys key)
    {
        if (key == (Keys.Alt | Keys.Up)) { BrowseParent(); return true; }
        if (key == Keys.Enter && folderAddress.Focused) { LoadBrowserFolder(folderAddress.Text, null); return true; }
        if (key == Keys.Escape && filter.Focused) { filter.Clear(); browserList.Focus(); return true; }
        if (key == Keys.Down && filter.Focused && browserList.Items.Count > 0)
        {
            browserList.Focus();
            if (browserList.SelectedItems.Count == 0)
                browserList.Items[0].Focused = browserList.Items[0].Selected = true;
            return true;
        }
        if (key == Keys.Enter && (browserList.Focused || filter.Focused))
        {
            var row = browserList.FocusedItem;
            if ((row == null || !row.Selected) && browserList.SelectedItems.Count > 0) row = browserList.SelectedItems[0];
            if (row != null && row.Selected) OpenBrowserItem((FileSystemInfo)row.Tag);
            return true;
        }
        return false;
    }
}
