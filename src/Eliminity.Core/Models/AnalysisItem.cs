using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Eliminity.Services;

namespace Eliminity.Models;

public sealed class AnalysisItem : INotifyPropertyChanged
{
    private string _reviewStatus = "Sin revisar";
    private string? _evidence;
    private ManualReviewStatus? _manualStatus;

    [JsonConstructor]
    public AnalysisItem(
        string path,
        long sizeBytes,
        DateTime lastWriteTime,
        string finding,
        string? duplicateOf = null)
    {
        Path = path;
        SizeBytes = sizeBytes;
        LastWriteTime = lastWriteTime;
        Finding = finding;
        DuplicateOf = duplicateOf;
        ElementId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).ToLowerInvariant()[..16];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }
    public long SizeBytes { get; }
    public DateTime LastWriteTime { get; }
    public string Finding { get; }
    public string? DuplicateOf { get; }
    public string ElementId { get; }

    public string ReviewStatus
    {
        get => _reviewStatus;
        set
        {
            if (_reviewStatus == value)
                return;
            _reviewStatus = value;
            OnPropertyChanged();
        }
    }

    public string? Evidence
    {
        get => _evidence;
        set
        {
            if (_evidence == value)
                return;
            _evidence = value;
            OnPropertyChanged();
        }
    }

    public ManualReviewStatus? ManualStatus
    {
        get => _manualStatus;
        set
        {
            if (_manualStatus == value)
                return;
            _manualStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ManualStatusDisplay));
        }
    }

    [JsonIgnore]
    public string ManualStatusDisplay => DisplayManualStatus(ManualStatus);

    internal static string DisplayManualStatus(ManualReviewStatus? status) => status switch
    {
        ManualReviewStatus.Pending => "Pendiente",
        ManualReviewStatus.Keep => "Conservar",
        ManualReviewStatus.Reviewed => "Revisado",
        _ => ""
    };

    public PhysicalFile? PhysicalFile { get; init; }

    [JsonIgnore]
    public string PhysicalLinkDisplay => PhysicalFile switch
    {
        { LinkCount: > 1 } file => $"{file.LinkCount} enlaces físicos",
        { LinkCount: 1 } => "1 ruta",
        _ => "Sin verificar"
    };

    [JsonIgnore]
    public string SizeDisplay => ByteSizeFormatter.Format(SizeBytes);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record PhysicalFile(string Id, uint LinkCount);

public enum ManualReviewStatus { Pending, Keep, Reviewed }

internal sealed record ManualReview(AnalysisItem File, ManualReviewStatus Status, string Note)
{
    public string Path => File.Path;
    public string State => AnalysisItem.DisplayManualStatus(Status);
    public string ProjectVerdict => File.ReviewStatus;
}
