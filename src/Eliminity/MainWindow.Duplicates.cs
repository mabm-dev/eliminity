using System.Windows;
using System.Windows.Controls;
using Eliminity.Models;
using Eliminity.Services;

namespace Eliminity;

public partial class MainWindow
{
    private void RebuildDuplicateGroups()
    {
        var previous = (DuplicateGroupsBox.SelectedItem as DuplicateGroup)?.Name;
        var groups = _results.Where(item => item.DuplicateOf is not null)
            .GroupBy(item => item.DuplicateOf!, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var copies = group.DistinctBy(copy => copy.Path, StringComparer.OrdinalIgnoreCase).ToList();
                if (!copies.Any(copy => copy.Path.Equals(group.Key, StringComparison.OrdinalIgnoreCase)) &&
                    _scanIndex?.FindFile(group.Key) is { } original)
                    copies.Insert(0, original);
                foreach (var copy in copies)
                    ApplyReview(copy);
                return new DuplicateGroup(group.Key, copies.ToArray());
            })
            .OrderByDescending(group => group.Copies[0].SizeBytes)
            .ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        DuplicateGroupsBox.ItemsSource = groups;
        DuplicateGroupsBox.SelectedItem = groups.FirstOrDefault(group => group.Name == previous) ?? groups.FirstOrDefault();
        ShowDuplicateGroup();
    }

    private void DuplicateGroup_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (DuplicateFilesGrid is not null)
            ShowDuplicateGroup();
    }

    private void ShowDuplicateGroup()
    {
        var group = DuplicateGroupsBox.SelectedItem as DuplicateGroup;
        DuplicateFilesGrid.ItemsSource = group?.Copies;
        if (group is null)
        {
            DuplicateEstimateText.Text = "Los grupos aparecen al terminar o detener una búsqueda de duplicados.";
            return;
        }

        var estimate = group.EstimatedRecoverableBytes();
        DuplicateEstimateText.Text = estimate is { } bytes
            ? $"Recuperable estimado (tamaño lógico): {new FolderUsage(group.Name, bytes).SizeDisplay}. La estimación reserva una copia y respeta las rutas marcadas Conservar."
            : "Espacio recuperable sin confirmar.";
    }

    private void RecordReview(ImportedAssessment assessment)
    {
        if (!_reviews.TryGetValue(assessment.ElementId, out var projects))
            _reviews[assessment.ElementId] = projects = new(StringComparer.OrdinalIgnoreCase);
        if (!projects.TryGetValue(assessment.Project, out var previous) || previous.ReviewedAt is null ||
            assessment.ReviewedAt >= previous.ReviewedAt)
            projects[assessment.Project] = assessment;
    }

    private static ImportedAssessment PreferredReview(IEnumerable<ImportedAssessment> reviews) =>
        reviews.OrderByDescending(review => review.Dictamen == "necesario")
            .ThenByDescending(review => review.ReviewedAt).First();

    private void ShowEvidence_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveFilesGrid.SelectedItem is not AnalysisItem item ||
            !_reviews.TryGetValue(item.ElementId, out var projects))
        {
            MessageBox.Show(this, "Selecciona un archivo con respuestas importadas.", "Evidencia por proyecto",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var lines = projects.Values.OrderBy(review => review.Project, StringComparer.CurrentCultureIgnoreCase)
            .Select(review => $"{review.Project} · {review.Dictamen} · {review.ReviewedAt?.LocalDateTime.ToString("g") ?? "Fecha sin registrar"}\n" +
                $"{review.Evidence}\n{string.Join("\n", review.References ?? [])}");
        var window = new Window
        {
            Owner = this,
            Title = "Evidencia por proyecto",
            Width = 710,
            Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                Margin = new Thickness(16),
                Text = item.Path + "\n\n" + string.Join("\n\n", lines),
                TextWrapping = TextWrapping.Wrap,
                IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };
        window.ShowDialog();
    }
}
