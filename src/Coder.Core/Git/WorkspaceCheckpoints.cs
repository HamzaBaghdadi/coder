using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Coder.Core.Git;

/// <summary>
/// Snapshots of a folder's files, so a chat can put the code back to how it was before a message ("fork code
/// from this message"). Each folder gets a hidden git repository of its own under <paramref name="folder"/>, apart
/// from the project's own <c>.git</c> (which is never touched): a snapshot commits the whole working tree there
/// (honoring the project's <c>.gitignore</c>), and a restore puts changed files back and removes files added since.
/// </summary>
public sealed class WorkspaceCheckpoints(string folder) : IDisposable
{
    /// <summary>A snapshot that takes longer than this is given up (a huge folder without a .gitignore).</summary>
    public static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Left out of snapshots even without a .gitignore: dependencies and build output, which tools restore themselves.</summary>
    private static readonly string[] Excluded =
    [
        "node_modules/", "bin/", "obj/", ".vs/", ".idea/", "__pycache__/", ".venv/", "venv/", "target/", ".gradle/", ".dart_tool/", ".next/",
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Folder { get; } = folder;

    public void Dispose() => _gate.Dispose();

    /// <summary>Whether snapshots can be taken here (git is installed).</summary>
    public static bool IsAvailable => GitRepository.IsGitInstalled;

    /// <summary>Snapshots the folder's files; the checkpoint's id, or null when it couldn't be taken.</summary>
    public async Task<string?> SnapshotAsync(string root, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || !Directory.Exists(root))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SnapshotTimeout);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await CommitAsync(root, timeout.Token);
        }
        catch (Exception exception) when (exception is GitException or OperationCanceledException or IOException or UnauthorizedAccessException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Puts the folder's files back to a checkpoint: files changed or deleted since are restored, files added
    /// since are removed. The state before the restore is snapshotted first; its id is returned (to undo).
    /// </summary>
    public async Task<string> RestoreAsync(string root, string checkpoint, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = await CommitAsync(root, cancellationToken);
            var changes = (await RunAsync(root, ["diff", "--name-status", "--no-renames", "-z", checkpoint, now], cancellationToken))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var restore = new List<string>();
            for (var i = 0; i + 1 < changes.Length; i += 2)
            {
                var (status, path) = (changes[i], changes[i + 1]);
                if (status == "A")
                {
                    var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(file))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                        RemoveEmptyFolders(Path.GetDirectoryName(file), root);
                    }
                }
                else
                {
                    restore.Add(path);
                }
            }

            foreach (var chunk in restore.Chunk(100))
            {
                await RunAsync(root, ["checkout", checkpoint, "--", .. chunk], cancellationToken);
            }

            return now;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The files a restore to <paramref name="checkpoint"/> would change, compared with the folder now.</summary>
    public async Task<int> CountChangesSinceAsync(string root, string checkpoint, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = await CommitAsync(root, cancellationToken);
            return (await RunAsync(root, ["diff", "--name-only", "--no-renames", "-z", checkpoint, now], cancellationToken))
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Length;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> CommitAsync(string root, CancellationToken cancellationToken)
    {
        var gitDir = GitDir(root);
        if (!File.Exists(Path.Combine(gitDir, "HEAD")))
        {
            Directory.CreateDirectory(gitDir);
            await RunAsync(root, ["init", "-q"], cancellationToken);
            var info = Path.Combine(gitDir, "info");
            Directory.CreateDirectory(info);
            await File.WriteAllTextAsync(Path.Combine(info, "exclude"), string.Join('\n', Excluded) + "\n", cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(gitDir, "coder-folder.txt"), root, cancellationToken);
        }

        await RunAsync(root, ["add", "-A", "--ignore-errors", "--", "."], cancellationToken);
        await RunAsync(root, ["commit", "-q", "--allow-empty", "--no-verify", "-m", "checkpoint"], cancellationToken);
        return (await RunAsync(root, ["rev-parse", "HEAD"], cancellationToken)).Trim();
    }

    private string GitDir(string root)
    {
        var key = Path.GetFullPath(root).TrimEnd('\\', '/');
        if (OperatingSystem.IsWindows())
        {
            key = key.ToLowerInvariant();
        }

        return Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant());
    }

    private static void RemoveEmptyFolders(string? folder, string root)
    {
        var top = Path.GetFullPath(root).TrimEnd('\\', '/');
        while (folder is not null && Path.GetFullPath(folder).TrimEnd('\\', '/').Length > top.Length
               && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder);
        }
    }

    /// <summary>Runs git on the hidden repository with the folder as its work tree.</summary>
    private async Task<string> RunAsync(string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Lsp.ExecutableLocator.Find("git") ?? "git")
        {
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        string[] settings =
        [
            $"--git-dir={GitDir(root)}", $"--work-tree={root}",
            "-c", "core.quotepath=false", "-c", "core.autocrlf=false", "-c", "core.safecrlf=false", "-c", "core.longpaths=true",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=", "-c", "gc.auto=0", "-c", "commit.gpgsign=false",
            "-c", "user.name=Semi Coder", "-c", "user.email=checkpoints@coder.local", "-c", "advice.addEmbeddedRepo=false",
        ];
        foreach (var argument in (string[])[.. settings, .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        start.Environment.Remove("GIT_DIR");
        start.Environment.Remove("GIT_WORK_TREE");
        start.Environment.Remove("GIT_INDEX_FILE");

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new GitException("Could not start git.");
        }
        catch (Win32Exception exception)
        {
            throw new GitException($"Could not start git: {exception.Message}");
        }

        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // already gone
                }

                throw;
            }

            var text = await output;
            if (process.ExitCode != 0)
            {
                throw new GitException((await error).Trim() is { Length: > 0 } message ? message : $"git exited with {process.ExitCode}.");
            }

            return text;
        }
    }
}
