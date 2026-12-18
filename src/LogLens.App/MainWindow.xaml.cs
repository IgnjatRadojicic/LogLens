using System.Collections.Specialized;
using System.ComponentModel;
using LogLens.App.Services;
using LogLens.App.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using GroupItem = LogLens.App.ViewModels.GroupItem;

namespace LogLens.App;

/// <summary>
/// The Visual Studio frame. The code here is the view's share: the title bar, pickers and the clipboard, drag and
/// drop, Error Groups' selection, the document tabs and hiding or showing the fixed regions. State lives in
/// <see cref="MainViewModel"/>.
/// </summary>
public sealed partial class MainWindow : Window, IShellServices
{
    private readonly GridLength _rightWidth = new(340);
    private readonly GridLength _bottomHeight = new(230);
    private readonly GridLength _propertiesHeight = new(260);
    private bool _syncingTree;
    private double _treeOffset;
    private bool _rebuildingTree;
    private bool _closing;

    public MainWindow()
    {
        ViewModel = new MainViewModel(this);
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragArea);
        AppWindow.SetIcon("Assets/LogLens.ico");
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        StyleCaptionButtons();
        Root.Loaded += (_, _) => CaptionButtonsColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / Root.XamlRoot.RasterizationScale);
        AppWindow.Closing += AppWindow_Closing;

        // Ctrl+; focuses the search box, as in Visual Studio's Solution Explorer. VirtualKey has no name for ';'.
        var search = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = (VirtualKey)186 };
        search.Invoked += (_, args) => { FocusSearch(); args.Handled = true; };
        Root.KeyboardAccelerators.Add(search);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden; // no "Ctrl+;" tooltip over the window

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.PropertyChanging += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.TreeRoots))
            {
                _treeOffset = FindScrollViewer(GroupsTree)?.VerticalOffset ?? 0;
                _rebuildingTree = true; // the tree collapses the folders it drops: not the user's doing
            }
        };
        ViewModel.TreeRebuilt += ViewModel_TreeRebuilt;
        ViewModel.OutputLines.CollectionChanged += OutputLines_CollectionChanged;
        ViewModel.RecentLogs.CollectionChanged += (_, _) => BuildRecentMenu();
        BuildRecentMenu();
        CheckBackend();
    }

    public MainViewModel ViewModel { get; }

    // ----- IShellServices -----

    public async Task<IReadOnlyList<string>> PickLogFilesAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            CommitButtonText = "Open",
        };
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        return files is null ? [] : [.. files.Select(f => f.Path)];
    }

    public async Task<string?> ReadClipboardTextAsync()
    {
        var content = Clipboard.GetContent();
        return content.Contains(StandardDataFormats.Text) ? await content.GetTextAsync() : null;
    }

    public void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public Task ShowMessageAsync(string title, string message) =>
        Dialogs.ShowAsync(Root.XamlRoot, title, Dialogs.Text(message), primary: null, close: "OK");

    // ----- View model changes -----

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.WindowTitle):
                Title = ViewModel.WindowTitle;
                break;
            case nameof(MainViewModel.ShowErrorGroups):
            case nameof(MainViewModel.ShowProperties):
                ApplyRightLayout();
                break;
            case nameof(MainViewModel.ShowBottomWindows):
                ApplyBottomLayout();
                break;
            case nameof(MainViewModel.SelectedBottomWindow):
                ApplyBottomWindow();
                break;
            case nameof(MainViewModel.Backend):
                CheckBackend();
                break;
        }
    }

    /// <summary>The right column holds Error Groups over Properties; it disappears when both are hidden.</summary>
    private void ApplyRightLayout()
    {
        var groups = ViewModel.ShowErrorGroups;
        var properties = ViewModel.ShowProperties;
        var any = groups || properties;

        RightWindows.Visibility = RightSplitter.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        RightColumn.MinWidth = any ? 200 : 0;
        RightColumn.Width = any ? (RightColumn.Width.Value > 0 ? RightColumn.Width : _rightWidth) : new GridLength(0);

        ErrorGroupsPane.Visibility = groups ? Visibility.Visible : Visibility.Collapsed;
        PropertiesPane.Visibility = properties ? Visibility.Visible : Visibility.Collapsed;
        PropertiesSplitter.Visibility = groups && properties ? Visibility.Visible : Visibility.Collapsed;

        // With one window left, it takes the whole column.
        GroupsRow.MinHeight = groups ? 120 : 0;
        GroupsRow.Height = groups ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PropertiesRow.MinHeight = properties ? 100 : 0;
        PropertiesRow.Height = !properties ? new GridLength(0)
            : groups ? (PropertiesRow.Height.IsStar || PropertiesRow.Height.Value == 0 ? _propertiesHeight : PropertiesRow.Height)
            : new GridLength(1, GridUnitType.Star);
    }

    private void ApplyBottomLayout()
    {
        var show = ViewModel.ShowBottomWindows;
        BottomPane.Visibility = BottomSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BottomRow.MinHeight = show ? 100 : 0;
        BottomRow.Height = show ? (BottomRow.Height.Value > 0 ? BottomRow.Height : _bottomHeight) : new GridLength(0);
    }

    /// <summary>One bottom window at a time; the tab follows when the view model picks one (e.g. Output after a failure).</summary>
    private void ApplyBottomWindow()
    {
        var selected = ViewModel.SelectedBottomWindow;
        CallStackWindow.Visibility = Bind.Visible(selected == BottomWindow.CallStack && ViewModel.HasSelection);
        ExceptionChainWindow.Visibility = Bind.Visible(selected == BottomWindow.ExceptionChain && ViewModel.HasSelection);
        LinesBeforeWindow.Visibility = Bind.Visible(selected == BottomWindow.LinesBefore && ViewModel.HasSelection);
        FactsWindow.Visibility = Bind.Visible(selected == BottomWindow.Facts && ViewModel.HasSelection);
        OutputWindow.Visibility = Bind.Visible(selected == BottomWindow.Output);
        SelectHint.Visibility = Bind.Visible(selected != BottomWindow.Output && !ViewModel.HasSelection);
        foreach (var tab in BottomTabs.Children.OfType<RadioButton>())
        {
            tab.IsChecked = (string)tab.Tag == selected.ToString();
        }

        if (selected == BottomWindow.Output && ViewModel.OutputLines.Count > 0)
        {
            // Lines added while Output was hidden: show the newest, as Visual Studio's Output does.
            // A list shown for the first time draws stale rows unless it is laid out before scrolling.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                OutputWindow.UpdateLayout();
                OutputWindow.ScrollIntoView(ViewModel.OutputLines[^1]);
            });
        }
    }

    private void OutputLines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ViewModel.OutputLines.Count > 0)
        {
            OutputWindow.ScrollIntoView(ViewModel.OutputLines[^1]);
        }
    }

    private void BuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var recent in ViewModel.RecentLogs)
        {
            var item = new MenuFlyoutItem { Text = recent.Path, Tag = recent };
            item.Click += Recent_Click;
            RecentMenu.Items.Add(item);
        }

        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    private void CheckBackend()
    {
        BackendAutomatic.IsChecked = ViewModel.Backend == BackendChoice.Automatic;
        BackendPhiSilica.IsChecked = ViewModel.Backend == BackendChoice.PhiSilica;
        BackendFoundry.IsChecked = ViewModel.Backend == BackendChoice.FoundryLocal;
    }

    /// <summary>Visual Studio has no blank placeholder when a log is open but no tab is: this one says what to do.</summary>
    public Visibility NoDocumentHint(bool hasLog, DocumentItem? active) => Bind.Visible(hasLog && active is null);

    // ----- Error Groups -----

    private void GroupsTree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        if (_syncingTree)
        {
            return;
        }

        if (args.AddedItems.FirstOrDefault() is GroupItem group)
        {
            ViewModel.SelectGroup(group, preview: true);
            ApplyBottomWindow();
        }
    }

    private void GroupsTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (!_rebuildingTree && args.Item is CategoryNode node)
        {
            ViewModel.SetExpanded(node, true);
        }
    }

    private void GroupsTree_Collapsed(TreeView sender, TreeViewCollapsedEventArgs args)
    {
        if (!_rebuildingTree && args.Item is CategoryNode node)
        {
            ViewModel.SetExpanded(node, false);
        }
    }

    /// <summary>A double click keeps the group's tab, as it does in Solution Explorer.</summary>
    private void GroupsTree_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GroupsTree.SelectedItem is GroupItem group)
        {
            ViewModel.SelectGroup(group, preview: false);
        }
    }

    /// <summary>
    /// Error Groups got a new list: once the tree has laid it out, it scrolls back to where it was and the selected
    /// group is selected again, so a group the model just placed never moves the user's place.
    /// </summary>
    private void ViewModel_TreeRebuilt(object? sender, EventArgs e)
    {
        var offset = _treeOffset;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            // The tree reuses its rows and keeps their old expanded state, whatever the template binds: set it here.
            foreach (var node in ViewModel.TreeRoots.OfType<CategoryNode>())
            {
                if (GroupsTree.ContainerFromItem(node) is TreeViewItem row && row.IsExpanded != node.IsExpanded)
                {
                    row.IsExpanded = node.IsExpanded;
                }
            }

            FindScrollViewer(GroupsTree)?.ChangeView(null, offset, null, disableAnimation: true);
            SelectInTree(ViewModel.SelectedGroup);
            _rebuildingTree = false;
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Selects <paramref name="group"/> in Error Groups without opening its tab again.</summary>
    private void SelectInTree(GroupItem? group)
    {
        ApplyBottomWindow();
        if (group is null || ReferenceEquals(GroupsTree.SelectedItem, group))
        {
            return;
        }

        _syncingTree = true;
        try
        {
            GroupsTree.SelectedItem = group;
        }
        catch (ArgumentException)
        {
            // not in the tree (filtered out by the search)
        }
        finally
        {
            _syncingTree = false;
        }
    }

    // ----- Documents -----

    private void DocumentTab_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is DocumentItem document)
        {
            ViewModel.ActivateDocument(document);
            SelectInTree(ViewModel.SelectedGroup);
        }
    }

    private void DocumentTab_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is DocumentItem document)
        {
            document.IsPreview = false;
        }
    }

    /// <summary>A middle click closes a tab, as in Visual Studio.</summary>
    private void DocumentTab_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint((UIElement)sender);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased && ((FrameworkElement)sender).Tag is DocumentItem document)
        {
            ViewModel.CloseDocumentCommand.Execute(document);
            e.Handled = true;
        }
    }

    private void CloseDocument_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is DocumentItem document)
        {
            ViewModel.CloseDocumentCommand.Execute(document);
        }
    }

    private void ExplainThis_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is GroupItem group)
        {
            ViewModel.SelectedGroup = group;
            if (!ViewModel.UseModel)
            {
                ViewModel.UseModel = true; // turning the toggle on starts the queue when explaining automatically
            }

            ViewModel.ExplainSelectedCommand.Execute(null);
        }
    }

    private void ShowInLog_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is GroupItem group)
        {
            ViewModel.SelectedGroup = group;
            if (ViewModel.LogDocument is null)
            {
                ViewModel.StatusText = "The raw log is shown for one log file; this view merges several.";
                return;
            }

            ViewModel.ShowInLogCommand.Execute(null);
        }
    }

    private void CopyFix_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is GroupItem { Explanation: { } explanation })
        {
            CopyText(explanation.SuggestedFix);
            ViewModel.StatusText = "Suggested fix copied";
        }
    }

    private async void DoubleCheck_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is GroupItem group)
        {
            await ViewModel.DoubleCheckAsync(group);
        }
    }

    private void ShowLog_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.LogDocument is { } log)
        {
            ViewModel.OpenDocument(log, preview: false);
        }
    }

    // ----- Opening -----

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Open log";
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        var files = items.OfType<StorageFile>().Select(f => f.Path).ToList();
        if (files.Count > 0)
        {
            await ViewModel.OpenFilesAsync(files);
        }
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is RecentLog recent)
        {
            ViewModel.OpenRecentCommand.Execute(recent);
        }
    }

    // ----- Menus -----

    private void Backend_Click(object sender, RoutedEventArgs e) =>
        ViewModel.Backend = Enum.Parse<BackendChoice>((string)((FrameworkElement)sender).Tag);

    private async void ModelStatus_Click(object sender, RoutedEventArgs e)
    {
        var rows = await ViewModel.GetModelStatusAsync();
        await Dialogs.ShowAsync(Root.XamlRoot, "Model Status", Dialogs.Table(rows), primary: null, close: "Close");
    }

    private async void Options_Click(object sender, RoutedEventArgs e)
    {
        var settings = ViewModel.Settings;
        var allowCpu = new CheckBox { Content = "Let Foundry Local use CPU variants (very slow: minutes per group)", IsChecked = settings.AllowCpu };
        var autoExplain = new CheckBox { Content = "Start explaining as soon as a log is open", IsChecked = settings.AutoExplain };
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(Dialogs.Heading("Model"));
        content.Children.Add(autoExplain);
        content.Children.Add(allowCpu);
        content.Children.Add(Dialogs.Text("The engine is chosen in the toolbar. Phi Silica needs a Copilot+ PC; Foundry Local uses the GPU."));

        if (await Dialogs.ShowAsync(Root.XamlRoot, "Options", content, primary: "OK", close: "Cancel") == ContentDialogResult.Primary)
        {
            var cpuChanged = settings.AllowCpu != (allowCpu.IsChecked == true);
            settings.AllowCpu = allowCpu.IsChecked == true;
            settings.AutoExplain = autoExplain.IsChecked == true;
            ViewModel.SaveSettings();
            if (cpuChanged)
            {
                ViewModel.StatusText = "CPU variants apply from the next start of the model";
            }
        }
    }

    private async void About_Click(object sender, RoutedEventArgs e)
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(Dialogs.Text($"LogLens {version}"));
        content.Children.Add(Dialogs.Text("Groups the errors in a .NET log and explains each one with a model that runs on this PC. Nothing leaves the machine."));
        content.Children.Add(Dialogs.Heading("Licences"));
        content.Children.Add(Dialogs.Text("LogLens: MIT licence."));
        content.Children.Add(Dialogs.Text("Fluent UI System Icons, © Microsoft Corporation: MIT licence."));
        content.Children.Add(Dialogs.Text("Menu styles adapted from WinUI (microsoft-ui-xaml), © Microsoft Corporation: MIT licence."));
        content.Children.Add(Dialogs.Text("Engines: Phi Silica (Windows AI) and Foundry Local, under their own terms."));
        await Dialogs.ShowAsync(Root.XamlRoot, "About LogLens", content, primary: null, close: "Close");
    }

    // ----- Frame -----

    /// <summary>The minimise, maximise and close buttons in Visual Studio's dark greys instead of Windows' defaults.</summary>
    private void StyleCaptionButtons()
    {
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0xDA, 0xDA, 0xDA);
        bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0xFF, 0x6D, 0x6D, 0x6D);
        bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0xFF, 0x3D, 0x3D, 0x3D);
        bar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
        bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0xFF, 0x46, 0x46, 0x46);
        bar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
    }

    /// <summary>Closing frees the model first: Foundry Local keeps its memory until told to unload.</summary>
    private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_closing)
        {
            return;
        }

        args.Cancel = true;
        _closing = true;
        ViewModel.StatusText = "Closing";
        await ViewModel.ShutdownAsync();
        Close();
    }

    /// <summary>The pane that holds keyboard focus gets the accent outline, as in Visual Studio 2026.</summary>
    private void Root_GotFocus(object sender, RoutedEventArgs e)
    {
        Border[] panes = [DocumentsPane, BottomPane, ErrorGroupsPane, PropertiesPane];
        var focused = e.OriginalSource as DependencyObject;
        Border? active = null;
        for (var node = focused; node is not null && active is null; node = VisualTreeHelper.GetParent(node))
        {
            active = panes.FirstOrDefault(pane => ReferenceEquals(pane, node));
        }

        if (active is null)
        {
            return; // focus went to the menu or toolbar: the last pane keeps its outline, as in Visual Studio
        }

        foreach (var pane in panes)
        {
            pane.BorderBrush = (Brush)Application.Current.Resources[ReferenceEquals(pane, active) ? "VsAccentBrush" : "VsBorderBrush"];
        }
    }

    private void FocusSearch()
    {
        ViewModel.ShowErrorGroups = true;
        GroupSearch.Focus(FocusState.Keyboard);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void FocusSearch_Click(object sender, RoutedEventArgs e) => FocusSearch();

    private void HideErrorGroups_Click(object sender, RoutedEventArgs e) => ViewModel.ShowErrorGroups = false;

    private void HideProperties_Click(object sender, RoutedEventArgs e) => ViewModel.ShowProperties = false;

    private void HideBottom_Click(object sender, RoutedEventArgs e) => ViewModel.ShowBottomWindows = false;

    /// <summary>View menu: shows the bottom tool windows with the chosen one selected.</summary>
    private void ShowBottomWindow_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowBottomWindows = true;
        ViewModel.SelectedBottomWindow = Enum.Parse<BottomWindow>((string)((FrameworkElement)sender).Tag);
    }

    private void BottomTab_Checked(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.SelectedBottomWindow = Enum.Parse<BottomWindow>((string)((FrameworkElement)sender).Tag);
        }
    }
}
