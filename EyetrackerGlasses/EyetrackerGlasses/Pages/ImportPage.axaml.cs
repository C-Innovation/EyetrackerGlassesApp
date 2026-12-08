using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using EyetrackerGlasses.Importing;
using EyetrackerGlasses.ViewModels;

namespace EyetrackerGlasses;

public partial class ImportPage : BasePage<ImportPageViewModel>
{
    private bool _compact;

    public ImportPage() : this(null) { }
    public ImportPage(ImportPageViewModel? viewModel) : base(viewModel)
    {
        InitializeComponent();
        LocalList.AddHandler(KeyDownEvent, OnFileListKeyDown, RoutingStrategies.Tunnel);
        RemoteList.AddHandler(KeyDownEvent, OnFileListKeyDown, RoutingStrategies.Tunnel);
    }

    protected override async void OnPageLoaded()
    {
        base.OnPageLoaded();
        await ViewModel.OpenLocalAsync(ViewModel.LocalInput);
    }

    private async void OnDriveChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: string path })
            await ViewModel.OpenLocalAsync(path);
    }

    private void OnLocalDoubleTapped(object? sender, TappedEventArgs args) => OpenTapped(args, false);
    private void OnRemoteDoubleTapped(object? sender, TappedEventArgs args) => OpenTapped(args, true);

    private async void OpenTapped(TappedEventArgs args, bool remote)
    {
        if (args.Source is not Control { DataContext: ImportEntry entry } source ||
            source is CheckBox || source.FindAncestorOfType<CheckBox>() is not null)
            return;

        var list = remote ? RemoteList : LocalList;
        list.SelectedItem = entry;
        args.Handled = true;
        await ViewModel.OpenSelectedAsync(remote);
        FocusCursor(list);
    }

    private async void OnFileListKeyDown(object? sender, KeyEventArgs args)
    {
        if (sender is not ListBox list || args.KeyModifiers != KeyModifiers.None || ViewModel.IsBusy)
            return;

        bool remote = ReferenceEquals(list, RemoteList);
        switch (args.Key)
        {
            case Key.Up:
            case Key.Down:
                args.Handled = true;
                if (list.ItemCount > 0)
                {
                    int step = args.Key == Key.Up ? -1 : 1;
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + step, 0, list.ItemCount - 1);
                    FocusCursor(list);
                }
                break;
            case Key.Space:
                args.Handled = true;
                if (list.SelectedItem is ImportEntry entry)
                    entry.IsMarked = !entry.IsMarked;
                break;
            case Key.Enter:
                args.Handled = true;
                await ViewModel.OpenSelectedAsync(remote);
                FocusCursor(list);
                break;
            case Key.Back:
                args.Handled = true;
                await ViewModel.GoUpAsync(remote);
                FocusCursor(list);
                break;
        }
    }

    private static void FocusCursor(ListBox list)
    {
        if (list.SelectedIndex >= 0)
        {
            list.ScrollIntoView(list.SelectedIndex);
            if (list.ContainerFromIndex(list.SelectedIndex) is { } row && row.Focus())
                return;
        }

        list.Focus();
    }

    private void OnPanesSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 680;
        if (_compact == compact)
            return;
        _compact = compact;
        Panes.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,*");
        Panes.RowDefinitions = new RowDefinitions(compact ? "*,*" : "*");
        Grid.SetColumn(LocalPane, compact ? 0 : 1);
        Grid.SetRow(LocalPane, compact ? 1 : 0);
    }
}
