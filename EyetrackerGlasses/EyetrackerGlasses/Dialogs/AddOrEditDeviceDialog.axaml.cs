using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using AvaloniaDialogs.Views;

namespace EyetrackerGlasses;

public partial class AddOrEditDeviceDialog : BaseDialog<EyetrackerDevice>
{
    public AddOrEditDeviceDialog()
    {
        InitializeComponent();
        YesButton.Click += YesButton_Click;
        NoButton.Click += NoButton_Click;
    }

    public AddOrEditDeviceDialog(EyetrackerDevice dev)
    {
        InitializeComponent();
        HostnameTextBox.Text = dev.HostName;
        GroupTextBox.Text = dev.GroupLSL;
        UserTextBox.Text = dev.UserLSL;
        foreach(var model in dev.AiModels)
        {
            AiModelNameItem modelItem = new AiModelNameItem(model);
            modelItem.OnRemoveClicked += AiModelItem_OnRemoveClicked;
            ModelsStackPanel.Children.Add(modelItem);
        }
        YesButton.Click += YesButton_Click;
        NoButton.Click += NoButton_Click;
    }

    private void AiModelItem_OnRemoveClicked(object? sender, string e)
    {
        throw new System.NotImplementedException();
    }

    private void NoButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Close(null);
    }

    private void YesButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        EyetrackerDevice dev = new EyetrackerDevice()
        {
            HostName = HostnameTextBox.Text,
            GroupLSL = GroupTextBox.Text,
            UserLSL = UserTextBox.Text,
        };
        Close(dev);
    }
}