using Coder.Core.Editing;
using Coder.Core.Text;

namespace Coder.Core.Tests;

/// <summary>.editorconfig (editorconfig.org) and the project's indentation for files that have none yet.</summary>
public sealed class EditorConfigTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("coder-editorconfig-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Sections_match_by_glob_and_later_ones_win()
    {
        Write(".editorconfig", """
            root = true

            # every file
            [*]
            indent_style = space
            indent_size = 4
            end_of_line = lf
            insert_final_newline = true
            trim_trailing_whitespace = true
            charset = utf-8

            [*.{ts,tsx}]
            indent_size = 2

            [Makefile]
            indent_style = tab

            [*.md]
            trim_trailing_whitespace = false

            [src/legacy/**.cs]
            indent_style = tab
            tab_width = 8

            [*.{json,yml}]
            indent_size = unset
            """);
        var config = new EditorConfig();

        var tsx = config.Resolve(Path.Combine(_root, "app", "components", "hero.tsx"));
        Assert.Equal(new EditorConfigProperties { InsertSpaces = true, IndentSize = 2, EndOfLine = LineEnding.LF, InsertFinalNewline = true, TrimTrailingWhitespace = true, Charset = "utf-8" }, tsx);

        Assert.Equal(4, config.Resolve(Path.Combine(_root, "Program.cs")).IndentSize);
        Assert.Equal(false, config.Resolve(Path.Combine(_root, "Makefile")).InsertSpaces);
        Assert.Equal(false, config.Resolve(Path.Combine(_root, "docs", "README.md")).TrimTrailingWhitespace);
        Assert.Equal((false, 8), (config.Resolve(Path.Combine(_root, "src", "legacy", "old", "Thing.cs")) is var legacy ? (legacy.InsertSpaces, legacy.IndentSize) : default));
        Assert.Equal(4, config.Resolve(Path.Combine(_root, "Thing.cs")).IndentSize); // the path glob is anchored
        Assert.Null(config.Resolve(Path.Combine(_root, "package.json")).IndentSize); // unset takes it back
    }

    [Fact]
    public void Nearer_files_override_and_root_stops_the_search()
    {
        Write(".editorconfig", "[*]\nindent_size = 8\nend_of_line = crlf\n");
        Write("repo/.editorconfig", "root = true\n[*]\nindent_style = space\nindent_size = 4\n");
        Write("repo/web/.editorconfig", "[*.ts]\nindent_size = 2\n");
        var config = new EditorConfig();

        var ts = config.Resolve(Path.Combine(_root, "repo", "web", "main.ts"));
        Assert.Equal(2, ts.IndentSize);
        Assert.Null(ts.EndOfLine); // above the root: not read
        Assert.Equal(4, config.Resolve(Path.Combine(_root, "repo", "web", "main.css")).IndentSize);
        Assert.True(config.Resolve(Path.Combine(_root, "elsewhere.txt")) is { IndentSize: 8, EndOfLine: LineEnding.CRLF });
    }

    [Fact]
    public void Tabs_ranges_and_changes_on_disk()
    {
        var file = Write(".editorconfig", "root = true\n[*.go]\nindent_style = tab\nindent_size = tab\ntab_width = 4\n[part{1..3}.txt]\nindent_size = 3\n");
        var config = new EditorConfig();
        Assert.True(config.Resolve(Path.Combine(_root, "main.go")) is { InsertSpaces: false, IndentSize: 4 });
        Assert.Equal(3, config.Resolve(Path.Combine(_root, "part2.txt")).IndentSize);
        Assert.Null(config.Resolve(Path.Combine(_root, "part7.txt")).IndentSize);
        Assert.True(config.Resolve(Path.Combine(_root, "none.rs")).IsEmpty);

        File.WriteAllText(file, "root = true\n[*.go]\nindent_style = space\nindent_size = 2\n");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5)); // read again once it changes
        Assert.True(config.Resolve(Path.Combine(_root, "main.go")) is { InsertSpaces: true, IndentSize: 2 });
    }

    [Fact]
    public void A_new_file_takes_the_projects_indentation()
    {
        // Prettier's settings, the nearest config deciding (JSON, YAML, or "prettier" in package.json).
        Write("web/.prettierrc", "{ \"useTabs\": false, \"tabWidth\": 2 }");
        Assert.Equal((true, 2), ProjectIndentation.Guess(Path.Combine(_root, "web", "src", "new.ts")));
        Write("tabs/.prettierrc.yaml", "useTabs: true\n");
        Assert.Equal((false, 2), ProjectIndentation.Guess(Path.Combine(_root, "tabs", "new.ts")));
        Write("pkg/package.json", "{ \"name\": \"x\", \"prettier\": { \"tabWidth\": 4 } }");
        Assert.Equal((true, 4), ProjectIndentation.Guess(Path.Combine(_root, "pkg", "new.js")));

        // Without Prettier: what the files of the same type beside it use.
        Write("plain/a.py", "def a():\n  return 1\n");
        Write("plain/b.py", "def b():\n  if x:\n    return 2\n");
        Write("plain/c.txt", "\tnot python\n");
        Assert.Equal((true, 2), ProjectIndentation.Guess(Path.Combine(_root, "plain", "new.py")));
        Assert.Null(ProjectIndentation.Guess(Path.Combine(_root, "plain", "new.rs")));
    }
}
