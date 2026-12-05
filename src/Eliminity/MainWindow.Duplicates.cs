using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using Eliminity.Models;
using Eliminity.Services;

namespace Eliminity;

public partial class MainWindow
{
    private DuplicateGroup[] _duplicateGroups = [];

    private void RebuildDuplicateGroups()
    {
        var previous = (DuplicateGroupsGrid.SelectedItem as DuplicateGroup)?.Name;
        var groups = DuplicateGroupBuilder.Build(_results, _scanIndex, ApplyReview);

        _duplicateGroups = groups;
        DuplicateGroupsGrid.ItemsSource = groups;
        DuplicateGroupsGrid.SelectedItem = groups.FirstOrDefault(group =>
            StringComparer.OrdinalIgnoreCase.Equals(group.Name, previous)) ?? groups.FirstOrDefault();
        ShowDuplicateGroup();
    }

    private void DuplicateGroup_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (DuplicateFilesGrid is not null)
            ShowDuplicateGroup();
    }

    private void ShowDuplicateGroup()
    {
        var group = DuplicateGroupsGrid.SelectedItem as DuplicateGroup;
        DuplicateFilesGrid.ItemsSource = group?.Copies;
        if (_duplicateGroups.Length == 0)
        {
            DuplicateEstimateText.Text = "Los grupos aparecen al buscar duplicados (desde la barra superior o desde una subcarpeta del Explorador).";
            return;
        }

        long confirmedTotal = 0;
        var unconfirmedGroups = 0;
        foreach (var entry in _duplicateGroups)
        {
            if (entry.RecoverableBytes is { } bytes)
                confirmedTotal += bytes;
            else
                unconfirmedGroups++;
        }

        var globalSummary = unconfirmedGroups == 0
            ? $"{_duplicateGroups.Length:N0} grupos · {ByteSizeFormatter.Format(confirmedTotal)} recuperables estimados en total."
            : $"{_duplicateGroups.Length:N0} grupos · {ByteSizeFormatter.Format(confirmedTotal)} recuperables confirmados ({unconfirmedGroups:N0} grupo(s) sin confirmar).";

        if (group is null)
        {
            DuplicateEstimateText.Text = globalSummary;
            return;
        }

        var groupSummary = group.RecoverableBytes is { } selectedBytes
            ? $"Grupo seleccionado: {ByteSizeFormatter.Format(selectedBytes)} recuperables estimados (reserva una copia y respeta Conservar)."
            : "Grupo seleccionado: espacio recuperable sin confirmar.";
        DuplicateEstimateText.Text = $"{globalSummary} {groupSummary}";
    }

    private async void ExplorerDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCancellation is not null || _reportBusy || _scanIndex is not { } index || _explorerPath is not { } folder)
            return;
        if (DirectoryScanner.IsAtDriveRoot(folder))
        {
            MessageBox.Show(this, "Entra en una subcarpeta para buscar duplicados.", "Eliminity",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!TryParseMinimumDuplicateBytes(out var minimumDuplicateBytes))
            return;

        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        SetScanning(true);
        StatusText.Text = $"Comparando duplicados en {folder}…";
        var findings = new ConcurrentQueue<AnalysisItem>();
        var newIssues = new List<ScanIssue>();
        var progress = new Progress<string>(path =>
        {
            if (_scanCancellation == cancellation)
                StatusText.Text = $"Comparando duplicados · {path}";
        });

        try
        {
            var scanner = new DirectoryScanner();
            var found = await Task.Run(() => scanner.FindDuplicatesFromIndexAsync(
                index, folder, minimumDuplicateBytes, progress, findings.Enqueue, newIssues.Add, cancellation.Token));
            StatusText.Text = found > 0
                ? $"Búsqueda de duplicados completada en {folder}."
                : $"No se encontraron duplicados confirmados en {folder}.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"Búsqueda de duplicados detenida en {folder}. Los resultados son parciales.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "La búsqueda de duplicados se detuvo por un error.";
            MessageBox.Show(this, exception.Message, "Error al buscar duplicados", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            var existingDuplicatePaths = new HashSet<string>(
                _results.Where(r => r.DuplicateOf is not null).Select(r => r.Path),
                StringComparer.OrdinalIgnoreCase);

            var added = 0;
            while (findings.TryDequeue(out var item))
            {
                if (!existingDuplicatePaths.Add(item.Path))
                    continue;
                ApplyReview(item);
                _results.Add(item);
                added++;
            }
            if (added > 0)
            {
                _sessionDirty = true;
                UpdateFindingsFilter();
            }

            if (newIssues.Count > 0)
            {
                var combined = (_scanIssues ?? []).Concat(newIssues).ToArray();
                var skippedCount = (_lastProgress?.Skipped ?? 0) + newIssues.Count(i => i.Kind != ScanIssueKind.Pending);
                if (_lastProgress is { } prev)
                {
                    _lastProgress = prev with { Findings = _results.Count, Skipped = skippedCount };
                    ShowTotals(index.Root, _lastProgress.FilesVisited, _lastProgress.BytesVisited, _lastProgress.Findings, _lastProgress.Skipped);
                }
                ShowCoverage(combined, _scanIsPartial, skippedCount);
            }
            else if (_lastProgress is { } prev && added > 0)
            {
                _lastProgress = prev with { Findings = _results.Count };
                ShowTotals(index.Root, _lastProgress.FilesVisited, _lastProgress.BytesVisited, _lastProgress.Findings, _lastProgress.Skipped);
            }

            _scanCancellation = null;
            RebuildDuplicateGroups();
            DuplicatesTab.IsSelected = true;
            SetScanning(false);
        }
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
        if (SelectedFile is not { } item ||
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
