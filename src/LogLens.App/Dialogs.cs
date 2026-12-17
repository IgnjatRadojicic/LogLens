using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LogLens.App;

/// <summary>Plain Visual Studio-style dialogs built in code: Options, Model Status, About and messages.</summary>
internal static class Dialogs
{
    public static async Task<ContentDialogResult> ShowAsync(XamlRoot root, string title, UIElement content, string? primary, string close)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new ScrollViewer { Content = content, MaxHeight = 480, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = close,
            DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
            CornerRadius = new CornerRadius(4),
        };

        if (primary is not null)
        {
            dialog.PrimaryButtonText = primary;
        }

        return await dialog.ShowAsync();
    }

    public static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    public static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) };

    /// <summary>Two columns: a dim name and a selectable value, as in the Properties window.</summary>
    public static UIElement Table(IReadOnlyList<(string Name, string Value)> rows)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = rows[i].Name, Foreground = Bind.Resource("VsTextDimBrush") };
            var value = Text(rows[i].Value);
            Grid.SetRow(name, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(name);
            grid.Children.Add(value);
        }

        return grid;
    }
}
