using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed partial class PlaylistPanel
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string first, string second);

    private static readonly IComparer<string> QueueTextComparer =
        Comparer<string>.Create((a, b) => StrCmpLogicalW(a ?? "", b ?? ""));

    private string[] requestedOrder;
    private string sortEditToken;
    private bool awaitingLocalMetadata;
    private readonly System.Windows.Forms.Timer orderCheck = new System.Windows.Forms.Timer { Interval = 300 };

    private void RequestQueueMove(IList<string> selectedIds, string targetId, bool after)
    {
        if (!connected || selectedIds.Count == 0 || selectedIds.Contains(targetId)) return;
        ClearSortIndicator();
        connection.Send(new object[] { "script-message-to", "playlist_panel", "move-items",
            string.Join(",", selectedIds), targetId ?? "", after ? "after" : "before" });
    }

    private long DurationSeconds(PlaylistEntry entry)
    {
        long seconds;
        if (playbackDurations.TryGetValue(Convert.ToString(entry.Id, CultureInfo.InvariantCulture), out seconds))
            return seconds;
        return entry.LocalInfo == null ? -1 : Interlocked.Read(ref entry.LocalInfo.Seconds);
    }

    private string[] SortedQueue(string key, bool descending)
    {
        return SortEntries(playlist, key, descending, DurationSeconds)
            .Select(row => Convert.ToString(row.Id, CultureInfo.InvariantCulture)).ToArray();
    }

    private static IEnumerable<PlaylistEntry> SortEntries(IEnumerable<PlaylistEntry> entries,
        string key, bool descending, Func<PlaylistEntry, long> durationSeconds)
    {
        if (key == "duration")
        {
            // Snapshot the asynchronous duration once per row. Stable ordering
            // preserves the previous queue order among ties in either direction.
            var knownFirst = entries.Select(row => new { Row = row, Seconds = durationSeconds(row) })
                .OrderBy(item => item.Seconds < 0);
            return (descending ? knownFirst.ThenByDescending(item => item.Seconds)
                : knownFirst.ThenBy(item => item.Seconds)).Select(item => item.Row);
        }

        Func<PlaylistEntry, string> text;
        switch (key)
        {
            case "title": text = row => row.Title; break;
            case "filename": text = row => row.FileStem; break;
            case "extension": text = row => row.Extension; break;
            default: throw new ArgumentOutOfRangeException("key");
        }
        return descending ? entries.OrderByDescending(text, QueueTextComparer) : entries.OrderBy(text, QueueTextComparer);
    }

    private bool MatchesQueue(string[] ids)
    {
        if (ids == null || playlist.Count != ids.Length) return false;
        for (int i = 0; i < ids.Length; ++i)
            if (Convert.ToString(playlist[i].Id, CultureInfo.InvariantCulture) != ids[i]) return false;
        return true;
    }

    private void RequestQueueSort(string key, bool descending, bool finishingSort = false)
    {
        if (!connected || playlist.Count < 2) { ClearSortIndicator(); return; }
        string expected = finishingSort ? string.Join(",", requestedOrder) : "";
        if (!finishingSort) sortEditToken = Guid.NewGuid().ToString("N");
        awaitingLocalMetadata = (key == "duration" || key == "title") &&
            playlist.Any(row => row.LocalInfo != null && !row.LocalInfo.ReadFinished);
        requestedOrder = SortedQueue(key, descending);
        // Send even if this snapshot matches. A previous click may still be in flight.
        connection.Send(new object[] { "script-message-to", "playlist_panel", "order-items",
            string.Join(",", requestedOrder), sortEditToken, expected });
    }

    private void ScheduleOrderCheck()
    {
        if (activeSortColumn == null) return;
        orderCheck.Stop();
        orderCheck.Start();
    }

    private void CheckSettledOrder(object sender, EventArgs e)
    {
        orderCheck.Stop();
        if (activeSortColumn == null) return;
        if (!MatchesQueue(requestedOrder)) { ClearSortIndicator(); return; }
        if (awaitingLocalMetadata)
        {
            if (playlist.Any(row => row.LocalInfo != null && !row.LocalInfo.ReadFinished)) return;
            RequestQueueSort(activeSortColumn, sortDescending, true);
        }
        else if (!MatchesQueue(SortedQueue(activeSortColumn, sortDescending)))
            ClearSortIndicator();
    }
}
