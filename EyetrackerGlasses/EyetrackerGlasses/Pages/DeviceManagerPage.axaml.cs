using EyetrackerGlasses.ViewModels;

namespace EyetrackerGlasses;

public partial class DeviceManagerPage : BasePage<DeviceManagerPageViewModel>
{
    public DeviceManagerPage() : this(null) { }

    public DeviceManagerPage(DeviceManagerPageViewModel? viewModel) : base(viewModel)
    {
        InitializeComponent();
        SizeChanged += (_, args) => ViewModel.IsCompact = args.NewSize.Width < 520;
    }

    protected override void OnPageLoaded()
    {
        base.OnPageLoaded();
        ViewModel.Reload();
    }
}
