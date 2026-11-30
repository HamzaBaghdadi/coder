using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Coder.App.Services;

/// <summary>
/// <c>coder --wait file</c>, the way git uses an editor (<c>git config --global core.editor "coder --wait"</c>):
/// the file opens in a running Coder window, and the command returns once its tab is closed. Each Coder
/// process listens on its own pipe (named after the profile and its process id); the command picks the
/// window to use, starting Coder first when none is running.
/// <para>Protocol, one line each: the client sends <c>query</c> and reads back
/// <c>&lt;last active, UTC ticks&gt;\t&lt;open folder&gt;</c>; or it sends <c>wait</c>, the paths, an empty
/// line, and reads <c>done</c> once every tab is closed; or <c>open</c>, the paths and an empty line (plain
/// <c>coder file</c>), and reads <c>done</c> as soon as they are opened.</para>
/// </summary>
public static class OpenRequests
{
    /// <summary>Set in Coder's environment, so a command run in one of its terminals goes to that window.</summary>
    public const string ProcessVariable = "CODER_PID";

    private const string QueryCommand = "query";
    private const string WaitCommand = "wait";
    private const string OpenCommand = "open";
    private const string Done = "done";

    /// <summary>Pipes of one profile (another <c>--user-data-dir</c> is another set of windows).</summary>
    public static string PipePrefix(string settingsPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(settingsPath).ToUpperInvariant()));
        return $"Coder.{Environment.UserName}.{Convert.ToHexString(hash, 0, 6)}.";
    }

    /// <summary>Is this a <c>--wait</c> command line?</summary>
    public static bool IsWait(IReadOnlyList<string> args) => args.Any(arg => arg is "--wait" or "-w");

    /// <summary>
    /// Runs the command side: hands the files to a window and blocks until they're closed. Returns the
    /// exit code (git goes on either way: a window that closes ends the wait too).
    /// </summary>
    public static int RunClient(string settingsPath, IReadOnlyList<string> paths, IReadOnlyList<string> launchArgs)
    {
        var files = paths.Select(Path.GetFullPath).ToList();
        if (files.Count == 0)
        {
            return 0;
        }

        var prefix = PipePrefix(settingsPath);
        var pipe = ChooseWindow(prefix, files);
        if (pipe is null)
        {
            // No window yet: start one (it restores the last folder), then wait for it to listen.
            if (Environment.ProcessPath is not { } exe)
            {
                return 1;
            }

            // Through the shell: the window mustn't inherit the terminal's handles and keep them open.
            var start = new ProcessStartInfo(exe) { UseShellExecute = true };
            foreach (var arg in launchArgs)
            {
                start.ArgumentList.Add(arg);
            }

            using (Process.Start(start))
            {
            }

            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (pipe is null && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
                pipe = ChooseWindow(prefix, files);
            }

            if (pipe is null)
            {
                return 1;
            }
        }

        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            if (OperatingSystem.IsWindows())
            {
                _ = AllowSetForegroundWindow(-1); // this process has the foreground (the terminal): Coder may take it
            }

            Send(client, $"{WaitCommand}\n{string.Join('\n', files)}\n\n");
            using var reader = new StreamReader(client, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line == Done)
                {
                    break;
                }
            }

            return 0; // done, or the window closed
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    /// <summary>
    /// <c>coder file.ts</c> / <c>coder folder</c> without <c>--wait</c>: hands the paths to a running window and
    /// returns true, or returns false when this command should start a window of its own. Files go to the window
    /// chosen as for <c>--wait</c>. A folder goes to the window that already has it open (brought to the front),
    /// or, with <paramref name="reuseWindow"/> (<c>-r</c>), to the chosen window in place of its folder; any other
    /// folder gets a new window, so an open workspace is never replaced unasked.
    /// </summary>
    public static bool TryHandOff(string settingsPath, IReadOnlyList<string> paths, bool reuseWindow)
    {
        var full = paths.Select(Path.GetFullPath).ToList();
        if (full.Count == 0)
        {
            return false;
        }

        var prefix = PipePrefix(settingsPath);
        var folders = full.Where(Directory.Exists).ToList();
        string? pipe;
        if (folders.Count == 0)
        {
            pipe = ChooseWindow(prefix, full);
        }
        else if (folders.Count == 1 && full.Count == 1)
        {
            pipe = reuseWindow ? ChooseWindow(prefix, full) : WindowWithFolder(prefix, folders[0]);
        }
        else
        {
            return false; // several folders, or folders and files: a window of their own
        }

        if (pipe is null)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            if (OperatingSystem.IsWindows())
            {
                _ = AllowSetForegroundWindow(-1); // this process has the foreground (the terminal): Coder may take it
            }

            Send(client, $"{OpenCommand}\n{string.Join('\n', full)}\n\n");
            using var reader = new StreamReader(client, Encoding.UTF8);
            return reader.ReadLine() == Done;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false; // that window is closing: open a new one
        }
    }

    /// <summary>The window whose open folder is <paramref name="folder"/>, if any.</summary>
    private static string? WindowWithFolder(string prefix, string folder)
    {
        var wanted = Path.TrimEndingDirectorySeparator(folder);
        foreach (var pipe in ListPipes(prefix))
        {
            if (Query(pipe) is { Folder.Length: > 0 } info
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(info.Folder)), wanted, StringComparison.OrdinalIgnoreCase))
            {
                return pipe;
            }
        }

        return null;
    }

    /// <summary>
    /// The window to use: the one whose terminal ran the command, else the one whose folder holds the
    /// files (git's files are inside the repository's .git), else the one used last.
    /// </summary>
    private static string? ChooseWindow(string prefix, IReadOnlyList<string> files)
    {
        var pipes = ListPipes(prefix);
        if (Environment.GetEnvironmentVariable(ProcessVariable) is { Length: > 0 } pid && pipes.Contains(prefix + pid))
        {
            return prefix + pid;
        }

        string? best = null;
        var bestScore = (Contains: false, Active: long.MinValue);
        foreach (var pipe in pipes)
        {
            if (Query(pipe) is not { } info)
            {
                continue;
            }

            var contains = info.Folder.Length > 0 && files.All(file => IsInside(file, info.Folder));
            var score = (contains, info.LastActive);
            if (best is null || score.CompareTo(bestScore) > 0)
            {
                (best, bestScore) = (pipe, score);
            }
        }

        return best;
    }

    private static List<string> ListPipes(string prefix)
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\")
                .Select(Path.GetFileName)
                .Where(name => name is not null && name.StartsWith(prefix, StringComparison.Ordinal))
                .Select(name => name!)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static (long LastActive, string Folder)? Query(string pipe)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(1000);
            Send(client, QueryCommand + "\n");
            using var reader = new StreamReader(client, Encoding.UTF8);
            var parts = reader.ReadLine()?.Split('\t', 2);
            return parts is [var ticks, var folder] && long.TryParse(ticks, out var active) ? (active, folder) : null;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null; // a window that is closing
        }
    }

    /// <summary>Writes the request as it is (no writer left to flush into a pipe Coder has closed).</summary>
    private static void Send(Stream pipe, string request)
    {
        pipe.Write(Encoding.UTF8.GetBytes(request));
        pipe.Flush();
    }

    private static bool IsInside(string file, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool AllowSetForegroundWindow(int processId);
}

