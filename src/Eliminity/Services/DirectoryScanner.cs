using System.IO;
using System.Security.Cryptography;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class DirectoryScanner
{
    private const long LargeFileThreshold = 500L * 1024 * 1024;
    private static readonly DateTime OldFileThreshold = DateTime.Now.AddYears(-2);

    public async Task<ScanSummary> ScanAsync(
        string root,
        bool inspectDuplicates,
        IProgress<ScanProgress>? progress,
        Action<AnalysisItem> onFinding,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var candidatesBySize = new Dictionary<long, List<string>>();
        var visited = 0;
        var skipped = 0;
        var findings = 0;
        long bytesVisited = 0;
        var usageByTopFolder = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            try
            {
                var info = new DirectoryInfo(directory);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                foreach (var child in Directory.EnumerateDirectories(directory))
                    pending.Push(child);

                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    visited++;
                    try
                    {
                        var file = new FileInfo(path);
                        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;

                        bytesVisited += file.Length;
                        var bucket = GetTopFolder(root, path);
                        usageByTopFolder[bucket] = usageByTopFolder.GetValueOrDefault(bucket) + file.Length;

                        if (file.Length >= LargeFileThreshold)
                        {
                            onFinding(new AnalysisItem(path, file.Length, file.LastWriteTime, "Archivo grande"));
                            findings++;
                        }
                        else if (file.LastWriteTime < OldFileThreshold)
                        {
                            onFinding(new AnalysisItem(path, file.Length, file.LastWriteTime, "Archivo antiguo"));
                            findings++;
                        }

                        if (inspectDuplicates && file.Length > 0)
                        {
                            if (!candidatesBySize.TryGetValue(file.Length, out var files))
                                candidatesBySize[file.Length] = files = [];
                            files.Add(path);
                        }
                    }
                    catch (Exception exception) when (IsRecoverableFileSystemError(exception)) { skipped++; }

                    if (visited % 100 == 0)
                        progress?.Report(new ScanProgress(visited, findings, skipped, path));
                }
            }
            catch (Exception exception) when (IsRecoverableFileSystemError(exception)) { skipped++; }
        }

        if (inspectDuplicates)
            findings += await FindDuplicatesAsync(candidatesBySize, onFinding, cancellationToken);

        progress?.Report(new ScanProgress(visited, findings, skipped, root));
        var topFolders = usageByTopFolder.OrderByDescending(entry => entry.Value).Take(5).Select(entry => new FolderUsage(entry.Key, entry.Value)).ToList();
        return new ScanSummary(visited, findings, skipped, bytesVisited, topFolders);
    }

    private static async Task<int> FindDuplicatesAsync(
        Dictionary<long, List<string>> candidatesBySize,
        Action<AnalysisItem> onFinding,
        CancellationToken cancellationToken)
    {
        var duplicates = 0;
        foreach (var group in candidatesBySize.Where(pair => pair.Value.Count > 1))
        {
            var byHash = new Dictionary<string, string>();
            foreach (var path in group.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var hash = await HashFileAsync(path, cancellationToken);
                    if (byHash.TryGetValue(hash, out var original))
                    {
                        var file = new FileInfo(path);
                        onFinding(new AnalysisItem(path, file.Length, file.LastWriteTime, "Duplicado confirmado", original));
                        duplicates++;
                    }
                    else
                    {
                        byHash[hash] = path;
                    }
                }
                catch (Exception exception) when (IsRecoverableFileSystemError(exception)) { }
            }
        }
        return duplicates;
    }

    private static string GetTopFolder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var firstPart = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(firstPart) ? root : Path.Combine(root, firstPart);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1024 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            hash.AppendData(buffer, 0, read);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsRecoverableFileSystemError(Exception exception) => exception is
        UnauthorizedAccessException or
        IOException or
        System.Security.SecurityException or
        ArgumentException or
        NotSupportedException;
}

public sealed record ScanSummary(int FilesVisited, int Findings, int Skipped, long BytesVisited, IReadOnlyList<FolderUsage> TopFolders);
