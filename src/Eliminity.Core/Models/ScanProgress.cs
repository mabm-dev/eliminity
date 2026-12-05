namespace Eliminity.Models;

public sealed record ScanProgress(
    int FilesVisited, int Findings, int Skipped, long BytesVisited,
    string CurrentPath, bool CheckingDuplicates, IReadOnlyList<FolderUsage> TopFolders);
