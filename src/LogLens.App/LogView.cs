using System.ComponentModel;
using LogLens.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LogLens.App;

/// <summary>The raw log's list: follows <see cref="LogDocument.TargetLine"/> by selecting that line and scrolling to it.</summary>
public sealed partial class LogView : ListView
{
    public static readonly DependencyProperty DocumentProperty = DependencyProperty.Register(
        nameof(Document), typeof(LogDocument), typeof(LogView), new PropertyMetadata(null, OnDocumentChanged));

    public LogView()
    {
        Loaded += (_, _) => GoToTarget();
    }

    public LogDocument? Document
    {
        get => (LogDocument?)GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    private static void OnDocumentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (LogView)d;
        if (e.OldValue is LogDocument old)
        {
            old.PropertyChanged -= view.Document_PropertyChanged;
        }

        if (e.NewValue is LogDocument document)
        {
            document.PropertyChanged += view.Document_PropertyChanged;
            view.ItemsSource = document.Lines;
            view.GoToTarget();
        }
    }

    private void Document_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogDocument.TargetLine))
        {
            GoToTarget();
        }
    }

    private void GoToTarget()
    {
        if (Document is not { TargetLine: > 0 } document || document.TargetLine > document.Lines.Count)
        {
            return;
        }

        var line = document.Lines[document.TargetLine - 1];
        SelectedItem = line;

        // A few lines above the target stay visible, so the line before the error reads too.
        var above = document.Lines[Math.Max(0, document.TargetLine - 6)];
        ScrollIntoView(above, ScrollIntoViewAlignment.Leading);
    }
}
