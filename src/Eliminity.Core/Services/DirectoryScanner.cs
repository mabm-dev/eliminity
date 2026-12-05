using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class DirectoryScanner
{
    private const long LargeFileThreshold = 500L * 1024 * 1024;
    public const long DefaultOldFileMinimumBytes = 10L * 1024 * 1024;
    public const int DefaultDuplicateMiB = 100;
    private const int QuickHashSampleBytes = 16 * 1024;
    private const FileAttributes CloudPlaceholderAttributes =
        FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;

    internal static bool IsCloudOnlyPlaceholder(FileAttributes attributes) =>
        (attributes & CloudPlaceholderAttributes) != 0;

    public async Task<ScanProgress> ScanAsync(
        string root,
        bool inspectDuplicates,
        IProgress<ScanProgress>? progress,
        Action<AnalysisItem> onFinding,
        CancellationToken cancellationToken,
        ScanIndex? index = null,
        long minimumDuplicateBytes = DefaultDuplicateMiB * 1024L * 1024,
        Action<ScanIssue>? onIssue = null,
        Action<ScanProgress>? onFinalProgress = null,
        long oldFileMinimumBytes = DefaultOldFileMinimumBytes)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (inspectDuplicates && IsAtDriveRoot(root))
            throw new ArgumentException("Elige una subcarpeta para buscar duplicados.");

        var oldFileThreshold = DateTime.Now.AddYears(-2);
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
        var duplicatesCompleted = !inspectDuplicates;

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
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    {
                        Skip(directory, ScanIssueKind.LinkSkipped, includesSubfolders: true);
                        activeDirectory = null;
                        continue;
                    }
                    if (directory != root)
                        index?.AddFolder(directory, Path.GetDirectoryName(directory));

                    var info = new DirectoryInfo(directory);
                    string? usersFolder = null;
                    foreach (var child in info.EnumerateDirectories())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Report(directory);
                        if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            Skip(child.FullName, ScanIssueKind.LinkSkipped, includesSubfolders: true);
                            continue;
                        }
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
                            if (IsCloudOnlyPlaceholder(file.Attributes))
                            {
                                Skip(file.FullName, ScanIssueKind.CloudOnly);
                                continue;
                            }

                            var path = file.FullName;
                            var size = file.Length;
                            var modified = file.LastWriteTime;
                            index?.AddFile(directory, file.Name, size, modified);
                            visited++;
                            bytesVisited += size;
                            usageByTopFolder[bucket] = usageByTopFolder.GetValueOrDefault(bucket) + size;

                            var isLarge = size >= LargeFileThreshold;
                            var isOld = modified < oldFileThreshold && size >= oldFileMinimumBytes;
                            if (isLarge && isOld)
                            {
                                onFinding(new AnalysisItem(path, size, modified, "Archivo grande y antiguo"));
                                findings++;
                            }
                            else if (isLarge)
                            {
                                onFinding(new AnalysisItem(path, size, modified, "Archivo grande"));
                                findings++;
                            }
                            else if (isOld)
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
                Report(root, checkingDuplicates: true, force: true);
                await FindDuplicatesAsync(candidatesBySize, item =>
                {
                    onFinding(item);
                    findings++;
                }, path => Report(path, checkingDuplicates: true),
                    (path, kind) => Skip(path, kind, duplicateCheck: true), cancellationToken);
                duplicatesCompleted = true;
            }

            return Snapshot(root, checkingDuplicates: false);
        }
        catch
        {
            if (activeDirectory is not null)
                onIssue?.Invoke(new ScanIssue(activeDirectory, ScanIssueKind.Pending, true));
            foreach (var (path, _) in pending)
                onIssue?.Invoke(new ScanIssue(path, ScanIssueKind.Pending, true));
            if (inspectDuplicates && !duplicatesCompleted)
                onIssue?.Invoke(new ScanIssue(root, ScanIssueKind.Pending, true, DuplicateCheck: true));
            throw;
        }
        finally
        {
            index?.Complete();
            var finalSnapshot = Snapshot(root, checkingDuplicates: false);
            onFinalProgress?.Invoke(finalSnapshot);
            progress?.Report(finalSnapshot);
        }
    }

    public async Task<int> FindDuplicatesFromIndexAsync(
        ScanIndex index,
        string subtreePath,
        long minimumDuplicateBytes,
        IProgress<string>? progress,
        Action<AnalysisItem> onFinding,
        Action<ScanIssue>? onIssue,
        CancellationToken cancellationToken)
    {
        subtreePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(subtreePath));
        if (IsAtDriveRoot(subtreePath))
            throw new ArgumentException("Elige una subcarpeta para buscar duplicados.");
        if (!index.ContainsFolder(subtreePath))
            return 0;

        var candidates = index.CollectDuplicateCandidates(subtreePath, minimumDuplicateBytes);
        var lastUpdate = Stopwatch.StartNew();
        var found = 0;

        void ReportPath(string path)
        {
            if (lastUpdate.ElapsedMilliseconds < 200)
                return;
            progress?.Report(path);
            lastUpdate.Restart();
        }

        try
        {
            await FindDuplicatesAsync(
                candidates,
                item =>
                {
                    onFinding(item);
                    found++;
                },
                ReportPath,
                (path, kind) => onIssue?.Invoke(new ScanIssue(path, kind, false, DuplicateCheck: true)),
                cancellationToken);
            return found;
        }
        catch
        {
            onIssue?.Invoke(new ScanIssue(subtreePath, ScanIssueKind.Pending, true, DuplicateCheck: true));
            throw;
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
        var sampleBuffer = new byte[QuickHashSampleBytes];
        foreach (var group in candidatesBySize.Where(pair => pair.Value.Count > 1))
        {
            var expectedSize = group.Key;
            IEnumerable<List<string>> candidateBuckets;
            if (expectedSize > QuickHashSampleBytes * 2)
            {
                var byQuickHash = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var path in group.Value)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    report(path);
                    try
                    {
                        var file = new FileInfo(path);
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            onSkipped(path, ScanIssueKind.LinkSkipped);
                            continue;
                        }
                        if (IsCloudOnlyPlaceholder(attributes))
                        {
                            onSkipped(path, ScanIssueKind.CloudOnly);
                            continue;
                        }
                        if (file.Length != expectedSize)
                        {
                            onSkipped(path, ScanIssueKind.Changed);
                            continue;
                        }
                        var modified = file.LastWriteTime;
                        var quickHash = await ComputeQuickHashAsync(path, expectedSize, sampleBuffer, cancellationToken);
                        file.Refresh();
                        if (file.Length != expectedSize || file.LastWriteTime != modified)
                        {
                            onSkipped(path, ScanIssueKind.Changed);
                            continue;
                        }
                        if (!byQuickHash.TryGetValue(quickHash, out var list))
                            byQuickHash[quickHash] = list = [];
                        list.Add(path);
                    }
                    catch (Exception exception) when (IsRecoverableFileSystemError(exception))
                    {
                        onSkipped(path, Classify(exception));
                    }
                }
                candidateBuckets = byQuickHash.Values.Where(list => list.Count > 1);
            }
            else
            {
                candidateBuckets = [group.Value];
            }

            var byHash = new Dictionary<string, (AnalysisItem First, bool Emitted)>(StringComparer.Ordinal);
            var byPhysicalId = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var bucket in candidateBuckets)
            {
                foreach (var path in bucket)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    report(path);
                    try
                    {
                        var file = new FileInfo(path);
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            onSkipped(path, ScanIssueKind.LinkSkipped);
                            continue;
                        }
                        if (IsCloudOnlyPlaceholder(attributes))
                        {
                            onSkipped(path, ScanIssueKind.CloudOnly);
                            continue;
                        }
                        if (file.Length != expectedSize)
                        {
                            onSkipped(path, ScanIssueKind.Changed);
                            continue;
                        }
                        var modified = file.LastWriteTime;
                        var (hash, identity) = await HashFileAsync(path, buffer, byPhysicalId, report, cancellationToken);
                        file.Refresh();
                        if (file.Length != expectedSize || file.LastWriteTime != modified)
                        {
                            onSkipped(path, ScanIssueKind.Changed);
                            continue;
                        }
                        if (identity is { Id.Length: > 0 })
                            byPhysicalId.TryAdd(identity.Id, hash);

                        if (byHash.TryGetValue(hash, out var original))
                        {
                            if (!original.Emitted)
                            {
                                onFinding(original.First);
                                byHash[hash] = (original.First, true);
                            }
                            onFinding(new AnalysisItem(path, expectedSize, modified, "Duplicado confirmado", original.First.Path)
                            {
                                PhysicalFile = identity
                            });
                        }
                        else
                        {
                            byHash[hash] = (new AnalysisItem(path, expectedSize, modified, "Duplicado confirmado", path)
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
    }

    public static bool IsAtDriveRoot(string fullPath) => string.Equals(
        Path.TrimEndingDirectorySeparator(fullPath), Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ComputeQuickHashAsync(
        string path, long expectedSize, byte[] sampleBuffer, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var headRead = await ReadExactlyOrLessAsync(stream, sampleBuffer, cancellationToken);
        hash.AppendData(sampleBuffer, 0, headRead);

        var tailOffset = expectedSize - sampleBuffer.Length;
        if (tailOffset > headRead)
        {
            stream.Seek(tailOffset, SeekOrigin.Begin);
            var tailRead = await ReadExactlyOrLessAsync(stream, sampleBuffer, cancellationToken);
            hash.AppendData(sampleBuffer, 0, tailRead);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<int> ReadExactlyOrLessAsync(
        FileStream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static async Task<(string Hash, PhysicalFile? Identity)> HashFileAsync(
        string path,
        byte[] buffer,
        Dictionary<string, string> byPhysicalId,
        Action<string> report,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var identity = WindowsFileIdentity.Read(stream.SafeFileHandle);
        if (identity is { Id.Length: > 0 } && byPhysicalId.TryGetValue(identity.Id, out var cachedHash))
            return (cachedHash, identity);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            report(path);
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), identity);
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
