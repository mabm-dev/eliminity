using System.IO;

namespace Eliminity.Models;

public sealed class ScanIndex
{
    private readonly Dictionary<string, Folder> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Folder> _discovered = [];
    public const int MaximumRows = 2000;
    private const int MaxFoldersInReport = 5_000_000;
    private const int MaxFilesPerFolderInReport = 5_000_000;
    private const int MaxTotalFilesInReport = 25_000_000;

    public ScanIndex(string root)
    {
        Root = root;
        AddFolder(root, null);
    }

    public string Root { get; }

    public void AddFolder(string path, string? parent)
    {
        var folder = new Folder(path, _discovered.Count);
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

    internal bool ContainsFolder(string path) => _folders.ContainsKey(path);

    internal AnalysisItem? FindFile(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent || !_folders.TryGetValue(parent, out var folder))
            return null;
        var name = Path.GetFileName(path);
        foreach (var file in folder.Files)
            if (file.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return new AnalysisItem(path, file.Size, file.Modified, "Duplicado confirmado", path);
        return null;
    }

    internal IEnumerable<string> FolderPaths => _folders.Keys;

    internal long? GetFolderSize(string path) => _folders.TryGetValue(path, out var folder) ? folder.Size : null;

    internal long? GetDirectFolderSize(string path)
    {
        if (!_folders.TryGetValue(path, out var folder))
            return null;
        long total = 0;
        foreach (var file in folder.Files)
            total += file.Size;
        return total;
    }

    internal Dictionary<long, List<string>> CollectDuplicateCandidates(string subtreePath, long minimumDuplicateBytes)
    {
        var candidates = new Dictionary<long, List<string>>();
        foreach (var folderPath in GetSubtreePaths(subtreePath))
        {
            foreach (var file in GetDirectFiles(folderPath))
            {
                if (file.Size < minimumDuplicateBytes)
                    continue;
                if (!candidates.TryGetValue(file.Size, out var list))
                    candidates[file.Size] = list = [];
                list.Add(Path.Combine(folderPath, file.Name));
            }
        }
        return candidates;
    }

    internal IEnumerable<string> GetSubtreePaths(string path)
    {
        if (!_folders.TryGetValue(path, out var root))
            yield break;
        var pending = new Stack<Folder>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            yield return folder.Path;
            foreach (var child in folder.Children)
                pending.Push(child);
        }
    }

    internal IEnumerable<FileEntry> GetDirectFiles(string path) =>
        _folders.TryGetValue(path, out var folder) ? folder.Files : [];

    internal void WriteTo(BinaryWriter writer)
    {
        writer.Write(Root);
        writer.Write(_discovered.Count);
        foreach (var folder in _discovered)
        {
            if (folder.Parent is { } parent)
            {
                writer.Write(parent.Id);
                writer.Write(Path.GetFileName(folder.Path));
            }
            writer.Write(folder.Files.Count);
            foreach (var file in folder.Files)
            {
                writer.Write(file.Name);
                writer.Write(file.Size);
                writer.Write(file.Modified.ToBinary());
            }
        }
    }

    internal static ScanIndex ReadFrom(BinaryReader reader)
    {
        var root = reader.ReadString();
        if (!Path.IsPathFullyQualified(root) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) != root)
            throw new InvalidDataException("La ruta raíz del informe no es válida.");

        var index = new ScanIndex(root);
        var folders = reader.ReadInt32();
        if (folders < 1 || folders > MaxFoldersInReport)
            throw new InvalidDataException("El número de carpetas del informe no es válido.");

        long totalFiles = 0;
        for (var i = 0; i < folders; i++)
        {
            var path = root;
            if (i != 0)
            {
                var parentId = reader.ReadInt32();
                if (parentId < 0 || parentId >= i)
                    throw new InvalidDataException("La jerarquía de carpetas del informe no es válida.");
                var parent = index._discovered[parentId].Path;
                path = Path.Combine(parent, ReadName(reader));
                if (index.ContainsFolder(path))
                    throw new InvalidDataException("El informe contiene una carpeta repetida.");
                index.AddFolder(path, parent);
            }

            var files = reader.ReadInt32();
            if (files < 0 || files > MaxFilesPerFolderInReport || (totalFiles += files) > MaxTotalFilesInReport)
                throw new InvalidDataException("El número de archivos del informe no es válido.");
            for (var j = 0; j < files; j++)
            {
                var name = ReadName(reader);
                var size = reader.ReadInt64();
                if (size < 0)
                    throw new InvalidDataException("El informe contiene un tamaño de archivo no válido.");
                index.AddFile(path, name, size, DateTime.FromBinary(reader.ReadInt64()));
            }
        }
        index.Complete();
        return index;
    }

    private static string ReadName(BinaryReader reader)
    {
        var name = reader.ReadString();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("El informe contiene un nombre de archivo o carpeta no válido.");
        return name;
    }

    public FileSearchResult Search(string path, string extension, double minimumMiB,
        DateTime? modifiedBefore, CancellationToken cancellationToken, string nameContains = "")
    {
        var largest = new PriorityQueue<(Folder Folder, FileEntry File), long>();
        var pending = new Stack<Folder>();
        if (!_folders.TryGetValue(path, out var startFolder))
            return new FileSearchResult(0, []);
        pending.Push(startFolder);
        var matches = 0;
        var minimumBytes = minimumMiB * 1024 * 1024;
        var filterName = nameContains.Trim();
        while (pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var child in folder.Children)
                pending.Push(child);
            foreach (var file in folder.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.Size < minimumBytes || modifiedBefore is { } cutoff && file.Modified >= cutoff ||
                    extension.Length > 0 && !Path.GetExtension(file.Name.AsSpan()).Equals(extension.AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                    filterName.Length > 0 && !file.Name.Contains(filterName, StringComparison.OrdinalIgnoreCase))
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

    private sealed class Folder(string path, int id)
    {
        public int Id { get; } = id;
        public string Path { get; } = path;
        public Folder? Parent { get; set; }
        public List<Folder> Children { get; } = [];
        public List<FileEntry> Files { get; } = [];
        public long Size { get; set; }
    }

    internal readonly record struct FileEntry(string Name, long Size, DateTime Modified);
}

public sealed record FileSearchResult(int Matches, IReadOnlyList<AnalysisItem> Files);
