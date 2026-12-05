using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class ReportAssessmentEntry
{
    [JsonPropertyName("ruta")]
    public string? Ruta { get; set; }

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("elemento_id")]
    public string? ElementId { get; set; }

    [JsonPropertyName("proyecto")]
    public string Project { get; set; } = "";

    [JsonPropertyName("dictamen")]
    public string Dictamen { get; set; } = "";

    [JsonPropertyName("evidencia")]
    public string Evidence { get; set; } = "";

    [JsonPropertyName("referencias")]
    public List<string>? References { get; set; }

    [JsonPropertyName("estado_manual")]
    public string? ManualStatus { get; set; }

    [JsonPropertyName("nota")]
    public string? Note { get; set; }
}

internal sealed record ReportAssessmentResult(
    int AppliedAssessments,
    int UpdatedManualReviews,
    IReadOnlyList<string> UpdatedPaths);

internal static class ReportAssessmentUpdater
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNameCaseInsensitive = true };

    public static ReportAssessmentResult ApplyToFile(string reportPath, string rawJson)
    {
        var entries = ParseEntries(rawJson);
        var (index, data) = ScanReportStore.Open(reportPath);

        var findingById = new Dictionary<string, AnalysisItem>(StringComparer.OrdinalIgnoreCase);
        var findingByPath = new Dictionary<string, AnalysisItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.Findings)
        {
            findingById.TryAdd(item.ElementId, item);
            findingByPath.TryAdd(item.Path, item);
        }

        var reviewsByElement = new Dictionary<string, Dictionary<string, ImportedAssessment>>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in data.ProjectReviews ?? data.Reviews.Values.ToArray())
            AddReview(reviewsByElement, existing);

        var manualById = new Dictionary<string, ManualReview>(StringComparer.OrdinalIgnoreCase);
        foreach (var manual in data.ManualReviews ?? [])
            manualById[manual.File.ElementId] = manual;

        var now = DateTimeOffset.Now;
        var updatedPaths = new List<string>();
        var appliedAssessments = 0;
        var updatedManualReviews = 0;

        foreach (var entry in entries)
        {
            var item = ResolveTargetItem(entry, findingById, findingByPath, index);
            var project = (entry.Project ?? "").Trim();
            var dictamen = (entry.Dictamen ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(project))
                throw new InvalidDataException($"Falta 'proyecto' para {item.Path}.");
            if (dictamen is not ("necesario" or "posible dependencia" or "sin referencias encontradas" or "indeterminado"))
                throw new InvalidDataException($"Dictamen no válido '{entry.Dictamen}' para {item.Path}.");

            var assessment = new ImportedAssessment
            {
                Version = 1,
                QueryId = "cli-assess",
                ElementId = item.ElementId,
                Project = project,
                Dictamen = dictamen,
                Evidence = (entry.Evidence ?? "").Trim(),
                References = entry.References ?? [],
                ReviewedAt = now
            };
            AddReview(reviewsByElement, assessment);
            appliedAssessments++;

            if (!string.IsNullOrWhiteSpace(entry.ManualStatus))
            {
                var status = ParseManualStatus(entry.ManualStatus);
                var note = entry.Note?.Trim() ?? manualById.GetValueOrDefault(item.ElementId)?.Note ?? "";
                manualById[item.ElementId] = new ManualReview(item, status, note);
                updatedManualReviews++;
            }

            updatedPaths.Add(item.Path);
        }

        // Re-apply preferred reviews and manual statuses to all findings and manual review files
        var preferredByElement = reviewsByElement.ToDictionary(
            kv => kv.Key,
            kv => PreferredReview(kv.Value.Values),
            StringComparer.OrdinalIgnoreCase);

        void SyncItem(AnalysisItem item)
        {
            item.ManualStatus = manualById.TryGetValue(item.ElementId, out var manual) ? manual.Status : null;
            if (preferredByElement.TryGetValue(item.ElementId, out var preferred))
            {
                item.ReviewStatus = preferred.Dictamen == "necesario" ? "Conservar" : preferred.Dictamen;
                item.Evidence = preferred.Evidence;
            }
        }

        foreach (var item in data.Findings)
            SyncItem(item);
        foreach (var manual in manualById.Values)
            SyncItem(manual.File);

        var updatedData = data with
        {
            Reviews = preferredByElement,
            ProjectReviews = reviewsByElement.Values.SelectMany(projects => projects.Values).ToArray(),
            ManualReviews = manualById.Values.ToArray()
        };

        ScanReportStore.Save(reportPath, index, updatedData);
        return new ReportAssessmentResult(
            appliedAssessments,
            updatedManualReviews,
            updatedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static List<ReportAssessmentEntry> ParseEntries(string rawJson)
    {
        var json = StripCodeFence(rawJson);
        if (json.Length == 0)
            throw new JsonException("No se encontró contenido JSON.");

        using var doc = JsonDocument.Parse(json);
        List<ReportAssessmentEntry> entries;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            entries = doc.RootElement.Deserialize<List<ReportAssessmentEntry>>(SerializerOptions)
                ?? throw new JsonException("No se encontró una lista JSON válida.");
            if (entries.Count == 0)
                throw new JsonException("La lista de valoraciones está vacía.");
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var single = doc.RootElement.Deserialize<ReportAssessmentEntry>(SerializerOptions)
                ?? throw new JsonException("No se encontró un objeto JSON válido.");
            entries = [single];
        }
        else
        {
            throw new JsonException("La entrada debe ser un objeto JSON o un array de objetos JSON.");
        }

        if (entries.Any(e => e is null))
            throw new JsonException("La lista contiene una entrada nula.");
        return entries;
    }

    private static AnalysisItem ResolveTargetItem(
        ReportAssessmentEntry entry,
        Dictionary<string, AnalysisItem> findingById,
        Dictionary<string, AnalysisItem> findingByPath,
        ScanIndex index)
    {
        var elementId = entry.ElementId?.Trim();
        if (!string.IsNullOrEmpty(elementId) && findingById.TryGetValue(elementId, out var byId))
            return byId;

        var rawPath = (entry.Ruta ?? entry.Path)?.Trim();
        if (!string.IsNullOrEmpty(rawPath))
        {
            if (findingByPath.TryGetValue(rawPath, out var byPath))
                return byPath;
            var fullPath = System.IO.Path.GetFullPath(rawPath);
            if (findingByPath.TryGetValue(fullPath, out var byFullPath))
                return byFullPath;
            if (index.FindFile(fullPath) is { } indexed)
                return new AnalysisItem(indexed.Path, indexed.SizeBytes, indexed.LastWriteTime, "Archivo");
        }

        throw new InvalidDataException(
            $"No se encontró el archivo indicado en el informe (elemento_id='{elementId}', ruta='{rawPath}').");
    }

    private static ManualReviewStatus ParseManualStatus(string value) => value.Trim().ToLowerInvariant() switch
    {
        "pendiente" or "pending" => ManualReviewStatus.Pending,
        "conservar" or "keep" => ManualReviewStatus.Keep,
        "revisado" or "reviewed" => ManualReviewStatus.Reviewed,
        _ => throw new InvalidDataException($"Estado manual no válido: '{value}'. Usa pendiente, conservar o revisado.")
    };

    private static void AddReview(
        Dictionary<string, Dictionary<string, ImportedAssessment>> reviews,
        ImportedAssessment assessment)
    {
        if (!reviews.TryGetValue(assessment.ElementId, out var projects))
            reviews[assessment.ElementId] = projects = new(StringComparer.OrdinalIgnoreCase);
        if (!projects.TryGetValue(assessment.Project, out var previous) || previous.ReviewedAt is null ||
            assessment.ReviewedAt >= previous.ReviewedAt)
            projects[assessment.Project] = assessment;
    }

    private static ImportedAssessment PreferredReview(IEnumerable<ImportedAssessment> reviews) =>
        reviews.OrderByDescending(review => review.Dictamen == "necesario")
            .ThenByDescending(review => review.ReviewedAt).First();

    private static string StripCodeFence(string input)
    {
        var text = input.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return text;
        var firstNewLine = text.IndexOf('\n');
        if (firstNewLine < 0)
            return text;
        var closingFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (closingFence <= firstNewLine)
            return text;
        return text[(firstNewLine + 1)..closingFence].Trim();
    }
}
