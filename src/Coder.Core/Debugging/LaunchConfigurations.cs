using System.Text.Json;
using System.Text.Json.Nodes;

namespace Coder.Core.Debugging;

/// <summary>
/// Launch configurations from a folder's <c>.coder/launch.json</c> (comments and trailing
/// commas allowed), with the usual variables filled in: <c>${workspaceFolder}</c>, <c>${workspaceFolderBasename}</c>,
/// <c>${file}</c>, <c>${fileDirname}</c>, <c>${fileBasename}</c>, <c>${fileBasenameNoExtension}</c>, <c>${env:NAME}</c>.
/// </summary>
public static class LaunchConfigurations
{
    /// <summary>Coder's own folder in a project, for settings that belong to the project.</summary>
    public const string ProjectFolder = ".coder";

    /// <summary>Where a folder's launch configurations are kept.</summary>
    public static string PathFor(string root) => Path.Combine(root, ProjectFolder, "launch.json");

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static IReadOnlyList<LaunchConfiguration> Read(string root, string? activeFile)
    {
        var path = PathFor(root);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var json = JsonNode.Parse(File.ReadAllText(path), documentOptions: Options);
            return json?["configurations"]?.AsArray().OfType<JsonObject>()
                .Where(c => c["type"]?.GetValueKind() == JsonValueKind.String && c["name"]?.GetValueKind() == JsonValueKind.String)
                .Select(c => Substitute(c.DeepClone(), root, activeFile) as JsonObject)
                .OfType<JsonObject>()
                .Select(c => new LaunchConfiguration(c["name"]!.GetValue<string>(), c["type"]!.GetValue<string>(), c["request"]?.GetValue<string>() ?? "launch", c))
                .ToList() ?? [];
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Fills in variables in every string of a configuration.</summary>
    public static JsonNode? Substitute(JsonNode? node, string root, string? activeFile)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    obj[key] = Substitute(obj[key]?.DeepClone(), root, activeFile);
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    array[i] = Substitute(array[i]?.DeepClone(), root, activeFile);
                }

                return array;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(Expand(value.GetValue<string>(), root, activeFile));
            default:
                return node;
        }
    }

    public static string Expand(string text, string root, string? activeFile)
    {
        if (!text.Contains("${", StringComparison.Ordinal))
        {
            return text;
        }

        var result = text
            .Replace("${workspaceFolder}", root, StringComparison.Ordinal)
            .Replace("${workspaceRoot}", root, StringComparison.Ordinal)
            .Replace("${workspaceFolderBasename}", Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), StringComparison.Ordinal)
            .Replace("${pathSeparator}", Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal);
        if (activeFile is not null)
        {
            result = result
                .Replace("${file}", activeFile, StringComparison.Ordinal)
                .Replace("${fileDirname}", Path.GetDirectoryName(activeFile) ?? root, StringComparison.Ordinal)
                .Replace("${fileBasename}", Path.GetFileName(activeFile), StringComparison.Ordinal)
                .Replace("${fileBasenameNoExtension}", Path.GetFileNameWithoutExtension(activeFile), StringComparison.Ordinal)
                .Replace("${relativeFile}", Path.GetRelativePath(root, activeFile), StringComparison.Ordinal);
        }

        var start = result.IndexOf("${env:", StringComparison.Ordinal);
        while (start >= 0)
        {
            var end = result.IndexOf('}', start);
            if (end < 0)
            {
                break;
            }

            var name = result[(start + 6)..end];
            var value = Environment.GetEnvironmentVariable(name) ?? string.Empty;
            result = result[..start] + value + result[(end + 1)..];
            start = result.IndexOf("${env:", start + value.Length, StringComparison.Ordinal);
        }

        return result;
    }
}
