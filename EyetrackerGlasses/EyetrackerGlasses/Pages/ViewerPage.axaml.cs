using Avalonia.Controls;
using EyetrackerGlasses.ViewModels;

namespace EyetrackerGlasses;

public partial class ViewerPage : BasePage<ViewerPageViewModel>
{
    public ViewerPage() : this(null) { }

    public ViewerPage(ViewerPageViewModel? specificViewModel) : base(specificViewModel)
    {
        InitializeComponent();
    }

    protected override void OnPageLoaded()
    {
        base.OnPageLoaded();
        ViewModel.SetStorage(TopLevel.GetTopLevel(this)?.StorageProvider);
    }

    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs args) =>
        ViewModel.UpdateWidth(args.NewSize.Width);
}

