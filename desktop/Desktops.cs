using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal sealed class Desktops
{
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopManager
    {
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsWindowOnCurrentVirtualDesktop(IntPtr window);
        Guid GetWindowDesktopId(IntPtr window);
        void MoveWindowToDesktop(IntPtr window, ref Guid desktop);
    }

    IDesktopManager? manager;
    Guid previous;
    DateTimeOffset next;

    public void Follow(IntPtr slot, IntPtr display)
    {
        if (DateTimeOffset.Now < next) return;
        next = DateTimeOffset.Now.AddSeconds(1);
        try
        {
            // Explorer's current desktop value is optional on older Windows builds.
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops",
                "CurrentVirtualDesktop", null) is not byte[] { Length: 16 } bytes) return;
            var id = new Guid(bytes);
            if (id == Guid.Empty || id == previous) return;
            manager ??= (IDesktopManager)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
            if (!manager.IsWindowOnCurrentVirtualDesktop(slot)) manager.MoveWindowToDesktop(slot, ref id);
            if (display != IntPtr.Zero && !manager.IsWindowOnCurrentVirtualDesktop(display))
                manager.MoveWindowToDesktop(display, ref id);
            previous = id;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.IO.IOException)
        {
            manager = null;
            next = DateTimeOffset.Now.AddSeconds(10);
        }
    }
}
