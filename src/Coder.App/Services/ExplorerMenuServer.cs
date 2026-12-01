using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace Coder.App.Services;

/// <summary>
/// The "Open with Semi Coder" command of Windows 11's first right-click menu (<see cref="Windows11Menu"/>):
/// Coder.exe started by COM with <see cref="Argument"/>, serving File Explorer's <c>IExplorerCommand</c>
/// without any window. It opens the clicked items in a new Coder, and exits once File Explorer has
/// left it alone for a while.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ExplorerMenuServer
{
    public const string Argument = "--explorer-menu";

    private static readonly TimeSpan IdleExit = TimeSpan.FromMinutes(3);
    private static long _lastUse = Environment.TickCount64;

    public static bool IsServerLaunch(IReadOnlyList<string> args) => args.Any(arg => arg == Argument);

    /// <summary>Registers the command's class with COM, then serves calls on COM's threads until idle.</summary>
    public static int Run()
    {
        // COM calls arrive on its own (MTA) threads; this thread only registers and waits.
        var done = 0;
        var thread = new Thread(() =>
        {
            var clsid = new Guid(Windows11Menu.CommandClassId);
            var result = CoRegisterClassObject(ref clsid, new CommandFactory(), ClsctxLocalServer, RegclsMultipleUse, out var cookie);
            if (result < 0)
            {
                done = result;
                return;
            }

            while (Environment.TickCount64 - Interlocked.Read(ref _lastUse) < IdleExit.TotalMilliseconds)
            {
                Thread.Sleep(1000);
            }

            _ = CoRevokeClassObject(cookie);
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        return done;
    }

    private static void Touch() => Interlocked.Exchange(ref _lastUse, Environment.TickCount64);

    private const uint ClsctxLocalServer = 0x4;
    private const uint RegclsMultipleUse = 1;
    private const int ENotImpl = unchecked((int)0x80004001);
    private const int ClassENoAggregation = unchecked((int)0x80040110);
    private const int ENoInterface = unchecked((int)0x80004002);
    private const uint SigdnFileSysPath = 0x80058000;

    [DllImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoRegisterClassObject(ref Guid clsid, [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoRevokeClassObject(uint cookie);

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool lockServer);
    }

    [ComImport]
    [Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerCommand
    {
        [PreserveSig]
        int GetTitle(IShellItemArray? items, out IntPtr name);

        [PreserveSig]
        int GetIcon(IShellItemArray? items, out IntPtr icon);

        [PreserveSig]
        int GetToolTip(IShellItemArray? items, out IntPtr tip);

        [PreserveSig]
        int GetCanonicalName(out Guid name);

        [PreserveSig]
        int GetState(IShellItemArray? items, [MarshalAs(UnmanagedType.Bool)] bool okToBeSlow, out uint state);

        [PreserveSig]
        int Invoke(IShellItemArray? items, IBindCtx? context);

        [PreserveSig]
        int GetFlags(out uint flags);

        [PreserveSig]
        int EnumSubCommands(out IntPtr commands);
    }

    [ComImport]
    [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemArray
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);

        void GetPropertyStore(int flags, ref Guid iid, out IntPtr store);

        void GetPropertyDescriptionList(IntPtr key, ref Guid iid, out IntPtr list);

        void GetAttributes(int flags, uint mask, out uint attributes);

        void GetCount(out uint count);

        void GetItemAt(uint index, out IShellItem item);

        void EnumItems(out IntPtr items);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint form, out IntPtr name);

        void GetAttributes(uint mask, out uint attributes);

        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComVisible(true)]
    public sealed class CommandFactory : IClassFactory
    {
        public int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance)
        {
            Touch();
            instance = IntPtr.Zero;
            if (outer != IntPtr.Zero)
            {
                return ClassENoAggregation;
            }

            var unknown = Marshal.GetIUnknownForObject(new OpenWithCoderCommand());
            try
            {
                return Marshal.QueryInterface(unknown, in iid, out instance) == 0 ? 0 : ENoInterface;
            }
            finally
            {
                Marshal.Release(unknown);
            }
        }

        public int LockServer(bool lockServer)
        {
            Touch();
            return 0;
        }
    }

    /// <summary>One "Open with Semi Coder" item; File Explorer asks its title, icon and state, then invokes it.</summary>
    [ComVisible(true)]
    public sealed class OpenWithCoderCommand : IExplorerCommand
    {
        public int GetTitle(IShellItemArray? items, out IntPtr name)
        {
            Touch();
            name = Marshal.StringToCoTaskMemUni(ShellIntegration.MenuText);
            return 0;
        }

        public int GetIcon(IShellItemArray? items, out IntPtr icon)
        {
            Touch();
            icon = Marshal.StringToCoTaskMemUni($"{Environment.ProcessPath},0");
            return 0;
        }

        public int GetToolTip(IShellItemArray? items, out IntPtr tip)
        {
            tip = IntPtr.Zero;
            return ENotImpl;
        }

        public int GetCanonicalName(out Guid name)
        {
            name = new Guid(Windows11Menu.CommandClassId);
            return 0;
        }

        public int GetState(IShellItemArray? items, bool okToBeSlow, out uint state)
        {
            Touch();
            state = 0; // ECS_ENABLED
            return 0;
        }

        public int Invoke(IShellItemArray? items, IBindCtx? context)
        {
            Touch();
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var path in Paths(items))
            {
                start.ArgumentList.Add(path);
            }

            using (Process.Start(start))
            {
            }

            return 0;
        }

        public int GetFlags(out uint flags)
        {
            flags = 0; // ECF_DEFAULT
            return 0;
        }

        public int EnumSubCommands(out IntPtr commands)
        {
            commands = IntPtr.Zero;
            return ENotImpl;
        }

        private static List<string> Paths(IShellItemArray? items)
        {
            var paths = new List<string>();
            if (items is null)
            {
                return paths;
            }

            items.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                IntPtr name;
                try
                {
                    items.GetItemAt(i, out var item);
                    item.GetDisplayName(SigdnFileSysPath, out name);
                }
                catch (COMException)
                {
                    continue; // not a file or folder on disk (a library, "This PC")
                }

                try
                {
                    if (Marshal.PtrToStringUni(name) is { Length: > 0 } path)
                    {
                        paths.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(name);
                }
            }

            return paths;
        }
    }
}
