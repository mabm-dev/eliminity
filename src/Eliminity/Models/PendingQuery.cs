namespace Eliminity.Models;

public sealed record PendingQuery(string QueryId, string Project, IReadOnlyList<AnalysisItem> Items);
