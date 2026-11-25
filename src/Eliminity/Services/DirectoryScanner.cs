using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class DirectoryScanner
{
    private const long LargeFileThreshold = 500L * 1024 * 1024;
    public const int DefaultDuplicateMiB = 100;
    private static readonly DateTime OldFileThreshold = DateTime.Now.AddYears(-2);

    public async Task ScanAsync(
        string root,
        bool inspectDuplicates,
        IProgress<ScanProgress>? progress,
        Action<AnalysisItem> onFinding,
        CancellationToken cancellationToken,
        ScanIndex? index = null,
        long minimumDuplicateBytes = DefaultDuplicateMiB * 1024L * 1024,
        Action<ScanIssue>? onIssue = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (inspectDuplicates && IsAtDriveRoot(root))
            throw new ArgumentException("Elige una subcarpeta para buscar duplicados.");

        var pending = new Stack<(string Path, string Bucket)>();
        pending.Push((root, root));
        var candidatesBySize = new Dictionary<long, List<string>>();
        var visited = 0;
        var skipped = 0;
        var findings = 0;
        long bytesVisited = 0;
        var usageByTopFolder = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var lastUpdate = Stopwatch.StartNew();
        string? activeDirectory = null;
        var checkingDuplicates = false;

        void Skip(string path, ScanIssueKind kind, bool includesSubfolders = false, bool duplicateCheck = false)
        {
            skipped++;
            onIssue?.Invoke(new ScanIssue(path, kind, includesSubfolders, duplicateCheck));
        }

        ScanProgress Snapshot(string path, bool checkingDuplicates) => new(
            visited, findings, skipped, bytesVisited, path, checkingDuplicates,
            usageByTopFolder.Where(entry => entry.Key != root).OrderByDescending(entry => entry.Value).Take(5)
                .Select(entry => new FolderUsage(entry.Key, entry.Value)).ToArray());

        void Report(string path, bool checkingDuplicates = false, bool force = false)
        {
            if (!force && lastUpdate.ElapsedMilliseconds < 250)
                return;
            progress?.Report(Snapshot(path, checkingDuplicates));
            lastUpdate.Restart();
        }

        try
        {
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (directory, bucket) = pending.Pop();
                activeDirectory = directory;
                try
                {
                    var info = new DirectoryInfo(directory);
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    {
                        Skip(directory, ScanIssueKind.LinkSkipped, includesSubfolders: true);
                        activeDirectory = null;
                        continue;
                    }
                    if (directory != root)
                        index?.AddFolder(directory, Path.GetDirectoryName(directory));

                    string? usersFolder = null;
                    foreach (var child in info.EnumerateDirectories())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Report(directory);
                        if (directory == root && child.Name.Equals("Users", StringComparison.OrdinalIgnoreCase))
                            usersFolder = child.FullName;
                        else
                            pending.Push((child.FullName, directory == root ? child.FullName : bucket));
                    }
                    if (usersFolder is not null)
                        pending.Push((usersFolder, usersFolder));

                    foreach (var file in info.EnumerateFiles())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Report(directory);
                        try
                        {
                            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                Skip(file.FullName, ScanIssueKind.LinkSkipped);
                                continue;
                            }

                            var path = file.FullName;
                            var size = file.Length;
                            var modified = file.LastWriteTime;
                            index?.AddFile(directory, file.Name, size, modified);
                            visited++;
                            bytesVisited += size;
                            usageByTopFolder[bucket] = usageByTopFolder.GetValueOrDefault(bucket) + size;

                            if (size >= LargeFileThreshold)
                            {
                                onFinding(new AnalysisItem(path, size, modified, "Archivo grande"));
                                findings++;
                            }
                            else if (modified < OldFileThreshold)
                            {
                                onFinding(new AnalysisItem(path, size, modified, "Archivo antiguo"));
                                findings++;
                            }

                            if (inspectDuplicates && size >= minimumDuplicateBytes)
                            {
                                if (!candidatesBySize.TryGetValue(size, out var files))
                                    candidatesBySize[size] = files = [];
                                files.Add(path);
                            }
                        }
                        catch (Exception exception) when (IsRecoverableFileSystemError(exception))
                        {
                            Skip(file.FullName, Classify(exception));
                        }

                    }
                }
                catch (Exception exception) when (IsRecoverableFileSystemError(exception))
                {
                    Skip(directory, Classify(exception), includesSubfolders: true);
                }
                activeDirectory = null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (inspectDuplicates)
            {
                checkingDuplicates = true;
                Report(root, checkingDuplicates: true, force: true);
                await FindDuplicatesAsync(candidatesBySize, item =>
                {
                    onFinding(item);
                    findings++;
                }, path => Report(path, checkingDuplicates: true),
                    (path, kind) => Skip(path, kind, duplicateCheck: true), cancellationToken);
                checkingDuplicates = false;
            }
        }
        catch
        {
            if (activeDirectory is not null)
                onIssue?.Invoke(new ScanIssue(activeDirectory, ScanIssueKind.Pending, true));
            foreach (var (path, _) in pending)
                onIssue?.Invoke(new ScanIssue(path, ScanIssueKind.Pending, true));
            if (checkingDuplicates || inspectDuplicates && cancellationToken.IsCancellationRequested)
                onIssue?.Invoke(new ScanIssue(root, ScanIssueKind.Pending, true, DuplicateCheck: true));
            throw;
        }
        finally
        {
            index?.Complete();
            Report(root, force: true);
        }
    }

    private static async Task FindDuplicatesAsync(
        Dictionary<long, List<string>> candidatesBySize,
        Action<AnalysisItem> onFinding,
        Action<string> report,
        Action<string, ScanIssueKind> onSkipped,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[1024 * 1024];
        foreach (var group in candidatesBySize.Where(pair => pair.Value.Count > 1))
        {
            var byHash = new Dictionary<string, (AnalysisItem First, bool Emitted)>();
            foreach (var path in group.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                report(path);
                try
                {
                    var file = new FileInfo(path);
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    {
                        onSkipped(path, ScanIssueKind.LinkSkipped);
                        continue;
                    }
                    if (file.Length != group.Key)
                    {
                        onSkipped(path, ScanIssueKind.Changed);
                        continue;
                    }
                    var modified = file.LastWriteTime;
                    var (hash, identity) = await HashFileAsync(path, buffer, report, cancellationToken);
                    file.Refresh();
                    if (file.Length != group.Key || file.LastWriteTime != modified)
                    {
                        onSkipped(path, ScanIssueKind.Changed);
                        continue;
                    }
                    if (byHash.TryGetValue(hash, out var original))
                    {
                        if (!original.Emitted)
                        {
                            onFinding(original.First);
                            byHash[hash] = (original.First, true);
                        }
                        onFinding(new AnalysisItem(path, group.Key, modified, "Duplicado confirmado", original.First.Path)
                        {
                            PhysicalFile = identity
                        });
                    }
                    else
                    {
                        byHash[hash] = (new AnalysisItem(path, group.Key, modified, "Duplicado confirmado", path)
                        {
                            PhysicalFile = identity
                        }, false);
                    }
                }
                catch (Exception exception) when (IsRecoverableFileSystemError(exception))
                {
                    onSkipped(path, Classify(exception));
                }
            }
        }
    }

    public static bool IsAtDriveRoot(string fullPath) => string.Equals(
        Path.TrimEndingDirectorySeparator(fullPath), Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase);

    private static async Task<(string Hash, PhysicalFile? Identity)> HashFileAsync(
        string path, byte[] buffer, Action<string> report, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            report(path);
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), WindowsFileIdentity.Read(stream.SafeFileHandle));
    }

    private static bool IsRecoverableFileSystemError(Exception exception) => exception is
        UnauthorizedAccessException or
        IOException or
        System.Security.SecurityException or
        ArgumentException or
        NotSupportedException;

    private static ScanIssueKind Classify(Exception exception) =>
        exception is UnauthorizedAccessException or System.Security.SecurityException
            ? ScanIssueKind.AccessDenied
            : ScanIssueKind.ReadError;
}

