using System.IO;
using System.Windows;
using System.Windows.Controls;
using Eliminity.Models;

namespace Eliminity;

public partial class MainWindow
{
    private ScanIssue[]? _scanIssues;

    private void ShowCoverage(ScanIssue[]? issues, bool partial, int skipped)
    {
        _scanIssues = issues;
        if (issues is null && (partial || skipped > 0))
        {
            CoverageGrid.ItemsSource = null;
            CoverageStatusText.Text = "Este informe se guardó sin el detalle de rutas pendientes u omitidas.";
            return;
        }
        if (issues is null || issues.Length == 0)
        {
            CoverageGrid.ItemsSource = issues;
            CoverageStatusText.Text = "El análisis no registró rutas pendientes ni omisiones.";
            return;
        }

        var pending = issues.Count(issue => issue.Kind == ScanIssueKind.Pending);
        CoverageStatusText.Text = $"{pending:N0} pendientes · {issues.Length - pending:N0} omisiones. " +
            "Las entradas de la etapa Duplicados se refieren a la comprobación del contenido.";
        ApplyCoverageFilter();
    }

    private void CoverageFilter_Changed(object sender, RoutedEventArgs e) => ApplyCoverageFilter();

    private void ApplyCoverageFilter()
    {
        if (CoverageGrid is null)
            return;
        if (_scanIssues is null)
        {
            CoverageGrid.ItemsSource = null;
            return;
        }

        var query = CoverageSearchBox?.Text.Trim() ?? "";
        var reasonFilter = (CoverageKindBox?.SelectedItem as ComboBoxItem)?.Content as string;
        var filtered = _scanIssues.Where(issue =>
        {
            if (!string.IsNullOrEmpty(reasonFilter) && reasonFilter != "Todos" &&
                !string.Equals(issue.Reason, reasonFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (query.Length > 0 && !issue.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToArray();

        CoverageGrid.ItemsSource = filtered;
    }

    private void CopyCoveragePath_Click(object sender, RoutedEventArgs e)
    {
        if (CoverageGrid.SelectedItem is ScanIssue issue)
            TryCopyToClipboard(issue.Path);
    }

    private void OpenCoverageLocation_Click(object sender, RoutedEventArgs e)
    {
        if (CoverageGrid.SelectedItem is not ScanIssue issue)
        {
            MessageBox.Show(this, "Selecciona una ruta.", "Abrir ubicación");
            return;
        }
        OpenPathInExplorer(this, issue.Path, preferSelectFile: File.Exists(issue.Path));
    }
}
