using LogLens.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LogLens.App;

/// <summary>Brushes chosen from state, for x:Bind function bindings. The brushes themselves are in Themes/Shell.xaml.</summary>
public static class ShellBrushes
{
    public static Brush StatusBar(ShellState state) => (Brush)Application.Current.Resources[state switch
    {
        ShellState.Ready => "StatusBarReadyBrush",
        ShellState.Busy => "StatusBarBusyBrush",
        _ => "StatusBarNoLogBrush",
    }];
}
