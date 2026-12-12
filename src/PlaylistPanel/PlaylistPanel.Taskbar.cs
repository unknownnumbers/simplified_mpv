using System;
using System.Runtime.InteropServices;

internal sealed partial class PlaylistPanel
{
    private const string PlayerAppId = "SimplifiedMpv.Player";
    private static readonly Guid AppUserModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private bool taskbarGrouped;

    private void GroupTaskbarWindows()
    {
        if (taskbarGrouped || !FindPlayerWindow()) return;

        taskbarGrouped = GroupHelperWithPlayer(playerWindow, Handle);
    }

    internal static bool GroupHelperWithPlayer(IntPtr player, IntPtr helper)
    {
        if (player == IntPtr.Zero) return false;
        string appId;
        if (!GetWindowAppId(player, out appId)) return false;
        if (string.IsNullOrEmpty(appId))
        {
            appId = PlayerAppId;
            // The two helper windows can be open and closed independently.
            if (!SetWindowAppId(player, appId)) return false;
        }
        return SetWindowAppId(helper, appId);
    }

    private void ReleaseTaskbarGroup()
    {
        if (taskbarGrouped && IsHandleCreated) SetWindowAppId(Handle, null);
        taskbarGrouped = false;
    }

    private static bool GetWindowAppId(IntPtr window, out string id)
    {
        id = null;
        Guid iid = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        if (SHGetPropertyStoreForWindow(window, ref iid, out store) < 0 || store == null) return false;
        var key = new PropertyKey { FormatId = AppUserModel, PropertyId = 5 };
        var value = new PropVariant();
        try
        {
            if (store.GetValue(ref key, out value) < 0) return false;
            if (value.Type == PropVariant.String) id = Marshal.PtrToStringUni(value.Pointer);
            return true;
        }
        finally
        {
            PropVariant.Clear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    private static bool SetWindowAppId(IntPtr window, string id)
    {
        Guid iid = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        if (SHGetPropertyStoreForWindow(window, ref iid, out store) < 0 || store == null) return false;
        var key = new PropertyKey { FormatId = AppUserModel, PropertyId = 5 };
        var value = new PropVariant();
        try
        {
            if (id != null)
            {
                value.Pointer = Marshal.StringToCoTaskMemUni(id);
                value.Type = PropVariant.String;
            }
            return store.SetValue(ref key, ref value) >= 0;
        }
        finally
        {
            PropVariant.Clear(ref value);
            Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out IPropertyStore store);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    public const ushort String = 31;
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(8)] public ulong Ticks;
    [FieldOffset(8)] public IntPtr Pointer;

    [DllImport("ole32.dll", EntryPoint = "PropVariantClear", ExactSpelling = true)]
    public static extern int Clear(ref PropVariant value);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
}
