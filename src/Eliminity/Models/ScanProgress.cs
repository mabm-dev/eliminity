namespace Eliminity.Models;

public sealed record ScanProgress(int FilesVisited, int Findings, int Skipped, string CurrentPath);
