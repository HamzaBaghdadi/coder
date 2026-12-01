using System.Text.Json;
using Coder.Core.Text;

namespace Coder.Core.Editing;

/// <summary>
/// The indentation a project uses, for a file that has none of its own yet (new, empty, or all at column 0):
/// the project's Prettier settings (<c>useTabs</c>, <c>tabWidth</c>), else what the files beside it use.
/// .editorconfig comes before this (see <see cref="EditorConfig"/>).
/// </summary>
public static class ProjectIndentation
{
    private static readonly string[] PrettierFiles = [".prettierrc", ".prettierrc.json", ".prettierrc.json5", ".prettierrc.yaml", ".prettierrc.yml"];
    private const int MaxSiblings = 12;
    private const long MaxSiblingBytes = 256 * 1024;

    public static (bool InsertSpaces, int TabSize)? Guess(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        return folder is null ? null : FromPrettier(folder) ?? FromSiblings(folder, path);
    }

    /// <summary>The nearest Prettier config up the folders (JSON or simple YAML, or "prettier" in package.json).</summary>
    internal static (bool InsertSpaces, int TabSize)? FromPrettier(string folder)
    {
        for (var dir = folder; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            try
            {
                foreach (var name in PrettierFiles)
                {
                    var file = Path.Combine(dir, name);
                    if (File.Exists(file))
                    {
                        return Read(File.ReadAllText(file)); // the nearest config decides, even when silent on indentation
                    }
                }

                var package = Path.Combine(dir, "package.json");
                if (File.Exists(package))
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(package), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                    if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("prettier", out var settings) && settings.ValueKind == JsonValueKind.Object)
                    {
                        return Read(settings.GetRawText());
                    }

                    return null; // a package root without Prettier settings: Prettier's defaults aren't the project's style
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>useTabs and tabWidth from a config's text: JSON, or YAML's "key: value" lines.</summary>
    internal static (bool InsertSpaces, int TabSize)? Read(string text)
    {
        bool? useTabs = null;
        int? tabWidth = null;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (json.RootElement.TryGetProperty("useTabs", out var tabs) && tabs.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    useTabs = tabs.GetBoolean();
                }

                if (json.RootElement.TryGetProperty("tabWidth", out var width) && width.TryGetInt32(out var w) && w > 0)
                {
                    tabWidth = w;
                }
            }
        }
        catch (JsonException)
        {
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
                if (parts is ["useTabs", var tabs])
                {
                    useTabs = tabs == "true";
                }
                else if (parts is ["tabWidth", var width] && int.TryParse(width, out var w) && w > 0)
                {
                    tabWidth = w;
                }
            }
        }

        return useTabs is null && tabWidth is null ? null : (useTabs != true, tabWidth ?? 2); // Prettier's default width is 2
    }

    /// <summary>The indentation most files of the same type in the folder use (then its parent).</summary>
    internal static (bool InsertSpaces, int TabSize)? FromSiblings(string folder, string path)
    {
        var extension = Path.GetExtension(path);
        foreach (var dir in new[] { folder, Path.GetDirectoryName(folder) })
        {
            if (dir is null || !Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                var votes = Directory.EnumerateFiles(dir, "*" + extension)
                    .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
                                && new FileInfo(f).Length is > 0 and < MaxSiblingBytes)
                    .Take(MaxSiblings)
                    .Select(f => Indentation.Detect(new TextDocument(File.ReadAllText(f))))
                    .OfType<(bool InsertSpaces, int TabSize)>()
                    .GroupBy(style => style)
                    .OrderByDescending(group => group.Count())
                    .FirstOrDefault();
                if (votes is not null)
                {
                    return votes.Key;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }
}
