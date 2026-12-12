using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    internal const string FolderPlaylistEnabledProperty = "user-data/folder-playlist/enabled";
    internal const string FolderPlaylistSortProperty = "user-data/folder-playlist/sort";
    private bool folderPlaylistEnabled;
    private string folderPlaylistSort = "filename-asc";

    private ToolStripMenuItem CreateFolderPlaylistMenu()
    {
        var settings = new ToolStripMenuItem("開啟單檔的設定");
        var folder = new ToolStripMenuItem("載入同資料夾媒體");
        folder.Click += delegate {
            connection.Send(new object[] { "script-message-to", "folder_playlist", "toggle" });
        };

        var sort = new ToolStripMenuItem("預設排序");
        foreach (string key in ColumnKeys)
        {
            if (key == PositionColumn) continue;
            AddFolderSort(sort, key, "asc", "升序");
            AddFolderSort(sort, key, "desc", "降序");
        }
        settings.DropDownItems.Add(folder);
        settings.DropDownItems.Add(sort);
        settings.DropDownOpening += delegate { folder.Checked = folderPlaylistEnabled; };
        sort.DropDownOpening += delegate {
            foreach (ToolStripMenuItem option in sort.DropDownItems)
                option.Checked = (string)option.Tag == folderPlaylistSort;
        };
        return settings;
    }

    private void AddFolderSort(ToolStripMenuItem menu, string key, string direction, string label)
    {
        string value = key + "-" + direction;
        var option = new ToolStripMenuItem(ColumnLabels[key] + label) { Tag = value };
        option.Click += delegate {
            connection.Send(new object[] { "script-message-to", "folder_playlist", "set-sort", value });
        };
        menu.DropDownItems.Add(option);
    }
}
