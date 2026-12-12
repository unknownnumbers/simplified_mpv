using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal sealed partial class PlaylistPanel
{
    private string[] QueueDuplicateGroups()
    {
        var files = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var inputs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (PlaylistEntry entry in playlist)
        {
            if (entry.Id == null || string.IsNullOrEmpty(entry.Filename) || entry.Filename == "-") continue;
            // Match Windows paths case-insensitively, while URL paths and queries remain case-sensitive.
            string path = BrowserMediaPath(entry.Filename);
            var groups = path == null ? inputs : files;
            string key = path ?? entry.Filename;
            List<string> ids;
            if (!groups.TryGetValue(key, out ids))
                groups.Add(key, ids = new List<string>());
            ids.Add(Convert.ToString(entry.Id, CultureInfo.InvariantCulture));
        }
        return files.Values.Concat(inputs.Values).Where(ids => ids.Count > 1)
            .Select(ids => string.Join(",", ids)).ToArray();
    }

    private void RemoveQueueDuplicates()
    {
        if (!connected) return;
        string[] groups = QueueDuplicateGroups();
        if (groups.Length == 0) return;

        ClearSortIndicator();
        var command = new List<object> { "script-message-to", "playlist_panel", "remove-duplicates" };
        command.AddRange(groups);
        connection.Send(command.ToArray());
    }
}
