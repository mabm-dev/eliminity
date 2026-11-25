using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Eliminity.Models;

namespace Eliminity.Services;

public sealed class ProjectConsultationService
{
    public PendingQuery CreateQuery(string project, IReadOnlyList<AnalysisItem> items)
    {
        var query = new PendingQuery(Guid.NewGuid().ToString("N"), project, items);
        var text = new StringBuilder();
        text.AppendLine($"Proyecto: {project}");
        text.AppendLine($"Consulta ID: {query.QueryId}");
        text.AppendLine("Revisa si este proyecto depende de cada elemento. Busca referencias en configuraciones, workflows, scripts y dependencias; no modifiques el proyecto.");
        foreach (var item in items)
            text.AppendLine($"- ID: {item.ElementId}\n  Ruta: {item.Path}\n  Tamaño: {item.SizeDisplay}\n  Motivo: {item.Finding}");
        text.AppendLine("Devuelve un JSON por elemento: {\"version\":1,\"consulta_id\":\"...\",\"elemento_id\":\"...\",\"proyecto\":\"...\",\"dictamen\":\"necesario|posible dependencia|sin referencias encontradas|indeterminado\",\"evidencia\":\"...\",\"referencias\":[\"...\"]}");
        Clipboard.SetText(text.ToString());
        return query;
    }

    public ImportedAssessment Import(string json, IReadOnlyDictionary<string, PendingQuery> pending)
    {
        var response = JsonSerializer.Deserialize<ImportedAssessment>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new JsonException("No se encontró una respuesta JSON.");
        if (response.Version != 1 || string.IsNullOrWhiteSpace(response.QueryId) || string.IsNullOrWhiteSpace(response.ElementId)) throw new JsonException("Faltan version, consulta_id o elemento_id.");
        if (!pending.TryGetValue(response.QueryId, out var query)) throw new JsonException("La consulta no pertenece a esta sesión.");
        if (!string.Equals(query.Project, response.Project, StringComparison.Ordinal)) throw new JsonException("El proyecto no coincide con la consulta.");
        if (!query.Items.Any(item => item.ElementId == response.ElementId)) throw new JsonException("El elemento no pertenece a esta consulta.");
        if (response.Dictamen is not ("necesario" or "posible dependencia" or "sin referencias encontradas" or "indeterminado")) throw new JsonException("El dictamen no es válido.");
        return response;
    }
}

public sealed class ImportedAssessment
{
    public DateTimeOffset? ReviewedAt { get; set; }
    public int Version { get; set; }
    [JsonPropertyName("consulta_id")]
    public string QueryId { get; set; } = "";
    [JsonPropertyName("elemento_id")]
    public string ElementId { get; set; } = "";
    [JsonPropertyName("proyecto")]
    public string Project { get; set; } = "";
    public string Dictamen { get; set; } = "";
    [JsonPropertyName("evidencia")]
    public string Evidence { get; set; } = "";
    [JsonPropertyName("referencias")]
    public List<string> References { get; set; } = [];
}
