using System.IO;

namespace Eliminity.Models;

public sealed class ScanIndex
{
    private readonly Dictionary<string, Folder> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Folder> _discovered = [];
    public const int MaximumRows = 2000;

    public ScanIndex(string root)
    {
        Root = root;
        AddFolder(root, null);
    }

    public string Root { get; }

    public void AddFolder(string path, string? parent)
    {
        var folder = new Folder(path);
        if (!_folders.TryAdd(path, folder))
            return;
        _discovered.Add(folder);
        if (parent is not null)
        {
            folder.Parent = _folders[parent];
            folder.Parent.Children.Add(folder);
        }
    }

    public void AddFile(string folder, string name, long size, DateTime modified)
    {
        var entry = _folders[folder];
        entry.Files.Add(new FileEntry(name, size, modified));
        entry.Size += size;
    }

    // Folders are added before their descendants. Aggregate once, also on cancellation.
    public void Complete()
    {
        for (var i = _discovered.Count - 1; i > 0; i--)
        {
            var folder = _discovered[i];
            folder.Parent!.Size += folder.Size;
        }
    }

    public IEnumerable<FolderUsage> GetChildren(string path) => _folders[path].Children
        .OrderByDescending(folder => folder.Size)
        .ThenBy(folder => folder.Path, StringComparer.OrdinalIgnoreCase)
        .Select(folder => new FolderUsage(folder.Path, folder.Size));

    public FileSearchResult Search(string path, string extension, double minimumMiB,
        DateTime? modifiedBefore, CancellationToken cancellationToken)
    {
        var largest = new PriorityQueue<(Folder Folder, FileEntry File), long>();
        var pending = new Stack<Folder>();
        pending.Push(_folders[path]);
        var matches = 0;
        var minimumBytes = minimumMiB * 1024 * 1024;
        while (pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var child in folder.Children)
                pending.Push(child);
            foreach (var file in folder.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.Size < minimumBytes || modifiedBefore is { } cutoff && file.Modified >= cutoff ||
                    extension.Length > 0 && !Path.GetExtension(file.Name.AsSpan()).Equals(extension.AsSpan(), StringComparison.OrdinalIgnoreCase))
                    continue;
                matches++;
                if (largest.Count < MaximumRows)
                    largest.Enqueue((folder, file), file.Size);
                else
                    largest.EnqueueDequeue((folder, file), file.Size);
            }
        }

        var rows = largest.UnorderedItems.OrderByDescending(entry => entry.Priority)
            .Select(entry => new AnalysisItem(Path.Combine(entry.Element.Folder.Path, entry.Element.File.Name),
                entry.Priority, entry.Element.File.Modified, "Archivo")).ToArray();
        return new FileSearchResult(matches, rows);
    }

    private sealed class Folder(string path)
    {
        public string Path { get; } = path;
        public Folder? Parent { get; set; }
        public List<Folder> Children { get; } = [];
        public List<FileEntry> Files { get; } = [];
        public long Size { get; set; }
    }

    private readonly record struct FileEntry(string Name, long Size, DateTime Modified);
}

public sealed record FileSearchResult(int Matches, IReadOnlyList<AnalysisItem> Files);
