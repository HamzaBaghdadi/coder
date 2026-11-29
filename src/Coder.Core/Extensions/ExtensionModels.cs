namespace Coder.Core.Extensions;

/// <summary>An extension offered by a source (Open VSX, Coder's registry), before it is installed.</summary>
/// <param name="Id">"publisher.name", as VS Code and Open VSX write it.</param>
/// <param name="DownloadUrl">The package: a .vsix (a zip whose <c>extension/</c> folder holds package.json) or a zip with package.json at its root.</param>
/// <param name="Sha256">The package's SHA-256 (hex), or null when the source gives none.</param>
/// <param name="Sha256Url">Where the source publishes the SHA-256 (Open VSX), read before installing.</param>
public sealed record ExtensionListing(
    string Id,
    string DisplayName,
    string Publisher,
    string Description,
    string Version,
    long DownloadCount,
    bool Verified,
    string? IconUrl,
    string DownloadUrl,
    string? Sha256,
    string? Sha256Url,
    string Source)
{
    /// <summary>The package includes a program Coder runs (with the user's consent), not just data.</summary>
    public bool RunsProgram { get; init; }

    /// <summary>Where the extension's README (Markdown) is, when the source says.</summary>
    public string? ReadmeUrl { get; init; }
}

/// <summary>A command an extension declares in its manifest (<c>contributes.commands</c>); its program runs it.</summary>
/// <param name="Category">Shown before the title in the palette ("Claude Code"); the extension's name when the manifest gives none.</param>
/// <param name="KeyBinding">Gesture text such as "Ctrl+Escape", or null.</param>
public sealed record ExtensionCommand(string Id, string Category, string Title, string? KeyBinding);

/// <summary>
/// A view an extension adds to the secondary side bar (<c>coder.views</c>): a tab whose content is a
/// terminal its program opens there. Showing the tab before that runs <see cref="Command"/>.
/// </summary>
public sealed record ExtensionView(string Id, string Title, string? Command)
{
    /// <summary>
    /// What the view shows: a <c>terminal</c> its program opens there, a <c>panel</c> (<c>panel/show</c>), or
    /// an <c>agent</c>: Coder's chat, talking to one of the extension's agents (<see cref="Agent"/>).
    /// </summary>
    public string Type { get; init; } = "terminal";

    /// <summary>For an <c>agent</c> view: the id of the agent (<c>coder.agents</c>) its chat talks to.</summary>
    public string? Agent { get; init; }

    /// <summary>
    /// In the primary side bar (<c>"location": "primarySidebar"</c>, with its own icon in the activity bar beside
    /// Explorer, like Solution Explorer) rather than the secondary one. Only panel views go there.
    /// </summary>
    public bool IsPrimary { get; init; }
}

/// <summary>
/// A debugger an extension brings (<c>coder.debuggers</c>): its program run with <see cref="Arguments"/> is a Debug
/// Adapter Protocol adapter for launches of <see cref="Type"/> ("coreclr"), used for files in <see cref="Languages"/>.
/// </summary>
/// <param name="Program">The extension's program for this machine, or null when it has none.</param>
public sealed record ExtensionDebugger(string Type, string Label, IReadOnlyList<string> Languages, string? Program, IReadOnlyList<string> Arguments);

/// <summary>A panel an extension opens as editor tabs (<c>coder.panels</c>), its content drawn by Coder (<c>panel/show</c>).</summary>
public sealed record ExtensionPanel(string Id, string Title);

/// <summary>
/// A coding agent an extension brings to Coder Agent (<c>coder.agents</c>): a program speaking the Agent Client
/// Protocol on stdio. It runs the extension's program (<c>coder.program</c>) with <see cref="Arguments"/>, or
/// its own (<c>program</c>, per platform), inside the extension's folder.
/// </summary>
/// <param name="Program">The program for this machine, or null when there is none for this platform.</param>
public sealed record ExtensionAgent(string Id, string Name, string? Program, IReadOnlyList<string> Arguments);

