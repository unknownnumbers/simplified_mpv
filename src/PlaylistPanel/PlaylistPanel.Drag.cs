using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

internal sealed partial class PlaylistPanel
{
    private const string QueueDragFormat = "mpv.PlaylistPanel.QueueSelection";
    private readonly Timer queueScrollTimer = new Timer { Interval = 90 };
    private List<string> draggedQueueIds;
    private Point queueDropPoint;
    private int queueDropRow = -1;
    private bool queueDropAfter;

    private void InitializeQueueDrag()
    {
        list.StartDrag = StartQueueDrag;
        list.DragEnter += QueueDragOver;
        list.DragOver += QueueDragOver;
        list.DragLeave += delegate { ClearQueueDrop(); };
        list.DragDrop += QueueDragDrop;
        queueScrollTimer.Tick += delegate
        {
            if (!list.ClientRectangle.Contains(queueDropPoint) || list.Items.Count == 0) return;
            int edge = Math.Min(list.ItemHeight, list.ClientSize.Height / 4);
            int step = queueDropPoint.Y < edge ? -1 : queueDropPoint.Y >= list.ClientSize.Height - edge ? 1 : 0;
            if (step == 0) return;
            int next = list.TopIndex + step;
            if (next < 0 || next >= list.Items.Count) return;
            list.TopIndex = next;
            UpdateQueueDropPoint(queueDropPoint);
        };
    }

    private void StartQueueDrag()
    {
        if (!connected || list.SelectedItems.Count == 0) return;
        var ids = new List<string>(list.SelectedItems.Count);
        foreach (PlaylistEntry entry in list.SelectedItems)
        {
            if (entry.Id == null) return;
            ids.Add(Convert.ToString(entry.Id, CultureInfo.InvariantCulture));
        }
        var data = new DataObject();
        data.SetData(QueueDragFormat, false, "move");
        draggedQueueIds = ids;
        try { list.DoDragDrop(data, DragDropEffects.Move); }
        finally
        {
            draggedQueueIds = null;
            if (!IsDisposed) ClearQueueDrop();
        }
    }

    private bool AcceptQueueDrag(DragEventArgs e)
    {
        return connected && draggedQueueIds != null && e.Data != null
            && (e.AllowedEffect & DragDropEffects.Move) != 0 && e.Data.GetDataPresent(QueueDragFormat, false);
    }

    private void QueueDragOver(object sender, DragEventArgs e)
    {
        if (!AcceptQueueDrag(e)) return;
        UpdateQueueDropPoint(list.PointToClient(new Point(e.X, e.Y)));
        e.Effect = IsSelectedDropTarget() ? DragDropEffects.None : DragDropEffects.Move;
        queueScrollTimer.Start();
    }

    private bool IsSelectedDropTarget()
    {
        return queueDropRow >= 0 && queueDropRow < list.Items.Count
            && draggedQueueIds.Contains(Convert.ToString(((PlaylistEntry)list.Items[queueDropRow]).Id, CultureInfo.InvariantCulture));
    }

    private void UpdateQueueDropPoint(Point point)
    {
        queueDropPoint = point;
        int index = list.IndexFromPoint(point);
        bool after = index < 0 || point.Y >= list.GetItemRectangle(index).Top + list.ItemHeight / 2;
        if (queueDropRow == index && queueDropAfter == after) return;
        queueDropRow = index;
        queueDropAfter = after;
        list.Invalidate();
    }

    private void DrawQueueInsertion(DrawItemEventArgs e)
    {
        if (draggedQueueIds == null) return;
        int row = queueDropRow < 0 && queueDropAfter ? list.Items.Count - 1 : queueDropRow;
        if (e.Index != row || IsSelectedDropTarget()) return;
        int height = ScalePixels(3, list.DeviceDpi);
        int y = queueDropAfter ? e.Bounds.Bottom - height : e.Bounds.Top;
        using (var brush = new SolidBrush(AccentColor))
            e.Graphics.FillRectangle(brush, e.Bounds.Left, y, e.Bounds.Width, height);
    }

    private void ClearQueueDrop()
    {
        queueScrollTimer.Stop();
        queueDropRow = -1;
        queueDropAfter = false;
        list.Invalidate();
    }

