using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Coder.App.Services;

/// <summary>
/// What right-clicking Coder on the taskbar (or in Start) shows, like VS Code: "Recent" folders, each
/// opening in a new window, and a "New Window" task. Folders the user removes from the list there stay
/// out of it.
/// </summary>
[SupportedOSPlatform("windows")]
public static class JumpList
{
    /// <summary>The argument of "New Window": a window with no folder (the last one isn't restored).</summary>
    public const string NewWindowArgument = "--new-window";

    private const int MaxRecent = 10;

    /// <summary>
    /// The installed Coder's app ID, the one Velopack gives its shortcuts. Coder's windows must use it
    /// too, or the taskbar shows them apart from the pinned icon and without this list.
    /// </summary>
    public static string? InstalledAppId
    {
        get
        {
            var folder = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty);
            return string.Equals(Path.GetFileName(folder), "current", StringComparison.OrdinalIgnoreCase) ? "velopack.Coder" : null;
        }
    }

    /// <summary>Gives this process the installed app ID (before any window is shown).</summary>
    public static void UseInstalledAppId()
    {
        if (InstalledAppId is { } id)
        {
            _ = SetCurrentProcessExplicitAppUserModelID(id);
        }
    }

    /// <summary>Rewrites the list with these folders (most recent first). Failures are ignored: it's a nicety.</summary>
    public static void Update(IEnumerable<string> recentFolders)
    {
        if (Environment.ProcessPath is not { } exe)
        {
            return;
        }

        try
        {
            var list = (ICustomDestinationList)new DestinationList();
            if (InstalledAppId is { } id)
            {
                list.SetAppID(id);
            }

            var objectArray = typeof(IObjectArray).GUID;
            list.BeginList(out _, ref objectArray, out var removedObject);
            var removed = RemovedArguments((IObjectArray)removedObject);

            var recent = (IObjectCollection)new EnumerableObjectCollection();
            foreach (var folder in recentFolders.Where(Directory.Exists).Take(MaxRecent))
            {
                var argument = Quote(folder);
                if (!removed.Contains(argument))
                {
                    recent.AddObject(Link(exe, argument, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder, folder,
                        Path.Combine(Environment.SystemDirectory, "imageres.dll"), 3)); // the folder icon
                }
            }

            recent.GetCount(out var count);
            if (count > 0)
            {
                list.AppendCategory("Recent", (IObjectArray)recent);
            }

            var tasks = (IObjectCollection)new EnumerableObjectCollection();
            tasks.AddObject(Link(exe, NewWindowArgument, "New Window", "Open a new Semi Coder window", exe, 0));
            list.AddUserTasks((IObjectArray)tasks);
            list.CommitList();
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            // Jump lists turned off ("Show recently opened items" in Settings), or the shell is busy.
        }
    }

    private static HashSet<string> RemovedArguments(IObjectArray removed)
    {
        var arguments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        removed.GetCount(out var count);
        var shellLink = typeof(IShellLinkW).GUID;
        for (uint i = 0; i < count; i++)
        {
            removed.GetAt(i, ref shellLink, out var item);
            if (item is IShellLinkW link)
            {
                var buffer = new char[2048];
                link.GetArguments(buffer, buffer.Length);
                arguments.Add(new string(buffer).TrimEnd('\0'));
            }
        }

        return arguments;
    }

    private static IShellLinkW Link(string exe, string arguments, string title, string description, string iconPath, int iconIndex)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(exe);
        link.SetArguments(arguments);
        link.SetDescription(description);
        link.SetIconLocation(iconPath, iconIndex);

        // The shown name is the link's title property, not its file name (it has none).
        var store = (IPropertyStore)link;
        var key = new PropertyKey(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2); // PKEY_Title
        var value = new PropVariant(title);
        try
        {
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            value.Clear();
        }

        return link;
    }

    private static string Quote(string path) => $"\"{path}\"";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [ComImport]
    [Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6")]
    private class DestinationList;

    [ComImport]
    [Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a")]
    private class EnumerableObjectCollection;

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [Guid("6332debf-87b5-4670-90c0-5e57b408a49e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);

        void BeginList(out uint minSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object removed);

        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, IObjectArray items);

        void AppendKnownCategory(int category);

        void AddUserTasks(IObjectArray tasks);

        void CommitList();

        void GetRemovedDestinations(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object removed);

        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? appId);

        void AbortList();
    }

    [ComImport]
    [Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);

        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);
    }

    [ComImport]
    [Guid("5632b1a4-e38a-400a-928a-d4cd63230295")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        // IObjectArray
        void GetCount(out uint count);

        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

        // IObjectCollection
        void AddObject([MarshalAs(UnmanagedType.Interface)] object item);

        void AddFromArray(IObjectArray source);

        void RemoveObjectAt(uint index);

        void Clear();
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray)] char[] file, int length, IntPtr findData, uint flags);

        void GetIDList(out IntPtr idList);

        void SetIDList(IntPtr idList);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray)] char[] name, int length);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray)] char[] directory, int length);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray)] char[] arguments, int length);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int showCommand);

        void SetShowCmd(int showCommand);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray)] char[] iconPath, int length, out int iconIndex);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);

        void GetAt(uint index, out PropertyKey key);

        void GetValue(ref PropertyKey key, out PropVariant value);

        void SetValue(ref PropertyKey key, ref PropVariant value);

        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid formatId, int propertyId)
    {
        private readonly Guid _formatId = formatId;
        private readonly int _propertyId = propertyId;
    }

    /// <summary>A PROPVARIANT holding a string (VT_LPWSTR), the only kind needed here.</summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        private ushort _type;

        [FieldOffset(8)]
        private IntPtr _pointer;

        [FieldOffset(16)]
        private IntPtr _padding; // PROPVARIANT is 24 bytes on 64-bit

        public PropVariant(string value)
        {
            _type = 31; // VT_LPWSTR
            _pointer = Marshal.StringToCoTaskMemUni(value);
            _padding = IntPtr.Zero;
        }

        public void Clear()
        {
            if (_pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(_pointer);
                _pointer = IntPtr.Zero;
            }
        }
    }
}
