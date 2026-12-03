using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using System;
using System.Text.Json;
using System.Windows.Input;

namespace EyetrackerGlasses;

public partial class EgDeviceItem : UserControl
{
    #region Styled Properties

    public static readonly StyledProperty<ICommand?> RemoveCommandProperty =
        AvaloniaProperty.Register<EgDeviceItem, ICommand?>(nameof(RemoveCommand));

    public ICommand? RemoveCommand
    {
        get => GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public static readonly StyledProperty<string> HeaderProperty =
        AvaloniaProperty.Register<EgDeviceItem, string>(nameof(Header), defaultValue: string.Empty);

    public string Header
    {
        get { return (string)GetValue(HeaderProperty); }
        set { SetValue(HeaderProperty, value); }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change == null) return;

        if (change.Property == HeaderProperty)
        {
            HeaderTextBlock.Text = (string)change.NewValue;
            _EgItemData?.HostName = (string)change.NewValue;
        }

        base.OnPropertyChanged(change);

    }

    #endregion

    #region Private Members

    private EyetrackerDevice _EgItemData;

    #endregion

    #region Public Events

    public event EventHandler<EyetrackerDevice> OnRemoveClicked;
    public event EventHandler<EyetrackerDevice> OnEditClicked;

    #endregion

    public EgDeviceItem()
    {
        _EgItemData = new EyetrackerDevice();

        InitializeComponent();
    }

    public EgDeviceItem(EyetrackerDevice itemData)
    {

        InitializeComponent();
        _EgItemData = itemData;
        this.SetValue(EgDeviceItem.HeaderProperty, _EgItemData.HostName);
    }

    private void RemoveButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var command = RemoveCommand;
        if (command?.CanExecute(_EgItemData) == true)
            command.Execute(_EgItemData);

        OnRemoveClicked?.Invoke(this, _EgItemData);
    }

    private void EditButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OnEditClicked?.Invoke(this, _EgItemData);
    }
}

