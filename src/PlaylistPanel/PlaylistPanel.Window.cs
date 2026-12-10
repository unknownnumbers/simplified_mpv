using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    private enum AttachedSide { Left = -1, Free = 0, Right = 1 }

    private const uint WindowLocationChanged = 0x800b;
    private const uint ForegroundChanged = 0x0003;
    private const uint MoveSizeEnded = 0x000b;
    private const uint MinimizeStarted = 0x0016;
    private const uint MinimizeEnded = 0x0017;
    private const uint DetachMenuItem = 0x1a0;
    private const int RestoreWithoutActivation = 4;
    private const int MinimizeWithoutActivation = 7;
    private const int MinimumFloatingHeight = 260;
    private readonly Timer placementTimer = new Timer { Interval = 250 };
    private readonly ToolTip attachmentHint = new ToolTip();
    private readonly JavaScriptSerializer placementSerializer = new JavaScriptSerializer { MaxJsonLength = 4096 };
    private string placementFile;
    private string lastSavedPlacement;
    private SavedPlacement restoredPlacement;
    private int playerProcessId;
    private IntPtr playerWindow;
    private uint playerDpi;
    private Padding playerInsets;
    private WinEventCallback playerEvent;
    private IntPtr locationHook;
    private IntPtr moveEndHook;
    private IntPtr minimizeHook;
    private IntPtr foregroundHook;
    private bool followQueued;
    private bool raiseQueued;
    private bool panelMinimized;
    private bool mirroringPlayerState;
    private bool dockBorder;
    private AttachedSide attachedSide;
    private AttachedSide lastAttachedSide;
    private bool placementReady;
    private bool draggingWindow;
    private Padding panelInsets;
    private Point? lastPlayerMove;

    private void InitializeWindowPlacement(int processId, string stateFile)
    {
        playerProcessId = processId;
        placementFile = stateFile;
        restoredPlacement = ReadPlacement();
        if (restoredPlacement != null)
        {
            StartPosition = FormStartPosition.Manual;
            Rectangle previous = restoredPlacement.Bounds;
            Location = FitToScreen(previous, Screen.FromRectangle(previous).WorkingArea).Location;
            lastAttachedSide = restoredPlacement.LastSide == AttachedSide.Free ? restoredPlacement.Side : restoredPlacement.LastSide;
            RestoreColumns(restoredPlacement.VisibleColumns, restoredPlacement.ColumnWidths, restoredPlacement.DurationColumnWidth);
        }

        Move += delegate { SchedulePlacementSave(); };
        Resize += delegate { SchedulePlacementSave(); };
        placementTimer.Tick += delegate
        {
            placementTimer.Stop();
            SaveWindowPlacement();
        };
        DpiChanged += delegate(object sender, DpiChangedEventArgs change)
        {
            panelInsets = new Padding(ScaleByDpi(panelInsets.Left, change.DeviceDpiOld, change.DeviceDpiNew),
                ScaleByDpi(panelInsets.Top, change.DeviceDpiOld, change.DeviceDpiNew),
                ScaleByDpi(panelInsets.Right, change.DeviceDpiOld, change.DeviceDpiNew),
                ScaleByDpi(panelInsets.Bottom, change.DeviceDpiOld, change.DeviceDpiNew));
            QueueFollowPlayer();
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (restoredPlacement != null)
        {
            Rectangle bounds = restoredPlacement.Bounds;
            bounds.Size = new Size(ScaleByDpi(bounds.Width, restoredPlacement.Dpi, DeviceDpi),
                ScaleByDpi(bounds.Height, restoredPlacement.Dpi, DeviceDpi));
            bounds = FitToScreen(bounds, Screen.FromPoint(Location).WorkingArea);
            if (bounds.Height < MinimumSize.Height)
                MinimumSize = new Size(MinimumSize.Width, bounds.Height);
            Bounds = bounds;
        }
        placementReady = true;
        panelMinimized = IsIconic(Handle);
        IntPtr menu = GetSystemMenu(Handle, false);
        AppendMenu(menu, 0x800, UIntPtr.Zero, null);
        AppendMenu(menu, 0, new UIntPtr(DetachMenuItem), "解除貼合");
        UpdateAttachment();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        panelInsets = ReadFrameInsets(Handle);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        QueueRaiseGroup();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
            SaveWindowPlacement();
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        draggingWindow = true;
        lastPlayerMove = null;
        panelInsets = ReadFrameInsets(Handle);
        base.OnResizeBegin(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int wmHitTest = 0x0084;
        const int wmSizing = 0x0214;
        const int wmMoving = 0x0216;
        const int wmSystemCommand = 0x0112;
        const int wmSize = 0x0005;
        if (m.Msg == wmMoving && attachedSide != AttachedSide.Free && m.LParam != IntPtr.Zero)
            MoveAttachedGroup(m.LParam);
        if (m.Msg == wmSizing && m.LParam != IntPtr.Zero && ResizeAttachedPanel(m.WParam.ToInt32(), m.LParam))
        {
            m.Result = new IntPtr(1);
            return;
        }
        if (m.Msg == wmSystemCommand && (m.WParam.ToInt64() & 0xfff0) == DetachMenuItem)
        {
            DetachFromPlayer();
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == wmSize && placementReady)
            PanelShowStateChanged();
        if (m.Msg == wmHitTest && attachedSide != AttachedSide.Free && WindowState == FormWindowState.Normal)
            m.Result = new IntPtr(AttachedResizeHit(m.Result.ToInt32()));
    }

    private int AttachedResizeHit(int hit)
    {
        const int left = 10, right = 11, top = 12, topLeft = 13, topRight = 14,
            bottom = 15, bottomLeft = 16, bottomRight = 17, border = 18;
        if (hit == left || hit == topLeft || hit == bottomLeft)
            return attachedSide == AttachedSide.Left ? left : border;
        if (hit == right || hit == topRight || hit == bottomRight)
            return attachedSide == AttachedSide.Right ? right : border;
        return hit == top || hit == bottom ? border : hit;
    }

    private bool ResizeAttachedPanel(int edge, IntPtr rectangle)
    {
        Rectangle player;
        if (attachedSide == AttachedSide.Free || !TryGetPlayerFrame(out player))
            return false;

        const int left = 1, right = 2, topLeft = 4, topRight = 5, bottomLeft = 7, bottomRight = 8;
        bool outside = attachedSide == AttachedSide.Left
            ? edge == left || edge == topLeft || edge == bottomLeft
            : edge == right || edge == topRight || edge == bottomRight;
        Rectangle proposed = ((NativeRect)Marshal.PtrToStructure(rectangle, typeof(NativeRect))).Bounds;
        int width = outside ? Math.Max(MinimumSize.Width, proposed.Width) : Width;
        WriteBounds(rectangle, AlignedBoundsBesidePlayer(width, player, panelInsets, attachedSide));
        return true;
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        draggingWindow = false;
        if (WindowState != FormWindowState.Normal)
            return;
        QueueFollowPlayer();
        placementTimer.Stop();
        SaveWindowPlacement();
    }

    private void MoveAttachedGroup(IntPtr rectangle)
    {
        Rectangle player;
        if ((ModifierKeys & Keys.Shift) != 0 || !TryGetPlayerFrame(out player))
        {
            DetachFromPlayer();
            return;
        }
        Rectangle proposed = ((NativeRect)Marshal.PtrToStructure(rectangle, typeof(NativeRect))).Bounds;
        MovePlayerWithPanel(FrameFromBounds(proposed, panelInsets), player);
    }

    private void AttachToPlayer(int requestedSide)
    {
        attachmentHint.Hide(detachButton);
        Rectangle player;
        if (WindowState != FormWindowState.Normal || !TryGetPlayerFrame(out player))
        {
            attachmentHint.Show("請先將播放器和清單恢復為一般視窗", detachButton, 0, detachButton.Height, 2500);
            return;
        }

        panelInsets = ReadFrameInsets(Handle);
        Rectangle frame = FrameFromBounds(Bounds, panelInsets);
        AttachedSide side = (AttachedSide)requestedSide;
        if (side == AttachedSide.Free)
            side = lastAttachedSide;
        if (side == AttachedSide.Free)
            side = FindNearbySide(frame, player, ScalePixels(20, DeviceDpi));

        bool attached = side == AttachedSide.Free
            ? AttachOnSide(player, AttachedSide.Right, false) || AttachOnSide(player, AttachedSide.Left, false)
                || AttachOnSide(player, AttachedSide.Right, true)
            : AttachOnSide(player, side, true);
        if (attached)
            list.Focus();
        else
            attachmentHint.Show("播放器這一側的空間不足", detachButton, 0, detachButton.Height, 2500);
    }

    private bool AttachOnSide(Rectangle player, AttachedSide side, bool canShiftPlayer)
    {
        Rectangle target = AlignedBoundsBesidePlayer(Width, player, panelInsets, side);
        if (!HasRoomBesidePlayer(target, panelInsets))
        {
            Rectangle area = Screen.FromHandle(playerWindow).WorkingArea;
            Rectangle group = Rectangle.Union(player, FrameFromBounds(target, panelInsets));
            if (!canShiftPlayer || group.Width > area.Width)
                return false;

            // Keep the chosen side available when mpv is against a screen edge.
            int adjustedLeft = Math.Max(area.Left, Math.Min(group.Left, area.Right - group.Width));
            int shift = adjustedLeft - group.Left;
            if (!MovePlayer(new Point(player.Left - playerInsets.Left + shift, player.Top - playerInsets.Top)))
                return false;
            target.X += shift;
        }

        attachedSide = side;
        UpdateAttachment();
        Bounds = target;
        SaveWindowPlacement();
        return true;
    }

    private void DetachFromPlayer()
    {
        if (attachedSide == AttachedSide.Free)
            return;
        attachedSide = AttachedSide.Free;
        UpdateAttachment();
        SaveWindowPlacement();
        if (!draggingWindow)
            list.Focus();
    }

    private void UpdateAttachment()
    {
        bool attached = attachedSide != AttachedSide.Free;
        UpdateAttachmentControls(attached);
        MinimumSize = new Size(MinimumSize.Width, attached ? 0 : Math.Min(Height, ScalePixels(MinimumFloatingHeight, DeviceDpi)));
        if (attached)
            lastAttachedSide = attachedSide;
        UpdateDockBorder(attached);
        EnableMenuItem(GetSystemMenu(Handle, false), DetachMenuItem, attached ? 0u : 1u);
        if (!attached)
        {
            UnhookPlayer();
            return;
        }
        if (playerProcessId <= 0 || playerEvent != null)
            return;

        playerEvent = PlayerWindowChanged;
        locationHook = SetWinEventHook(WindowLocationChanged, WindowLocationChanged, IntPtr.Zero, playerEvent, (uint)playerProcessId, 0, 0);
        moveEndHook = SetWinEventHook(MoveSizeEnded, MoveSizeEnded, IntPtr.Zero, playerEvent, (uint)playerProcessId, 0, 0);
        minimizeHook = SetWinEventHook(MinimizeStarted, MinimizeEnded, IntPtr.Zero, playerEvent, (uint)playerProcessId, 0, 0);
        foregroundHook = SetWinEventHook(ForegroundChanged, ForegroundChanged, IntPtr.Zero, playerEvent, (uint)playerProcessId, 0, 0);
        QueueRaiseGroup();
    }

    private void UpdateDockBorder(bool highlighted)
    {
        if (dockBorder == highlighted || !IsHandleCreated)
            return;
        dockBorder = highlighted;
        const int borderColor = 34;
        int color = highlighted ? AccentColor.R | (AccentColor.G << 8) | (AccentColor.B << 16) : -1;
        DwmSetWindowAttribute(Handle, borderColor, ref color, sizeof(int));
    }

    private void PlayerWindowChanged(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (!placementReady || attachedSide == AttachedSide.Free || window == IntPtr.Zero || objectId != 0 || childId != 0)
            return;
        if (window != playerWindow && !IsPlayerWindow(window))
            return;
        if (window != playerWindow)
        {
            playerWindow = window;
            playerDpi = 0;
        }
        if (kind == ForegroundChanged)
            QueueRaiseGroup();
        else if (kind == MinimizeStarted || kind == MinimizeEnded)
        {
            MatchPlayerMinimizedState(kind == MinimizeStarted);
            if (kind == MinimizeEnded)
                QueueRaiseGroup();
        }
        else if (!draggingWindow)
            QueueFollowPlayer();
    }

    private void PanelShowStateChanged()
    {
        bool minimized = IsIconic(Handle);
        if (minimized == panelMinimized)
            return;
        panelMinimized = minimized;

        if (!mirroringPlayerState && attachedSide != AttachedSide.Free && FindPlayerWindow()
            && IsIconic(playerWindow) != minimized)
            ShowWindowAsync(playerWindow, minimized ? MinimizeWithoutActivation : RestoreWithoutActivation);
        if (!minimized)
        {
            QueueFollowPlayer();
            QueueRaiseGroup();
        }
    }

    private void MatchPlayerMinimizedState(bool minimized)
    {
        if (!IsHandleCreated || IsIconic(Handle) == minimized)
            return;

        mirroringPlayerState = true;
        try
        {
            // WM_SIZE runs during ShowWindow. Don't send the same state back to mpv.
            ShowWindow(Handle, minimized ? MinimizeWithoutActivation : RestoreWithoutActivation);
            panelMinimized = IsIconic(Handle);
        }
        finally
        {
            mirroringPlayerState = false;
        }
        if (!minimized)
            QueueFollowPlayer();
    }

    private void QueueFollowPlayer()
    {
        if (!placementReady || followQueued || attachedSide == AttachedSide.Free || !IsHandleCreated)
            return;
        followQueued = true;
        BeginInvoke((Action)delegate
        {
            followQueued = false;
            if (placementReady)
                FollowPlayer();
        });
    }

    private void QueueRaiseGroup()
    {
        if (!placementReady || raiseQueued || attachedSide == AttachedSide.Free || !IsHandleCreated)
            return;
        raiseQueued = true;
        BeginInvoke((Action)delegate
        {
            raiseQueued = false;
            RaiseAttachedWindows(GetForegroundWindow());
        });
    }

    private void RaiseAttachedWindows(IntPtr active)
    {
        if (!placementReady || attachedSide == AttachedSide.Free || !IsHandleCreated || active == IntPtr.Zero
            || !FindPlayerWindow())
            return;

        IntPtr companion;
        if (active == playerWindow)
            companion = Handle;
        else if (active == Handle)
            companion = playerWindow;
        else
            return;

        if (!IsWindowVisible(companion) || IsIconic(companion))
            return;

        bool activeOnTop = IsTopmost(active);
        bool companionOnTop = IsTopmost(companion);
        if (!activeOnTop && companionOnTop)
            return;

        // Keep the companion in its current band and leave focus on the clicked window.
        IntPtr insertAfter = active;
        if (activeOnTop && !companionOnTop)
        {
            const uint nextWindow = 2;
            IntPtr next = GetWindow(insertAfter, nextWindow);
            while (next != IntPtr.Zero && IsTopmost(next))
            {
                insertAfter = next;
                next = GetWindow(insertAfter, nextWindow);
            }
        }
        const uint reorderWithoutActivation = 0x4000 | 0x0200 | 0x0010 | 0x0002 | 0x0001;
        SetWindowPos(companion, insertAfter, 0, 0, 0, 0, reorderWithoutActivation);
    }

    private static bool IsTopmost(IntPtr window)
    {
        const int extendedStyle = -20;
        const int topmostStyle = 0x00000008;
        return (GetWindowLong(window, extendedStyle) & topmostStyle) != 0;
    }

    private void UnhookPlayer()
    {
        if (locationHook != IntPtr.Zero)
            UnhookWinEvent(locationHook);
        if (moveEndHook != IntPtr.Zero)
            UnhookWinEvent(moveEndHook);
        if (minimizeHook != IntPtr.Zero)
            UnhookWinEvent(minimizeHook);
        if (foregroundHook != IntPtr.Zero)
            UnhookWinEvent(foregroundHook);
        locationHook = moveEndHook = minimizeHook = foregroundHook = IntPtr.Zero;
        playerEvent = null;
    }

    private void FollowPlayer()
    {
        Rectangle player;
        if (attachedSide == AttachedSide.Free || draggingWindow
            || WindowState != FormWindowState.Normal || !TryGetPlayerFrame(out player))
            return;

        Rectangle target = AlignedBoundsBesidePlayer(Width, player, panelInsets, attachedSide);
        if (target != Bounds)
            Bounds = target;
    }

    private void MovePlayerWithPanel(Rectangle panel, Rectangle player)
    {
        int visibleLeft = attachedSide == AttachedSide.Right ? panel.Left - player.Width : panel.Right;
        var origin = new Point(visibleLeft - playerInsets.Left, panel.Top - playerInsets.Top);
        if (lastPlayerMove == origin)
            return;
        if (MovePlayer(origin))
            lastPlayerMove = origin;
    }

    private bool MovePlayer(Point origin)
    {
        const uint moveOnlyWithoutActivation = 0x4000 | 0x0010 | 0x0004 | 0x0001;
        return SetWindowPos(playerWindow, IntPtr.Zero, origin.X, origin.Y, 0, 0, moveOnlyWithoutActivation);
    }

    private static Rectangle AlignedBoundsBesidePlayer(int width, Rectangle player, Padding insets, AttachedSide side)
    {
        int left = side == AttachedSide.Right
            ? player.Right - insets.Left
            : player.Left - width + insets.Right;
        return new Rectangle(left, player.Top - insets.Top, width, player.Height + insets.Vertical);
    }

    private static bool HasRoomBesidePlayer(Rectangle bounds, Padding insets)
    {
        Rectangle frame = FrameFromBounds(bounds, insets);
        Rectangle area = Screen.FromRectangle(frame).WorkingArea;
        return frame.Left >= area.Left && frame.Right <= area.Right && frame.Top < area.Bottom && frame.Bottom > area.Top;
    }

    private static void WriteBounds(IntPtr destination, Rectangle bounds)
    {
        var native = new NativeRect {
            Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom
        };
        Marshal.StructureToPtr(native, destination, false);
    }

    private static AttachedSide FindNearbySide(Rectangle panel, Rectangle player, int threshold)
    {
        int overlap = Math.Min(panel.Bottom, player.Bottom) - Math.Max(panel.Top, player.Top);
        if (overlap < threshold)
            return AttachedSide.Free;
        int right = Math.Abs(panel.Left - player.Right);
        int left = Math.Abs(panel.Right - player.Left);
        if (right <= threshold && right <= left)
            return AttachedSide.Right;
        return left <= threshold ? AttachedSide.Left : AttachedSide.Free;
    }

    private static Rectangle FitToScreen(Rectangle bounds, Rectangle area)
    {
        int width = Math.Min(bounds.Width, area.Width);
        int height = Math.Min(bounds.Height, area.Height);
        int left = Math.Max(area.Left, Math.Min(bounds.Left, area.Right - width));
        int top = Math.Max(area.Top, Math.Min(bounds.Top, area.Bottom - height));
        return new Rectangle(left, top, width, height);
    }

    private static int ScaleByDpi(int pixels, int sourceDpi, int targetDpi)
    {
        return (int)Math.Round(pixels * (double)targetDpi / sourceDpi);
    }

    private void SchedulePlacementSave()
    {
        if (!placementReady || draggingWindow || WindowState != FormWindowState.Normal)
            return;
        placementTimer.Stop();
        placementTimer.Start();
    }

    private SavedPlacement ReadPlacement()
    {
        try
        {
            string data = File.ReadAllText(placementFile);
            var placement = placementSerializer.Deserialize<SavedPlacement>(data);
            if (placement != null && placement.IsValid)
            {
                lastSavedPlacement = data;
                return placement;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    private void SaveWindowPlacement()
    {
        if (!placementReady)
            return;
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        var placement = new SavedPlacement {
            X = bounds.Left, Y = bounds.Top, Width = bounds.Width, Height = bounds.Height, Dpi = DeviceDpi,
            Side = attachedSide, LastSide = lastAttachedSide, DurationColumnWidth = columnWidths["duration"],
            VisibleColumns = visibleColumns.ToArray(), ColumnWidths = new Dictionary<string, int>(columnWidths)
        };
        if (!placement.IsValid)
            return;
        string data = placementSerializer.Serialize(placement);
        if (data == lastSavedPlacement)
            return;

        string temporary = placementFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, data, new UTF8Encoding(false));
            if (File.Exists(placementFile))
                File.Replace(temporary, placementFile, null);
            else
                File.Move(temporary, placementFile);
            lastSavedPlacement = data;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void DisposeWindowPlacement()
    {
        placementReady = false;
        placementTimer.Dispose();
        attachmentHint.Dispose();
        UnhookPlayer();
    }

    private sealed class SavedPlacement
    {
        public int X, Y, Width, Height, Dpi, DurationColumnWidth;
        public string[] VisibleColumns;
        public Dictionary<string, int> ColumnWidths;
        public AttachedSide Side, LastSide;

        [ScriptIgnore]
        public Rectangle Bounds { get { return new Rectangle(X, Y, Width, Height); } }

        [ScriptIgnore]
        public bool IsValid
        {
            get
            {
                return X >= -1000000 && X <= 1000000 && Y >= -1000000 && Y <= 1000000
                    && Width > 0 && Width <= 32768 && Height > 0 && Height <= 32768
                    && Dpi >= 48 && Dpi <= 768
                    && Side >= AttachedSide.Left && Side <= AttachedSide.Right
                    && LastSide >= AttachedSide.Left && LastSide <= AttachedSide.Right;
            }
        }
    }

    private bool FindPlayerWindow()
    {
        if (playerProcessId <= 0)
            return false;

        uint cachedProcessId;
        if (GetWindowThreadProcessId(playerWindow, out cachedProcessId) == 0 || cachedProcessId != (uint)playerProcessId)
        {
            playerWindow = IntPtr.Zero;
            playerDpi = 0;
            EnumWindows(delegate(IntPtr window, IntPtr unused)
            {
                if (!IsWindowVisible(window) || !IsPlayerWindow(window))
                    return true;
                playerWindow = window;
                return false;
            }, IntPtr.Zero);
        }
        return playerWindow != IntPtr.Zero;
    }

    private bool TryGetPlayerFrame(out Rectangle frame)
    {
        frame = Rectangle.Empty;
        NativeRect native;
        if (!FindPlayerWindow() || !IsWindowVisible(playerWindow) || IsIconic(playerWindow) || IsZoomed(playerWindow)
            || !GetWindowRect(playerWindow, out native) || native.Bounds.Contains(Screen.FromHandle(playerWindow).Bounds))
        {
            playerDpi = 0;
            return false;
        }
        uint dpi = GetDpiForWindow(playerWindow);
        if (dpi != playerDpi)
        {
            playerInsets = ReadFrameInsets(playerWindow);
            playerDpi = dpi;
        }
        frame = FrameFromBounds(native.Bounds, playerInsets);
        return frame.Width > 0 && frame.Height > 0;
    }

    private bool IsPlayerWindow(IntPtr window)
    {
        uint ownerId;
        GetWindowThreadProcessId(window, out ownerId);
        if (ownerId != (uint)playerProcessId)
            return false;
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) != 0 && name.ToString() == "mpv";
    }

    private static Padding ReadFrameInsets(IntPtr window)
    {
        const int extendedFrameBounds = 9;
        NativeRect visible;
        NativeRect outer;
        if (DwmGetWindowAttribute(window, extendedFrameBounds, out visible, Marshal.SizeOf(typeof(NativeRect))) < 0
            || !GetWindowRect(window, out outer))
            return Padding.Empty;
        Rectangle frame = visible.Bounds;
        Rectangle bounds = outer.Bounds;
        if (frame.Width <= 0 || frame.Height <= 0 || !bounds.Contains(frame))
            return Padding.Empty;
        return new Padding(frame.Left - bounds.Left, frame.Top - bounds.Top,
            bounds.Right - frame.Right, bounds.Bottom - frame.Bottom);
    }

    private static Rectangle FrameFromBounds(Rectangle bounds, Padding padding)
    {
        return Rectangle.FromLTRB(bounds.Left + padding.Left, bounds.Top + padding.Top,
            bounds.Right - padding.Right, bounds.Bottom - padding.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    private delegate void WinEventCallback(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint relation);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr window, bool revert);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string label);

    [DllImport("user32.dll")]
    private static extern uint EnableMenuItem(IntPtr menu, uint id, uint flags);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect rect, int size);
}
