using Avalonia.Controls;
using EyetrackerGlasses.ViewModels;

namespace EyetrackerGlasses
{
    public partial class RegistrationPage : BasePage<RegistrationPageViewModel>
    {
        public RegistrationPage() : this(null)
        {
            
        }
        public RegistrationPage(RegistrationPageViewModel? specificViewModel) : base(specificViewModel)
        {
            InitializeComponent();
        }

        private void OnPageLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            ViewModel.UpdateWorkspaceLayout(e.NewSize.Width, e.NewSize.Height);
        }
    }
}