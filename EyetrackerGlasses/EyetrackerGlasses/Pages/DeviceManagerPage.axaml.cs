using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using EyetrackerGlasses.ViewModels;

namespace EyetrackerGlasses;

public partial class DeviceManagerPage : BasePage<DeviceManagerPageViewModel>
{
    public DeviceManagerPage() : this(null)
    {

    }
    public DeviceManagerPage(DeviceManagerPageViewModel? specificViewModel) : base(specificViewModel)
    {
        InitializeComponent();
    }
}