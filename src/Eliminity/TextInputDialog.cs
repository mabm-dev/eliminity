using System.Windows;
using System.Windows.Controls;

namespace Eliminity;

public sealed class TextInputDialog : Window
{
    private readonly TextBox _input;
    public string Value => _input.Text;

    public TextInputDialog(string title, string label, bool multiline = false)
    {
        Title = title; Width = multiline ? 700 : 440; Height = multiline ? 520 : 180; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new Grid { Margin = new Thickness(18) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); panel.RowDefinitions.Add(new RowDefinition()); panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        _input = new TextBox { AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = multiline ? 300 : 28 };
        Grid.SetRow(_input, 1); panel.Children.Add(_input);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = "Cancelar", IsCancel = true });
        var accept = new Button { Content = "Aceptar", IsDefault = true, Margin = new Thickness(8, 0, 0, 0) }; accept.Click += (_, _) => DialogResult = true; actions.Children.Add(accept);
        Grid.SetRow(actions, 2); panel.Children.Add(actions); Content = panel; Loaded += (_, _) => _input.Focus();
    }
}