/// <summary>
/// A language server an extension brings (<c>coder.languageServers</c>): an npm package Coder installs into the
/// extension's own folder on first use (or ships in its <c>server</c> folder) and runs with Node.js, or the
/// extension's own program (<see cref="Program"/>). It runs beside the file's main server, in the projects it is
/// for, or as the main server itself (<see cref="Primary"/>).
/// </summary>
/// <param name="Packages">npm packages as <c>name@version</c> (pinned).</param>
/// <param name="Script">The script to run, relative to node_modules (<c>@angular/language-server/index.js</c>).</param>
/// <param name="Arguments">Its arguments; <c>${projectRoot}</c> and <c>${serverHome}</c> (the folder holding its node_modules) are filled in.</param>
/// <param name="RootMarkers">Files that mark a project's root for it (<c>angular.json</c>).</param>
/// <param name="ActivationFiles">It runs for a project with one of these files in its root...</param>
/// <param name="ActivationDependencies">...or one of these packages in its package.json.</param>
public sealed record ExtensionLanguageServer(
    string Name,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Packages,
    string Script,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> RootMarkers,
    IReadOnlyList<string> ActivationFiles,
    IReadOnlyList<string> ActivationDependencies)
{
    /// <summary>Its configuration (<c>workspace/configuration</c>), as JSON keyed by section.</summary>
    public string? Settings { get; init; }

    /// <summary>Options sent with <c>initialize</c> (JSON).</summary>
    public string? InitializationOptions { get; init; }

    /// <summary>
    /// The program that is the server (<c>"program": true</c>: the extension's <c>coder.program</c>, run with
    /// <see cref="Arguments"/>), instead of an npm package; null for an npm server.
    /// </summary>
    public string? Program { get; init; }

    /// <summary>
    /// The main server for its languages (<c>"primary": true</c>) in the projects it is for, in place of Coder's
    /// built-in one (C# for Coder's Roslyn instead of csharp-ls); otherwise it runs beside the main server.
    /// </summary>
    public bool Primary { get; init; }

    /// <summary>Whether a project (by its root folder) is one it is for: every project when it names no activation.</summary>
    public bool IsUsedBy(string root)
    {
        if (ActivationFiles.Count == 0 && ActivationDependencies.Count == 0)
        {
            return true;
        }

        try
        {
            if (ActivationFiles.Any(file => File.Exists(Path.Combine(root, file))))
            {
                return true;
            }

            var package = Path.Combine(root, "package.json");
            if (ActivationDependencies.Count == 0 || !File.Exists(package))
            {
                return false;
            }

            var text = File.ReadAllText(package);
            return ActivationDependencies.Any(dependency => text.Contains($"\"{dependency}\"", StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>An extension in Coder's extensions folder.</summary>
/// <param name="Themes">The color themes it contributes (their labels).</param>
public sealed record InstalledExtension(string Id, string DisplayName, string Publisher, string Description, string Version, string Folder, IReadOnlyList<string> Themes)
{
    /// <summary>The extension's icon file (from package.json), when it has one.</summary>
    public string? IconPath { get; init; }

    /// <summary>Where it was installed from ("Open VSX", "Coder"); null for extensions installed before Coder recorded it.</summary>
    public string? Source { get; init; }

    /// <summary>The languages it has snippets for (<c>contributes.snippets</c>), each once; "*" for a file of scoped snippets.</summary>
    public IReadOnlyList<string> SnippetLanguages { get; init; } = [];

    /// <summary>True when the manifest declares a program (<c>coder.program</c>), for any platform.</summary>
    public bool DeclaresProgram { get; init; }

    /// <summary>The program to run on this machine (inside the extension's folder), or null when it has none for this platform.</summary>
    public string? ProgramPath { get; init; }

    /// <summary>The commands it adds to the palette (<c>contributes.commands</c>).</summary>
    public IReadOnlyList<ExtensionCommand> Commands { get; init; } = [];

    /// <summary>The views it adds to the secondary side bar (<c>coder.views</c>).</summary>
    public IReadOnlyList<ExtensionView> Views { get; init; } = [];

    /// <summary>The panels it opens as editor tabs (<c>coder.panels</c>).</summary>
    public IReadOnlyList<ExtensionPanel> Panels { get; init; } = [];

    /// <summary>The coding agents it brings to Coder Agent (<c>coder.agents</c>).</summary>
    public IReadOnlyList<ExtensionAgent> Agents { get; init; } = [];

    /// <summary>The debuggers it brings (<c>coder.debuggers</c>); they run only with the user's consent, like a program.</summary>
    public IReadOnlyList<ExtensionDebugger> Debuggers { get; init; } = [];

    /// <summary>The language servers it brings (<c>coder.languageServers</c>); they run only with the user's consent, like a program.</summary>
    public IReadOnlyList<ExtensionLanguageServer> LanguageServers { get; init; } = [];

    /// <summary>The SHA-256 of the package it was installed from, when Coder recorded it; consent to run its program is tied to it.</summary>
    public string? PackageSha256 { get; init; }
}

/// <summary>Somewhere extensions can be found.</summary>
public interface IExtensionSource
{
    /// <summary>Shown on each result ("Open VSX").</summary>
    string Name { get; }

    /// <summary>Extensions Coder can use that match the query (popular ones for an empty query).</summary>
    /// <exception cref="ExtensionException">The source can't be reached or answered with something unreadable.</exception>
    Task<IReadOnlyList<ExtensionListing>> SearchAsync(string query, CancellationToken cancellationToken = default);

    /// <summary>The extension with this id ("publisher.name"), latest version, or null when the source doesn't have it (Settings Sync).</summary>
    /// <exception cref="ExtensionException">The source can't be reached.</exception>
    async Task<ExtensionListing?> FindAsync(string id, CancellationToken cancellationToken = default) =>
        (await SearchAsync(id, cancellationToken)).FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The listing's README (Markdown), or null when the source has none or it can't be fetched.</summary>
    Task<string?> GetReadmeAsync(ExtensionListing listing, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Searching, downloading or installing failed; the message says why, for the user.</summary>
public sealed class ExtensionException(string message, Exception? inner = null) : Exception(message, inner);
