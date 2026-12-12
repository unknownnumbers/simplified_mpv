using System;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed partial class LivePlaybackInfo
{
    private readonly Timer windowSaveTimer = new Timer { Interval = 250 };
    private readonly JavaScriptSerializer windowSerializer = new JavaScriptSerializer { MaxJsonLength = 4096 };
    private string windowStatePath;
    private string savedWindowData;
    private SavedWindow savedWindow;
    private Rectangle normalBounds;
    private int normalDpi;
    private bool windowStateReady;

    private void InitializeSavedWindow()
    {
        windowStatePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "playback-info-window.json"));
        savedWindow = ReadWindowState();
        if (savedWindow == null) return;

        StartPosition = FormStartPosition.Manual;
        Rectangle previous = savedWindow.Bounds;
        Location = PlaylistPanel.FitToScreen(previous, Screen.FromRectangle(previous).WorkingArea).Location;
        if (tabs.TabPages.ContainsKey(savedWindow.Tab ?? "")) tabs.SelectTab(savedWindow.Tab);
        if (performanceTabs.TabPages.ContainsKey(savedWindow.PerformanceTab ?? ""))
            performanceTabs.SelectTab(savedWindow.PerformanceTab);
        if (savedWindow.TopMost.HasValue)
        {
            topMostOverridden = true;
            TopMost = savedWindow.TopMost.Value;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (savedWindow == null) return;

        Rectangle bounds = savedWindow.Bounds;
        bounds.Size = new Size(PlaylistPanel.ScaleByDpi(bounds.Width, savedWindow.Dpi, DeviceDpi),
            PlaylistPanel.ScaleByDpi(bounds.Height, savedWindow.Dpi, DeviceDpi));
        Rectangle area = Screen.FromPoint(Location).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        bounds.Size = new Size(Math.Max(bounds.Width, MinimumSize.Width), Math.Max(bounds.Height, MinimumSize.Height));
        Bounds = PlaylistPanel.FitToScreen(bounds, area);
    }

    private void WatchWindowState()
    {
        CaptureNormalBounds();
        // Opening a second instance should not overwrite the last changed layout.
        savedWindowData = SerializeWindowState();
        windowStateReady = true;
        Move += delegate { ScheduleWindowStateSave(); };
        Resize += delegate { ScheduleWindowStateSave(); };
        DpiChanged += delegate { ScheduleWindowStateSave(); };
        ResizeEnd += delegate { SaveWindowState(); };
        tabs.SelectedIndexChanged += delegate { SaveWindowState(); };
        performanceTabs.SelectedIndexChanged += delegate { SaveWindowState(); };
        windowSaveTimer.Tick += delegate { SaveWindowState(); };
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SaveWindowState();
        windowStateReady = false;
        base.OnFormClosed(e);
    }

    private void CaptureNormalBounds()
    {
        if (WindowState != FormWindowState.Normal) return;
        normalBounds = Bounds;
        normalDpi = DeviceDpi;
    }

    private void ScheduleWindowStateSave()
    {
        if (!windowStateReady || WindowState != FormWindowState.Normal) return;
        CaptureNormalBounds();
        windowSaveTimer.Stop();
        windowSaveTimer.Start();
    }

    private SavedWindow ReadWindowState()
    {
        try
        {
            var state = windowSerializer.Deserialize<SavedWindow>(File.ReadAllText(windowStatePath));
            if (state != null && state.IsValid) return state;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    private string SerializeWindowState()
    {
        var state = new SavedWindow
        {
            X = normalBounds.X, Y = normalBounds.Y, Width = normalBounds.Width, Height = normalBounds.Height, Dpi = normalDpi,
            Tab = tabs.SelectedTab == null ? "playback" : tabs.SelectedTab.Name,
            PerformanceTab = performanceTabs.SelectedTab == null ? "overview" : performanceTabs.SelectedTab.Name,
            TopMost = topMostOverridden ? (bool?)TopMost : null
        };
        return state.IsValid ? windowSerializer.Serialize(state) : null;
    }

    private void SaveWindowState()
    {
        if (!windowStateReady) return;
        windowSaveTimer.Stop();
        CaptureNormalBounds();
        string data = SerializeWindowState();
        if (data != null && data != savedWindowData && PlaylistPanel.TryWritePlacement(windowStatePath, data))
            savedWindowData = data;
    }

    private sealed class SavedWindow
    {
        public int X, Y, Width, Height, Dpi;
        public string Tab, PerformanceTab;
        public bool? TopMost;

        [ScriptIgnore]
        public Rectangle Bounds { get { return new Rectangle(X, Y, Width, Height); } }

        [ScriptIgnore]
        public bool IsValid
        {
            get { return X >= -1000000 && X <= 1000000 && Y >= -1000000 && Y <= 1000000
                && Width > 0 && Width <= 32768 && Height > 0 && Height <= 32768 && Dpi >= 48 && Dpi <= 768; }
        }
    }
}