    private void QueueDragDrop(object sender, DragEventArgs e)
    {
        if (!AcceptQueueDrag(e)) return;
        UpdateQueueDropPoint(list.PointToClient(new Point(e.X, e.Y)));
        bool valid = !IsSelectedDropTarget();
        e.Effect = valid ? DragDropEffects.Move : DragDropEffects.None;
        string targetId = queueDropRow < 0 ? null
            : Convert.ToString(((PlaylistEntry)list.Items[queueDropRow]).Id, CultureInfo.InvariantCulture);
        bool after = queueDropAfter;
        ClearQueueDrop();
        if (valid)
            RequestQueueMove(draggedQueueIds, targetId, after);
    }

    private sealed class QueueListBox : ListBox
    {
        internal Action StartDrag;
        private object pressedId;
        private Point pressPoint;
        private bool deferSelection, ctrlClick, doubleClick;
        private bool changingSelection;

        // Delay collapsing an existing selection until release so a drag can move it intact.
        protected override void WndProc(ref Message m)
        {
            const int LeftDown = 0x0201, LeftUp = 0x0202, LeftDouble = 0x0203, MouseMove = 0x0200;
            if (m.Msg == LeftDown || m.Msg == LeftDouble || (pressedId != null && (m.Msg == MouseMove || m.Msg == LeftUp)))
            {
                int coords = unchecked((int)m.LParam.ToInt64());
                var point = new Point((short)coords, (short)(coords >> 16));
                int index = IndexFromPoint(point);
                if (m.Msg == LeftDown || m.Msg == LeftDouble)
                {
                    if (index >= 0 && ((PlaylistEntry)Items[index]).Id != null)
                    {
                        int flags = m.WParam.ToInt32();
                        bool shift = (flags & 4) != 0;
                        ctrlClick = (flags & 8) != 0;
                        doubleClick = m.Msg == LeftDouble;
                        pressedId = ((PlaylistEntry)Items[index]).Id;
                        pressPoint = point;
                        deferSelection = !shift && GetSelected(index);
                        Focus();
                        if (!deferSelection) SelectRow(index, shift, ctrlClick);
                        Capture = true;
                        OnMouseDown(new MouseEventArgs(MouseButtons.Left, doubleClick ? 2 : 1, point.X, point.Y, 0));
                        return;
                    }
                }
                else if (m.Msg == MouseMove)
                {
                    Size size = SystemInformation.DragSize;
                    var threshold = new Rectangle(pressPoint.X - size.Width / 2, pressPoint.Y - size.Height / 2, size.Width, size.Height);
                    if (!threshold.Contains(point))
                    {
                        var original = IndexFromPoint(pressPoint);
                        bool canDrag = original >= 0 && Equals(((PlaylistEntry)Items[original]).Id, pressedId) && GetSelected(original);
                        pressedId = null;
                        Capture = false;
                        if (canDrag && StartDrag != null) StartDrag();
                    }
                    return;
                }
                else
                {
                    bool sameRow = index >= 0 && Equals(((PlaylistEntry)Items[index]).Id, pressedId);
                    pressedId = null;
                    Capture = false;
                    var click = new MouseEventArgs(MouseButtons.Left, doubleClick ? 2 : 1, point.X, point.Y, 0);
                    if (sameRow)
                    {
                        if (deferSelection) SelectRow(index, false, ctrlClick);
                        if (doubleClick) { OnDoubleClick(click); OnMouseDoubleClick(click); }
                        else { OnClick(click); OnMouseClick(click); }
                    }
                    OnMouseUp(click);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        private void SelectRow(int index, bool shift, bool ctrl)
        {
            int anchor = shift ? ListMessage(Handle, GetAnchorIndex, IntPtr.Zero, IntPtr.Zero).ToInt32() : index;
            if (anchor < 0 || anchor >= Items.Count) anchor = index;
            changingSelection = true;
            BeginUpdate();
            try
            {
                if (shift)
                {
                    if (!ctrl) ClearSelected();
                    for (int i = Math.Min(anchor, index); i <= Math.Max(anchor, index); ++i)
                        if (!GetSelected(i)) SetSelected(i, true);
                }
                else if (ctrl) SetSelected(index, !GetSelected(index));
                else
                {
                    ClearSelected();
                    SetSelected(index, true);
                }
                ListMessage(Handle, SetAnchorIndex, new IntPtr(anchor), IntPtr.Zero);
                ListMessage(Handle, SetCaretIndex, new IntPtr(index), IntPtr.Zero);
            }
            finally { EndUpdate(); changingSelection = false; }
            OnSelectedIndexChanged(EventArgs.Empty);
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            if (!changingSelection) base.OnSelectedIndexChanged(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) pressedId = null;
            base.OnMouseCaptureChanged(e);
        }
    }
}
