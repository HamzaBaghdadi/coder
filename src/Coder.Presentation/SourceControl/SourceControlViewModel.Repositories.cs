using System.Collections.ObjectModel;
using Coder.Core.Git;
using Coder.Presentation.Mvvm;

namespace Coder.Presentation.SourceControl;

/// <summary>A repository in the open folder, for the Repositories strip: its branch and how much it has to commit and sync.</summary>
public sealed class RepositoryItem(GitRepository repository) : ObservableObject
{
    private string _branch = string.Empty;
    private int _changes;
    private int _ahead;
    private int _behind;
    private bool _isSelected;

    public GitRepository Repository { get; } = repository;

    public string Name { get; } = Path.GetFileName(repository.Root) is { Length: > 0 } name ? name : repository.Root;

    public string Root => Repository.Root;

    public string Branch
    {
        get => _branch;
        set => SetProperty(ref _branch, value);
    }

    public int Changes
    {
        get => _changes;
        set => SetProperty(ref _changes, value);
    }

    public int Ahead
    {
        get => _ahead;
        set => SetProperty(ref _ahead, value);
    }

    public int Behind
    {
        get => _behind;
        set => SetProperty(ref _behind, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public void Show(GitStatus status)
    {
        Branch = status.Branch ?? "detached";
        Changes = status.ChangeCount;
        Ahead = status.Ahead;
        Behind = status.Behind;
    }
}

/// <summary>
/// A folder holding several repositories (side by side, or nested): each is listed with its branch and
/// counts, one is worked on at a time (its changes, commit box, history and sync), and opening a file of
/// another repository switches to it. The gutter's change bars and blame always use the file's own repository.
/// </summary>
public sealed partial class SourceControlViewModel
{
    /// <summary>How deep under the open folder repositories are looked for.</summary>
    private const int ScanDepth = 3;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", "packages", "vendor", ".venv", "venv", "__pycache__",
    };

    private int _scan;

    /// <summary>Every repository in the open folder; shown when there is more than one.</summary>
    public ObservableCollection<RepositoryItem> Repositories { get; } = [];

    public bool HasSeveralRepositories => Repositories.Count > 1;

    /// <summary>The repository worked on now.</summary>
    public RepositoryItem? SelectedRepository => Repositories.FirstOrDefault(r => r.IsSelected);

    /// <summary>The repository a file belongs to: the deepest one whose folder holds it, else the selected one.</summary>
    public GitRepository? RepositoryFor(string path)
    {
        var best = Repositories
            .Where(r => IsInside(r.Root, path))
            .MaxBy(r => r.Root.Length);
        return best?.Repository ?? (_repository is { } current && IsInside(current.Root, path) ? current : null);
    }

    /// <summary>Works on another repository of the folder.</summary>
    public void SelectRepository(RepositoryItem item)
    {
        if (item.IsSelected && ReferenceEquals(_repository, item.Repository))
        {
            return;
        }

        foreach (var repository in Repositories)
        {
            repository.IsSelected = ReferenceEquals(repository, item);
        }

        CommitMessage = string.Empty;
        UseRepository(item.Repository);
        OnPropertyChanged(nameof(SelectedRepository));
    }

    /// <summary>
    /// The repositories of a folder: the one it is in (if any), and those inside it, up to
    /// <see cref="ScanDepth"/> levels down (dependency and build folders skipped).
    /// </summary>
    internal static List<GitRepository> Discover(string folder)
    {
        var found = new List<GitRepository>();
        if (GitRepository.Open(folder) is { } enclosing)
        {
            found.Add(enclosing);
        }

        void Scan(string directory, int depth)
        {
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.') || SkippedFolders.Contains(name))
                {
                    continue;
                }

                if (Directory.Exists(Path.Combine(child, ".git")) || File.Exists(Path.Combine(child, ".git")))
                {
                    found.Add(GitRepository.AtRoot(child));
                }

                if (depth < ScanDepth)
                {
                    Scan(child, depth + 1);
                }
            }
        }

        Scan(folder, 1);
        return found
            .DistinctBy(r => r.Root, StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r.Root.Length) // the enclosing one first, then nested ones by path
            .ThenBy(r => r.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Finds the folder's repositories in the background, lists them, and picks one to work on.</summary>
    private async Task ScanRepositoriesAsync(string folder)
    {
        var scan = ++_scan;
        var repositories = await Task.Run(() => Discover(folder));
        if (scan != _scan)
        {
            return; // another folder was opened meanwhile
        }

        // The folder's own repository is listed (and used) already: add the ones inside it, in order.
        foreach (var repository in repositories.Where(r => !Repositories.Any(listed => string.Equals(listed.Root, r.Root, StringComparison.OrdinalIgnoreCase))))
        {
            Repositories.Add(new RepositoryItem(repository));
        }

        OnPropertyChanged(nameof(HasSeveralRepositories));
        if (Repositories.Count > 0 && SelectedRepository is null)
        {
            // Not in a repository itself: the active file's repository, else the first.
            var start = (_editors.ActiveTab?.FilePath is { } file ? Repositories.Where(r => IsInside(r.Root, file)).MaxBy(r => r.Root.Length) : null)
                        ?? Repositories[0];
            start.IsSelected = true;
            UseRepository(start.Repository);
            OnPropertyChanged(nameof(SelectedRepository));
        }

        await RefreshSummariesAsync();
    }

    /// <summary>The branch and counts of the repositories not worked on (the selected one's come with its refresh).</summary>
    private async Task RefreshSummariesAsync()
    {
        foreach (var item in Repositories.Where(r => !r.IsSelected).ToList())
        {
            try
            {
                item.Show(await item.Repository.StatusAsync());
            }
            catch (GitException)
            {
                // a repository git can't read now (mid-rebase lock): keep what it showed
            }
        }
    }

    /// <summary>Opening a file of another repository switches to it, unless a commit message is being written.</summary>
    private void FollowActiveFile()
    {
        if (Repositories.Count < 2 || CommitMessage.Length > 0 || _editors.ActiveTab?.FilePath is not { } file)
        {
            return;
        }

        if (Repositories.Where(r => IsInside(r.Root, file)).MaxBy(r => r.Root.Length) is { IsSelected: false } owner)
        {
            SelectRepository(owner);
        }
    }

    private static bool IsInside(string root, string path)
    {
        var folder = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }
}
