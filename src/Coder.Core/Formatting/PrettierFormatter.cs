using System.Diagnostics;
using System.Text;
using Coder.Core.Lsp;

namespace Coder.Core.Formatting;

/// <summary>
/// Formats with Prettier, the formatter most web projects use: the project's own when it has one (so its plugins
/// work), else the one Coder ships (see <see cref="ManagedServers"/>). Prettier finds the project's settings
/// (.prettierrc, "prettier" in package.json,
/// .editorconfig) from the file's path, so the result matches the project's.
/// </summary>
public sealed class PrettierFormatter(ManagedServers managed)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>The file types Prettier formats.</summary>
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".vue", ".css", ".scss", ".less",
        ".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx",
        ".json", ".jsonc", ".md", ".markdown", ".mdx", ".yaml", ".yml", ".graphql", ".gql", ".hbs", ".handlebars",
    };

    public static bool Handles(string? path) => path is not null && Extensions.Contains(Path.GetExtension(path));

    /// <summary>Whether Prettier is here or can be installed.</summary>
    public bool IsAvailable => managed.Find(ManagedTools.Prettier) is not null || managed.CanInstall;

    /// <summary>
    /// The formatted text of the file at <paramref name="path"/> (its current text is <paramref name="text"/>,
    /// unsaved edits included), or Prettier's error (a syntax error says where). Installs Prettier on first use.
    /// </summary>
    public async Task<(string? Formatted, string? Error)> FormatAsync(string path, string text, CancellationToken cancellationToken = default)
    {
        // The project's own Prettier first: its plugins (prettier-plugin-tailwindcss…) are installed for that
        // version, and loading them into another one breaks ("Missing visitor keys"). Coder's is the fallback.
        var script = ProjectPrettier(path);
        if (script is null)
        {
            if (managed.Find(ManagedTools.Prettier) is null && await managed.InstallAsync(ManagedTools.Prettier, cancellationToken).ConfigureAwait(false) is { } installError)
            {
                return (null, $"Couldn't install Prettier: {installError}");
            }

            script = managed.Find(ManagedTools.Prettier);
        }

        if (script is null || managed.Node() is not { } node)
        {
            return (null, "Prettier needs Node.js (https://nodejs.org).");
        }

        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = Path.GetDirectoryName(path) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : Environment.CurrentDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in (string[])[script, "--no-color", "--stdin-filepath", path])
        {
            start.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var process = Process.Start(start) ?? throw new IOException("Could not start Node.js.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(text.AsMemory(), timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0
                ? (await output.ConfigureAwait(false), null)
                : (null, Describe(await error.ConfigureAwait(false), path) ?? $"Prettier failed with exit code {process.ExitCode}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            return (null, "Prettier took too long.");
        }
    }

    /// <summary>
    /// The Prettier the file's project installed (the nearest <c>node_modules/prettier</c> above it), or null.
    /// Its script comes from its package.json's <c>bin</c>: <c>bin/prettier.cjs</c> in Prettier 3, <c>bin-prettier.js</c> in 2.
    /// </summary>
    public static string? ProjectPrettier(string path)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(path)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var package = Path.Combine(folder, "node_modules", "prettier");
            var manifest = Path.Combine(package, "package.json");
            if (!File.Exists(manifest))
            {
                continue;
            }

            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
                var bin = json.RootElement.TryGetProperty("bin", out var value)
                    ? value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString()
                    : value.ValueKind == System.Text.Json.JsonValueKind.Object && value.TryGetProperty("prettier", out var named) ? named.GetString()
                    : null
                    : null;
                if (bin is not null && Path.GetFullPath(Path.Combine(package, bin)) is var script && File.Exists(script))
                {
                    return script;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // unreadable: keep looking higher up, then Coder's own
            }
        }

        return null;
    }

    /// <summary>Prettier's error in one readable line: no color codes, no "[error]" prefix, no repeated file path.</summary>
    internal static string? Describe(string error, string path)
    {
        var clean = System.Text.RegularExpressions.Regex.Replace(error, @"\x1B\[[0-9;]*m", string.Empty);
        var line = clean.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (line is null)
        {
            return null;
        }

        line = System.Text.RegularExpressions.Regex.Replace(line, @"^\[error\]\s*", string.Empty);
        foreach (var shown in new[] { path, path.Replace('\\', '/') })
        {
            if (line.StartsWith(shown + ": ", StringComparison.OrdinalIgnoreCase))
            {
                line = line[(shown.Length + 2)..];
            }
        }

        return line;
    }
}
