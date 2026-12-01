using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Coder.Core.Text;

namespace Coder.Core.Editing;

/// <summary>
/// What <c>.editorconfig</c> files say about one file (https://editorconfig.org). Null means "not said": the
/// file's own indentation, the project's formatter settings and the user's settings decide instead.
/// </summary>
public sealed record EditorConfigProperties
{
    public bool? InsertSpaces { get; init; }

    /// <summary>Columns per indentation level (<c>indent_size</c>, or <c>tab_width</c> for tabs).</summary>
    public int? IndentSize { get; init; }

    public LineEnding? EndOfLine { get; init; }

    public bool? TrimTrailingWhitespace { get; init; }

    public bool? InsertFinalNewline { get; init; }

    /// <summary><c>charset</c> as written: <c>utf-8</c>, <c>utf-8-bom</c>, <c>latin1</c>, <c>utf-16le</c>, <c>utf-16be</c>.</summary>
    public string? Charset { get; init; }

    public int? MaxLineLength { get; init; }

    public bool IsEmpty => this == new EditorConfigProperties();
}

/// <summary>
/// Reads <c>.editorconfig</c> files: from the file's folder up to the one marked <c>root = true</c> (or the
/// drive's root), sections matched with EditorConfig's globs, nearer files and later sections winning, and
/// <c>unset</c> taking a property back. Parsed files are kept until they change on disk.
/// </summary>
public sealed partial class EditorConfig
{
    public const string FileName = ".editorconfig";

    private readonly ConcurrentDictionary<string, (DateTime Written, ParsedFile File)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The properties for <paramref name="path"/>; empty when no .editorconfig applies.</summary>
    public EditorConfigProperties Resolve(string path)
    {
        var full = Path.GetFullPath(path);
        var files = new List<(string Folder, ParsedFile File)>();
        for (var folder = Path.GetDirectoryName(full); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Read(Path.Combine(folder, FileName)) is { } file)
            {
                files.Add((folder, file));
                if (file.IsRoot)
                {
                    break;
                }
            }
        }

        // Farthest first, so nearer files (and later sections within a file) override.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = files.Count - 1; i >= 0; i--)
        {
            var (folder, file) = files[i];
            var relative = Path.GetRelativePath(folder, full).Replace('\\', '/');
            foreach (var section in file.Sections)
            {
                if (section.Matches(relative))
                {
                    foreach (var (key, value) in section.Properties)
                    {
                        values[key] = value;
                    }
                }
            }
        }

