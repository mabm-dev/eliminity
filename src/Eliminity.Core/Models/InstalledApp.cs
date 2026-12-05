using Eliminity.Services;

namespace Eliminity.Models;

public sealed record InstalledApp(
    string Name,
    string Version,
    string Publisher,
    long? EstimatedBytes,
    string InstallLocation,
    string InstallDate,
    string UsageStatus = "Uso desconocido")
{
    public string SizeDisplay => EstimatedBytes is { } bytes ? ByteSizeFormatter.Format(bytes) : "—";
    public string OnSelectedDrive { get; set; } = "—";
}
