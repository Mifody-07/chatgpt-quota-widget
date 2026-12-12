using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal sealed class Desktops : IDisposable
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter,
        SafeWaitHandle signal, bool asynchronous);

    readonly AutoResetEvent changed = new(false);
    RegistryKey? key;
    RegisteredWaitHandle? wait;

    public void Watch(Dispatcher dispatcher, Action onSwitch)
    {
        try
        {
            key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key == null || !Arm()) return;
            wait = ThreadPool.RegisterWaitForSingleObject(changed, (_, _) =>
                dispatcher.InvokeAsync(() =>
                {
                    if (key == null) return;
                    Arm();
                    next = default;
                    onSwitch();
                }, DispatcherPriority.Send), null, Timeout.Infinite, false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException)
        {
            // Periodic checks still work if the notification is unavailable.
        }
    }

    bool Arm() => RegNotifyChangeKeyValue(key!.Handle, false, 4 /* LAST_SET */, changed.SafeWaitHandle, true) == 0;

    public void Dispose()
    {
        wait?.Unregister(null);
        key?.Dispose();
        key = null;
        changed.Dispose();
    }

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
            if (Registry.GetValue(@"HKEY_CURRENT_USER\" + KeyPath,
                "CurrentVirtualDesktop", null) is not byte[] { Length: 16 } bytes) return;
            var id = new Guid(bytes);
            if (id == Guid.Empty || id == previous) return;
            manager ??= (IDesktopManager)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
            if (display != IntPtr.Zero && !manager.IsWindowOnCurrentVirtualDesktop(display))
                manager.MoveWindowToDesktop(display, ref id);
            if (!manager.IsWindowOnCurrentVirtualDesktop(slot)) manager.MoveWindowToDesktop(slot, ref id);
            previous = id;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.IO.IOException)
        {
            manager = null;
            next = DateTimeOffset.Now.AddMilliseconds(250);
        }
    }
}
