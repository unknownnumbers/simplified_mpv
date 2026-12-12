using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    private Control mediaContextSource;
    private string mediaContextPath;
    private string[] browserContextFiles = new string[0];

    private void InitializeMediaInfoTargets()
    {
        foreach (Control view in new Control[] { list, browserList })
            new MediaContextWindow(view, CaptureMediaContext);
    }

    // WM_CONTEXTMENU supplies the actual screen point, or -1 for the keyboard.
    // Capture the file here so a playlist refresh while the menu is open is harmless.
    private sealed class MediaContextWindow : NativeWindow
    {
        private readonly Control view;
        private readonly Action<Control, Point?> capture;

        internal MediaContextWindow(Control view, Action<Control, Point?> capture)
        {
            this.view = view;
            this.capture = capture;
            view.HandleCreated += delegate { AssignHandle(view.Handle); };
            view.HandleDestroyed += delegate { ReleaseHandle(); };
            if (view.IsHandleCreated) AssignHandle(view.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x007b)
            {
                long packed = m.LParam.ToInt64();
                Point? point = null;
                if (packed != -1)
                    point = view.PointToClient(new Point((short)packed, (short)(packed >> 16)));
                capture(view, point);
            }
            base.WndProc(ref m);
        }
    }

    private void CaptureMediaContext(Control source, Point? point)
    {
        mediaContextSource = source;
        mediaContextPath = null;
        browserContextFiles = new string[0];
        if (source == list)
        {
            PlaylistEntry entry;
            if (point.HasValue)
            {
                int row = list.IndexFromPoint(point.Value);
                entry = row >= 0 && list.GetItemRectangle(row).Contains(point.Value)
                    ? list.Items[row] as PlaylistEntry : null;
            }
            else entry = SelectedEntry;
            if (entry != null && !string.IsNullOrEmpty(entry.Filename))
                mediaContextPath = BrowserMediaPath(entry.Filename);
        }
        else if (source == browserList)
        {
            ListViewItem row;
            if (point.HasValue) row = browserList.GetItemAt(point.Value.X, point.Value.Y);
            else
            {
                row = browserList.FocusedItem;
                if (row == null || !row.Selected)
                    row = browserList.SelectedItems.Count > 0 ? browserList.SelectedItems[0] : null;
            }
            var file = row == null ? null : row.Tag as FileInfo;
            if (file != null) mediaContextPath = file.FullName;
            if (!point.HasValue || (row != null && row.Selected))
                browserContextFiles = SelectedBrowserFiles();
            else if (file != null)
                browserContextFiles = new[] { file.FullName };
        }
    }

    private bool CanShowMediaInfo(Control source)
    {
        return source != null && source == mediaContextSource && !string.IsNullOrEmpty(mediaContextPath);
    }

    private void ShowMediaInfo(Control source)
    {
        if (!CanShowMediaInfo(source)) return;
        CreateStandaloneMediaInfo(mediaContextPath).Show(this);
    }

    internal static Form CreateStandaloneMediaInfo(string path)
    {
        var font = new Font("Microsoft JhengHei UI", 11f);
        var dialog = new Form {
            Text = "媒體資訊 - " + Path.GetFileName(path), Font = font, ShowIcon = false,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(780, 550),
            MinimumSize = new Size(360, 240), BackColor = WindowColor, ForeColor = TextColor
        };
        dialog.Disposed += delegate { font.Dispose(); };
        var report = new TextBox {
            AccessibleName = "媒體資訊報告", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            WordWrap = false, ScrollBars = ScrollBars.Both, BorderStyle = BorderStyle.FixedSingle,
            BackColor = SurfaceColor, ForeColor = TextColor, Text = "正在讀取媒體資訊..."
        };
        var reportFont = new Font("Consolas", 10.5f);
        report.Font = reportFont;
        dialog.Disposed += delegate { reportFont.Dispose(); };
        var full = new CheckBox { Text = "完整欄位", AutoSize = true, Enabled = false,
            Margin = new Padding(0, 8, 15, 0) };
        var copy = CreateButton("複製全部", delegate {
            try { Clipboard.SetText(report.Text, TextDataFormat.UnicodeText); }
            catch (ExternalException) {
                MessageBox.Show(dialog, "剪貼簿忙碌中, 請再試一次.", "複製媒體資訊",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        });
        copy.Enabled = false;
        var close = CreateButton("關閉", delegate { dialog.Close(); });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        buttons.Controls.AddRange(new Control[] { full, copy, close });
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), RowCount = 2, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(report, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        dialog.Controls.Add(layout);
        dialog.CancelButton = close;
        dialog.Shown += async delegate {
            string[] reports;
            try { reports = await Task.Run(delegate { return MediaInfoReport.Read(path); }); }
            catch (Exception ex)
            {
                if (!dialog.IsDisposed) report.Text = "無法讀取媒體資訊." + Environment.NewLine + path
                    + Environment.NewLine + ex.Message;
                return;
            }
            if (dialog.IsDisposed) return;
            report.Text = reports[0];
            copy.Enabled = true;
            full.Enabled = reports.Length > 1;
            full.CheckedChanged += delegate {
                report.Text = reports[full.Checked ? 1 : 0];
                report.Select(0, 0);
                report.ScrollToCaret();
            };
            report.Select(0, 0);
        };
        return dialog;
    }

    internal static class MediaInfoReport
    {
        // MediaInfo shares some formatting options across instances.
        private static readonly object optionLock = new object();
        private const uint SearchDllDirectoryAndSystem32 = 0x00000100 | 0x00000800;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool FreeLibrary(IntPtr library);

        private delegate IntPtr CreateReader();
        private delegate void DeleteReader(IntPtr reader);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
        private delegate UIntPtr OpenFile(IntPtr reader, string file);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
        private delegate IntPtr SetOption(IntPtr reader, string name, string value);
        private delegate IntPtr FormatReport(IntPtr reader, UIntPtr reserved);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
        private delegate IntPtr GetField(IntPtr reader, int stream, UIntPtr index, string field,
            int infoKind, int searchKind);

        private static T Export<T>(IntPtr library, string name) where T : class
        {
            IntPtr address = GetProcAddress(library, "MediaInfo_" + name);
            if (address == IntPtr.Zero) throw new EntryPointNotFoundException("MediaInfo_" + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        internal static string[] Read(string path)
        {
            long bytes = new FileInfo(path).Length;
            int error;
            var reports = WithReader(path, delegate(IntPtr library, IntPtr reader, SetOption option) {
                var inform = Export<FormatReport>(library, "Inform");
                option(reader, "Complete", "0");
                string standard = Marshal.PtrToStringUni(inform(reader, UIntPtr.Zero));
                if (string.IsNullOrWhiteSpace(standard)) throw new IOException("MediaInfo 未讀到媒體欄位.");
                option(reader, "Complete", "1");
                string complete = Marshal.PtrToStringUni(inform(reader, UIntPtr.Zero));
                return string.IsNullOrWhiteSpace(complete) ? new[] { standard } : new[] { standard, complete };
            }, out error);
            return reports ?? new[] { string.Format("檔案: {0}\r\n大小: {1:N0} bytes\r\n\r\n無法載入 MediaInfo.dll. {2}",
                path, bytes, new Win32Exception(error).Message) };
        }

        internal static void ReadMissingMetadata(string path, LocalMediaInfo info)
        {
            int error;
            try
            {
                WithReader(path, delegate(IntPtr library, IntPtr reader, SetOption option) {
                    var get = Export<GetField>(library, "Get");
                    foreach (string field in new[] { "Title", "Track", "Movie" })
                    {
                        if (info.Title != null) break;
                        string title = GetGeneralField(get, reader, field);
                        if (!string.IsNullOrWhiteSpace(title)) info.Title = title.Trim();
                    }
                    long milliseconds;
                    if (Interlocked.Read(ref info.Seconds) < 0 && long.TryParse(GetGeneralField(get, reader, "Duration"),
                            NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds) && milliseconds > 0)
                        Interlocked.Exchange(ref info.Seconds, milliseconds / 1000);
                    return info;
                }, out error);
            }
            catch (IOException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static string GetGeneralField(GetField get, IntPtr reader, string field)
        {
            return Marshal.PtrToStringUni(get(reader, 0, UIntPtr.Zero, field, 1, 0));
        }

        private static T WithReader<T>(string path, Func<IntPtr, IntPtr, SetOption, T> read, out int error) where T : class
        {
            string libraryPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MediaInfo.dll");
            lock (optionLock)
            {
                IntPtr library = LoadLibraryExW(libraryPath, IntPtr.Zero, SearchDllDirectoryAndSystem32);
                error = 0;
                if (library == IntPtr.Zero)
                {
                    error = Marshal.GetLastWin32Error();
                    return null;
                }
                try
                {
                    var create = Export<CreateReader>(library, "New");
                    var delete = Export<DeleteReader>(library, "Delete");
                    var open = Export<OpenFile>(library, "Open");
                    var option = Export<SetOption>(library, "Option");
                    IntPtr reader = create();
                    if (reader == IntPtr.Zero) throw new IOException("MediaInfo 無法建立讀取器.");
                    try
                    {
                        option(reader, "Internet", "No");
                        if (open(reader, path) == UIntPtr.Zero) throw new IOException("MediaInfo 無法開啟此檔案.");
                        return read(library, reader, option);
                    }
                    finally { delete(reader); }
                }
                finally { FreeLibrary(library); }
            }
        }
    }
}
