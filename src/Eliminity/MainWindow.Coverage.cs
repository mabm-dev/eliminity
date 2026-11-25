using System.Windows;
using Eliminity.Models;

namespace Eliminity;

public partial class MainWindow
{
    private ScanIssue[]? _scanIssues;

    private void ShowCoverage(ScanIssue[]? issues, bool partial, int skipped)
    {
        _scanIssues = issues;
        CoverageGrid.ItemsSource = issues;
        if (issues is null && (partial || skipped > 0))
        {
            CoverageStatusText.Text = "Este informe se guardó sin el detalle de rutas pendientes u omitidas.";
            return;
        }
        if (issues is null || issues.Length == 0)
        {
            CoverageStatusText.Text = "El análisis no registró rutas pendientes ni omisiones.";
            return;
        }

        var pending = issues.Count(issue => issue.Kind == ScanIssueKind.Pending);
        CoverageStatusText.Text = $"{pending:N0} pendientes · {issues.Length - pending:N0} omisiones. " +
            "Las entradas de la etapa Duplicados se refieren a la comprobación del contenido.";
    }

    private void CopyCoveragePath_Click(object sender, RoutedEventArgs e)
    {
        if (CoverageGrid.SelectedItem is ScanIssue issue)
            Clipboard.SetText(issue.Path);
    }
}