        return ToProperties(values);
    }

    private static EditorConfigProperties ToProperties(Dictionary<string, string> values)
    {
        string? Get(string key) => values.TryGetValue(key, out var value) && value != "unset" ? value : null;
        static int? Number(string? value) => int.TryParse(value, out var n) && n > 0 ? n : null;
        static bool? Flag(string? value) => value switch { "true" => true, "false" => false, _ => null };

        var style = Get("indent_style");
        var size = Get("indent_size");
        var tabWidth = Number(Get("tab_width"));
        var insertSpaces = style switch { "space" => true, "tab" => false, _ => (bool?)null };

        // indent_size = tab means "as wide as a tab"; for tabs, the tab's width is what is shown.
        var indent = size == "tab" ? tabWidth : Number(size);
        if (insertSpaces == false)
        {
            indent = tabWidth ?? indent;
        }

        return new EditorConfigProperties
        {
            InsertSpaces = insertSpaces,
            IndentSize = indent ?? (insertSpaces is null ? null : tabWidth),
            EndOfLine = Get("end_of_line") switch { "lf" => LineEnding.LF, "crlf" => LineEnding.CRLF, _ => null },
            TrimTrailingWhitespace = Flag(Get("trim_trailing_whitespace")),
            InsertFinalNewline = Flag(Get("insert_final_newline")),
            Charset = Get("charset"),
            MaxLineLength = Number(Get("max_line_length")),
        };
    }

    private ParsedFile? Read(string path)
    {
        DateTime written;
        try
        {
            if (!File.Exists(path))
            {
                _cache.TryRemove(path, out _);
                return null;
            }

            written = File.GetLastWriteTimeUtc(path);
            if (_cache.TryGetValue(path, out var cached) && cached.Written == written)
            {
                return cached.File;
            }

            var parsed = Parse(File.ReadAllText(path));
            _cache[path] = (written, parsed);
            return parsed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Parses the INI-like format: comments (# ;), [glob] sections, key = value (lower-cased).</summary>
    internal static ParsedFile Parse(string text)
    {
        var isRoot = false;
        var sections = new List<Section>();
        Section? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            if (line[0] == '[' && line.LastIndexOf(']') is var close and > 0)
            {
                current = new Section(line[1..close]);
                sections.Add(current);
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim().ToLowerInvariant();
            var value = line[(equals + 1)..].Trim();
            if (current is null)
            {
                if (key == "root")
                {
                    isRoot = value.Equals("true", StringComparison.OrdinalIgnoreCase);
                }

                continue; // the preamble only holds root
            }

            // Values are case-insensitive except free text; every value used here is a keyword or a number.
            current.Properties[key] = value.ToLowerInvariant();
        }

        return new ParsedFile(isRoot, sections);
    }

    internal sealed record ParsedFile(bool IsRoot, IReadOnlyList<Section> Sections);

    internal sealed class Section(string glob)
    {
        private readonly Regex _pattern = ToRegex(glob);

        public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

        /// <param name="relative">The file's path relative to the .editorconfig's folder, with forward slashes.</param>
        public bool Matches(string relative) => _pattern.IsMatch(relative);
    }

    /// <summary>
    /// An EditorConfig glob as a regex over the relative path. Without a slash it matches the file name in any
    /// folder; with one it is anchored at the .editorconfig's folder. * stays within a folder, ** crosses them,
    /// ? is one character, [abc] [!abc] are classes, {a,b} alternatives and {1..9} number ranges.
    /// </summary>
    internal static Regex ToRegex(string glob)
    {
        var anchored = glob.Contains('/', StringComparison.Ordinal);
        if (glob.StartsWith('/'))
        {
            glob = glob[1..];
        }

        var pattern = new StringBuilder(anchored ? "^" : "^(?:.*/)?");
        var braces = 0;
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '\\' when i + 1 < glob.Length:
                    pattern.Append(Regex.Escape(glob[++i].ToString()));
                    break;
                case '*' when i + 1 < glob.Length && glob[i + 1] == '*':
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/')
                    {
                        i++;
                        pattern.Append("(?:.*/)?"); // **/ : any folders, or none
                    }
                    else
                    {
                        pattern.Append(".*");
                    }

                    break;
                case '*':
                    pattern.Append("[^/]*");
                    break;
                case '?':
                    pattern.Append("[^/]");
                    break;
                case '[':
                    var end = glob.IndexOf(']', i + 1);
                    if (end < 0)
                    {
                        pattern.Append("\\[");
                        break;
                    }

                    var set = glob[(i + 1)..end];
                    pattern.Append('[').Append(set.StartsWith('!') ? "^" + set[1..] : set).Append(']');
                    i = end;
                    break;
                case '{':
                    var closing = glob.IndexOf('}', i + 1);
                    if (closing > 0 && NumberRange().Match(glob[(i + 1)..closing]) is { Success: true } range)
                    {
                        var from = int.Parse(range.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                        var to = int.Parse(range.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                        var numbers = Enumerable.Range(Math.Min(from, to), Math.Abs(to - from) + 1);
                        pattern.Append("(?:").Append(string.Join('|', numbers)).Append(')');
                        i = closing;
                    }
                    else if (closing > 0 && glob[(i + 1)..closing].Contains(',', StringComparison.Ordinal))
                    {
                        braces++;
                        pattern.Append("(?:");
                    }
                    else
                    {
                        pattern.Append("\\{");
                    }

                    break;
                case ',' when braces > 0:
                    pattern.Append('|');
                    break;
                case '}' when braces > 0:
                    braces--;
                    pattern.Append(')');
                    break;
                default:
                    pattern.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        pattern.Append('$');
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None));
    }

    [GeneratedRegex(@"^(-?\d+)\.\.(-?\d+)$")]
    private static partial Regex NumberRange();
}
