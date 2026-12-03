using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using System.Windows.Input;

namespace EyetrackerGlasses;

public partial class EgDeviceList : UserControl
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

    public static readonly StyledProperty<ICommand?> EditCommandProperty =
        AvaloniaProperty.Register<EgDeviceItem, ICommand?>(nameof(EditCommand));

    public ICommand? EditCommand
    {
        get => GetValue(EditCommandProperty);
        set => SetValue(EditCommandProperty, value);
    }

    public string Header
    {
        get { return (string)GetValue(HeaderProperty); }
        set { SetValue(HeaderProperty, value); }
    }

    public static readonly StyledProperty<EyetrackerDevices> DevicesListProperty =
        AvaloniaProperty.Register<EgDeviceItem, EyetrackerDevices>(nameof(DevicesList), defaultValue: new EyetrackerDevices());

    public EyetrackerDevices DevicesList
    {
        get { return (EyetrackerDevices)GetValue(DevicesListProperty); }
        set { SetValue(DevicesListProperty, value); }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change == null) return;

        if (change.Property == HeaderProperty)
        {
            //HeaderTextBlock.Text = (string)change.NewValue;
            //_EgItemData?.Name = (string)change.NewValue;
        }
        else if (change.Property == DevicesListProperty)
        {
            foreach(var child in DevisesListStackPanel.Children)
            {
                if(child is EgDeviceItem item)
                {
                    item.OnRemoveClicked -= EgDeviceItem_OnRemoveClicked;
                    item.OnEditClicked -= EgDeviceItem_OnEditClicked;
                }
            }
            DevisesListStackPanel.Children.Clear();
            foreach (EyetrackerDevice device in ((EyetrackerDevices)change.NewValue).Devices)
            {
                if (device != null)
                {
                    EgDeviceItem item = new EgDeviceItem(device);
                    item.OnRemoveClicked += EgDeviceItem_OnRemoveClicked;
                    item.OnEditClicked += EgDeviceItem_OnEditClicked;
                    DevisesListStackPanel.Children.Add(item);
                }
            }
        }

        base.OnPropertyChanged(change);

    }

    



    #endregion
    public EgDeviceList()
    {
        InitializeComponent();
    }

    private void EgDeviceItem_OnRemoveClicked(object? sender, EyetrackerDevice e)
    {
        var command = RemoveCommand;
        if (command?.CanExecute(e) == true)
            command.Execute(e);
    }

    private void EgDeviceItem_OnEditClicked(object? sender, EyetrackerDevice e)
    {
        var command = EditCommand;
        if (command?.CanExecute(e) == true)
            command.Execute(e);
    }
}