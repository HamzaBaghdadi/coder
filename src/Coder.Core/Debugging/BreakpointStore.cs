using System.Text.Json;
using System.Text.Json.Nodes;
using Coder.Core.Lsp;
using Coder.Core.Text;

namespace Coder.Core.Debugging;

/// <summary>
/// The user's breakpoints for the open folder, by file. Saved in one file for every folder (<c>breakpoints.json</c>
/// next to Coder's settings), so they come back when the folder is opened again. Lines follow edits: a breakpoint
/// moves down when lines are added above it, and goes away when its line is deleted.
/// </summary>
public sealed class BreakpointStore
{
    private string? _file;
    private readonly Dictionary<string, List<SourceBreakpoint>> _byFile = new(DocumentUri.PathComparer);
    private string? _root;

    /// <param name="file">Where they are saved; null keeps them in memory (tests).</param>
    public BreakpointStore(string? file) => _file = file;

    /// <summary>Saves to this file from now on (Coder's data folder), and reloads the open folder's breakpoints from it.</summary>
    public void UseFile(string file)
    {
        _file = file;
        Load(_root);
    }

    /// <summary>A file's breakpoints changed (the path).</summary>
    public event EventHandler<string>? Changed;

    public IReadOnlyDictionary<string, IReadOnlyList<SourceBreakpoint>> All =>
        _byFile.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => (IReadOnlyList<SourceBreakpoint>)p.Value.ToList(), DocumentUri.PathComparer);

    public IReadOnlyList<SourceBreakpoint> For(string path) => _byFile.TryGetValue(path, out var list) ? list : [];

    public SourceBreakpoint? At(string path, int line) => For(path).FirstOrDefault(b => b.Line == line);

    /// <summary>Switches to a folder's breakpoints (saved from last time).</summary>
    public void Load(string? root)
    {
        var changed = _byFile.Keys.ToList();
        _byFile.Clear();
        _root = root is null ? null : Path.GetFullPath(root);
        if (_root is not null && Read()?[Key(_root)] is JsonArray saved)
        {
            foreach (var item in saved.OfType<JsonObject>())
            {
                if (item["path"]?.GetValue<string>() is { } relative && item["line"]?.GetValue<int>() is { } line && line >= 0)
                {
                    var path = Path.GetFullPath(Path.Combine(_root, relative));
                    List(path).Add(new SourceBreakpoint(path, line, item["condition"]?.GetValue<string>(), item["enabled"]?.GetValue<bool>() ?? true));
                }
            }
        }

        foreach (var path in changed.Concat(_byFile.Keys).Distinct(DocumentUri.PathComparer))
        {
            Changed?.Invoke(this, path);
        }
    }

    /// <summary>Adds a breakpoint on the line, or removes the one there (F9, a click in the gutter).</summary>
    public void Toggle(string path, int line)
    {
        var list = List(path);
        if (list.RemoveAll(b => b.Line == line) == 0)
        {
            list.Add(new SourceBreakpoint(path, line));
        }

        Commit(path);
    }

    /// <summary>Adds or replaces the breakpoint on a line.</summary>
    public void Set(SourceBreakpoint breakpoint)
    {
        var list = List(breakpoint.Path);
        list.RemoveAll(b => b.Line == breakpoint.Line);
        list.Add(breakpoint);
        Commit(breakpoint.Path);
    }

    public void Remove(string path, int line)
    {
        if (List(path).RemoveAll(b => b.Line == line) > 0)
        {
            Commit(path);
        }
    }

    public void RemoveAll()
    {
        var paths = _byFile.Keys.ToList();
        _byFile.Clear();
        Save();
        foreach (var path in paths)
        {
            Changed?.Invoke(this, path);
        }
    }

    public void EnableAll(bool enabled)
    {
        foreach (var (path, list) in _byFile.ToList())
        {
            for (var i = 0; i < list.Count; i++)
            {
                list[i] = list[i] with { Enabled = enabled };
            }

            Changed?.Invoke(this, path);
        }

        Save();
    }

    /// <summary>Moves a file's breakpoints with an edit that added or removed lines; one whose line was deleted goes.</summary>
    public void Shift(string path, TextChange change)
    {
        if (!change.ChangesLineCount || !_byFile.TryGetValue(path, out var list) || list.Count == 0)
        {
            return;
        }

        var delta = change.InsertedLineBreaks - change.RemovedLineBreaks;
        var firstAffected = change.StartLine + 1; // the change's own line keeps its breakpoint (typing at the end of it)
        var lastRemoved = change.StartLine + change.RemovedLineBreaks;
        var moved = false;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var line = list[i].Line;
            if (line < firstAffected)
            {
                continue;
            }

            if (line <= lastRemoved)
            {
                list.RemoveAt(i); // its line was deleted
            }
            else
            {
                list[i] = list[i] with { Line = line + delta };
            }

            moved = true;
        }

        if (moved)
        {
            Commit(path);
        }
    }

    private List<SourceBreakpoint> List(string path)
    {
        if (!_byFile.TryGetValue(path, out var list))
        {
            _byFile[path] = list = [];
        }

        return list;
    }

    private void Commit(string path)
    {
        if (_byFile.TryGetValue(path, out var list))
        {
            list.Sort((a, b) => a.Line.CompareTo(b.Line));
        }

        Save();
        Changed?.Invoke(this, path);
    }

    private void Save()
    {
        if (_file is null || _root is null)
        {
            return;
        }

        try
        {
            var all = Read() ?? [];
            var items = new JsonArray();
            foreach (var breakpoint in _byFile.Values.SelectMany(l => l))
            {
                var item = new JsonObject { ["path"] = Path.GetRelativePath(_root, breakpoint.Path), ["line"] = breakpoint.Line };
                if (breakpoint.Condition is { Length: > 0 } condition)
                {
                    item["condition"] = condition;
                }

                if (!breakpoint.Enabled)
                {
                    item["enabled"] = false;
                }

                items.Add((JsonNode)item);
            }

            if (items.Count == 0)
            {
                all.Remove(Key(_root));
            }
            else
            {
                all[Key(_root)] = items;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // breakpoints still work this session; they just won't come back next time
        }
    }

    private JsonObject? Read()
    {
        try
        {
            return _file is not null && File.Exists(_file) && JsonNode.Parse(File.ReadAllText(_file)) is JsonObject json ? json : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Key(string root) => OperatingSystem.IsWindows() ? root.ToLowerInvariant() : root;
}
