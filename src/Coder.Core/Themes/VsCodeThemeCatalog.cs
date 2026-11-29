using System.Text.Json;

namespace Coder.Core.Themes;

/// <summary>A color theme that can be used: where it came from and its file.</summary>
/// <param name="Id">Stable across extension updates (the extension's id and the theme's label), for settings.</param>
/// <param name="Source">The extension's name, or "Theme file".</param>
/// <param name="UiTheme">The theme format's base: "vs-dark", "vs", "hc-black" or "hc-light".</param>
public sealed record VsCodeThemeEntry(string Id, string Label, string Source, string UiTheme, string Path)
{
    public bool IsDark => UiTheme is "vs-dark" or "hc-black";
}

/// <summary>
/// Finds the color themes Coder can use: themes from extensions installed in Coder (the common theme format
/// that Open VSX themes use), and loose
/// <c>.json</c> theme files dropped in Coder's own themes folder.
/// </summary>
public static class VsCodeThemeCatalog
{
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Every theme in <paramref name="extensionFolders"/> (folders holding one folder per extension, each
    /// with a package.json that contributes themes) and in <paramref name="themesFolder"/>. Unreadable
    /// extensions are skipped. When an extension is installed in several versions, the newest folder wins.
    /// </summary>
    /// <param name="skip">Extension folders to leave out (those of disabled extensions).</param>
    public static IReadOnlyList<VsCodeThemeEntry> Discover(IEnumerable<string> extensionFolders, string? themesFolder, Func<string, bool>? skip = null)
    {
        var entries = new Dictionary<string, VsCodeThemeEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in extensionFolders.Where(Directory.Exists))
        {
            IEnumerable<string> extensions;
            try
            {
                extensions = Directory.EnumerateDirectories(root).Where(d => skip?.Invoke(d) != true).Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var extension in extensions)
            {
                foreach (var entry in FromExtension(extension))
                {
                    entries[entry.Id] = entry; // later (higher) versions replace earlier ones
                }
            }
        }

        if (themesFolder is not null && Directory.Exists(themesFolder))
        {
            foreach (var file in Directory.EnumerateFiles(themesFolder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                if (FromFile(file) is { } entry)
                {
                    entries[entry.Id] = entry;
                }
            }
        }

        return entries.Values.OrderBy(e => e.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The prefix of a theme id from an extension: <c>theme:publisher.name/Label</c>.</summary>
    public const string IdPrefix = "theme:";

    /// <summary>A saved theme id as it is now: ids saved by Coder before 0.10.0 began with <c>vscode:</c>.</summary>
    public static string MigrateId(string id) =>
        id.StartsWith("vscode:", StringComparison.Ordinal) ? IdPrefix + id["vscode:".Length..] : id;

    private static IEnumerable<VsCodeThemeEntry> FromExtension(string folder)
    {
        var manifest = Path.Combine(folder, "package.json");
        if (!File.Exists(manifest))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest), Options);
            var root = document.RootElement;
            if (!root.TryGetProperty("contributes", out var contributes) || !contributes.TryGetProperty("themes", out var themes) || themes.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var strings = LocalizedStrings(folder);
            var extensionId = $"{String(root, "publisher") ?? "unknown"}.{String(root, "name") ?? Path.GetFileName(folder)}";
            var source = Localize(String(root, "displayName"), strings) ?? String(root, "name") ?? Path.GetFileName(folder);
            var result = new List<VsCodeThemeEntry>();
            foreach (var theme in themes.EnumerateArray())
            {
                var label = Localize(String(theme, "label"), strings) ?? String(theme, "id");
                var path = String(theme, "path");
                if (label is null || path is null)
                {
                    continue;
                }

                result.Add(new VsCodeThemeEntry(
                    $"{IdPrefix}{extensionId}/{label}",
                    label,
                    source,
                    String(theme, "uiTheme") ?? "vs-dark",
                    Path.GetFullPath(Path.Combine(folder, path))));
            }

            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static VsCodeThemeEntry? FromFile(string file)
    {
        try
        {
            var theme = VsCodeTheme.Load(file);
            var label = theme.Name ?? Path.GetFileNameWithoutExtension(file);
            var uiTheme = theme.Type switch
            {
                "light" => "vs",
                "hc-black" or "hc-light" => theme.Type,
                _ => "vs-dark",
            };
            return new VsCodeThemeEntry($"file:{Path.GetFileName(file)}", label, "Theme file", uiTheme, file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>"%colorTheme.label%" placeholders are looked up in the extension's package.nls.json.</summary>
    private static string? Localize(string? value, IReadOnlyDictionary<string, string> strings) =>
        value is { Length: > 2 } && value[0] == '%' && value[^1] == '%'
            ? strings.GetValueOrDefault(value[1..^1]) ?? value.Trim('%')
            : value;

    private static Dictionary<string, string> LocalizedStrings(string folder)
    {
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        var file = Path.Combine(folder, "package.nls.json");
        if (!File.Exists(file))
        {
            return strings;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(file), Options);
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            // Plain strings, or { "message": "…", "comment": […] }.
            var text = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : String(entry.Value, "message");
            if (text is not null)
            {
                strings[entry.Name] = text;
            }
        }

        return strings;
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