/// <summary>The window side of <see cref="OpenRequests"/>: listens on this process's pipe.</summary>
public sealed class OpenRequestServer : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipeName;
    private readonly Func<(long LastActive, string Folder)> _describe;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task> _openAndWait;
    private readonly Func<IReadOnlyList<string>, Task> _open;

    /// <param name="describe">When the window was last active and its open folder (called on the pipe's thread).</param>
    /// <param name="openAndWait">Opens the files and completes when all are closed.</param>
    /// <param name="open">Opens files and folders (plain <c>coder path</c>) and completes once they are open.</param>
    public OpenRequestServer(string settingsPath, Func<(long LastActive, string Folder)> describe, Func<IReadOnlyList<string>, CancellationToken, Task> openAndWait,
        Func<IReadOnlyList<string>, Task> open)
    {
        _open = open;
        _pipeName = OpenRequests.PipePrefix(settingsPath) + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _describe = describe;
        _openAndWait = openAndWait;
    }

    public void Start()
    {
        Environment.SetEnvironmentVariable(OpenRequests.ProcessVariable, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _ = Task.Run(ListenAsync);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(1000); // the pipe couldn't be created right now: try again
                continue;
            }

            _ = ServeAsync(pipe);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n", AutoFlush = true };
                var command = await reader.ReadLineAsync(_stop.Token);
                if (command == "query")
                {
                    var (active, folder) = _describe();
                    await writer.WriteLineAsync($"{active.ToString(System.Globalization.CultureInfo.InvariantCulture)}\t{folder}");
                    return;
                }

                if (command is not ("wait" or "open"))
                {
                    return;
                }

                var paths = new List<string>();
                while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } path)
                {
                    paths.Add(path);
                }

                if (command == "open")
                {
                    await _open(paths);
                }
                else
                {
                    await _openAndWait(paths, _stop.Token);
                }

                await writer.WriteLineAsync("done");
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // the command went away (Ctrl+C), or Coder is closing: its end of the pipe sees that
            }
        }
    }
}
