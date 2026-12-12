using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Web.Script.Serialization;

internal sealed partial class PlaylistPanel
{
    internal static int WriteFolderEntries(string path, string sort)
    {
        string[] order = sort.Split('-');
        if (order.Length != 2 || order[0] == PositionColumn || !ColumnLabels.ContainsKey(order[0]) ||
            (order[1] != "asc" && order[1] != "desc")) return 2;

        try
        {
            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (!Uri.TryCreate(path, UriKind.Absolute, out uri) || !uri.IsFile) return 2;
                path = uri.LocalPath;
            }
            if (!Path.IsPathRooted(path)) return 2;
            var selected = new FileInfo(path);
            if (!selected.Exists || !MediaExtensions.Contains(selected.Extension.TrimStart('.'))) return 0;

            var rows = selected.Directory.EnumerateFiles()
                .Where(file => (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 &&
                    MediaExtensions.Contains(file.Extension.TrimStart('.')) &&
                    !StringComparer.OrdinalIgnoreCase.Equals(file.FullName, selected.FullName))
                .Concat(new[] { selected })
                .OrderBy(file => file.Name, QueueTextComparer)
                .ThenBy(file => file.Name, StringComparer.Ordinal)
                .Select(file => CreateEntry(file.FullName)).ToArray();

            if (order[0] == "title" || order[0] == "duration")
            {
                foreach (var row in rows)
                {
                    row.LocalInfo = new LocalMediaInfo(row.Filename);
                    row.LocalInfo.Read();
                }
            }

            var paths = SortEntries(rows, order[0], order[1] == "desc",
                row => row.LocalInfo == null ? -1 : row.LocalInfo.Seconds).Select(row => row.Filename).ToArray();
            int index = Array.FindIndex(paths, file => StringComparer.OrdinalIgnoreCase.Equals(file, selected.FullName));
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
                output.Write(serializer.Serialize(new { paths = paths, index = index }));
            return 0;
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                    ex is ArgumentException || ex is NotSupportedException)) throw;
            return 1;
        }
    }
}
