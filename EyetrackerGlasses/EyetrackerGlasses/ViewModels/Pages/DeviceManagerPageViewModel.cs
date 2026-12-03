using Avalonia.Data;
using EyetrackerGlasses.Core;
using EyetrackerGlasses.Dialogs;
using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace EyetrackerGlasses.ViewModels
{
    /// <summary>
    /// 
    /// </summary>
    public class DeviceManagerPageViewModel : ViewModelBase
    {
        #region Dependency Properties

        #endregion

        #region Protected Members

        #endregion

        #region Private Members

        #endregion

        #region Public Properties

        #endregion

        #region MVVM Properties

        private EyetrackerDevices _EgDevices;

        public EyetrackerDevices EgDevices
        {
            get { return _EgDevices; } 
            set 
            { 
                _EgDevices = value;
                OnPropertyChanged();
            }
        }

        #endregion

        #region Public Commands
        public ICommand GoHomeCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand AddDeviceCommand { get; }

        #endregion

        #region Public Events

        #endregion

        #region Constructor

        /// <summary>
        /// Default constructor
        /// </summary>
        public DeviceManagerPageViewModel()
        {
            GoHomeCommand = new RelayCommand(() => IoC.Application.GoToPage(ApplicationPage.Main));
            RemoveCommand = new AsyncRelayParameterizedCommand(RemoveCommandActionAsync);
            EditCommand = new AsyncRelayParameterizedCommand(EditCommandActionAsync);
            AddDeviceCommand = new AsyncRelayCommand(AddDeviceCommandActionAsync);
            EgDevices = AppConfig.GetInstance().Devices;
        }

        #endregion

        #region Private Callbacks

        #endregion

        #region Command Methods

        private async Task RemoveCommandActionAsync(object? arg)
        {
            if(arg is EyetrackerDevice dev)
            {

            }
        }

        private async Task EditCommandActionAsync(object? arg)
        {
            if (arg is EyetrackerDevice dev)
            {
                AddOrEditDeviceDialog dialog = new AddOrEditDeviceDialog(dev);
                Optional<EyetrackerDevice> res = await dialog.ShowAsync();
                if (res.Value != null)
                {
                    
                }
                else
                {
                    
                }

            }
        }

        private async Task AddDeviceCommandActionAsync()
        {
            AddOrEditDeviceDialog dialog = new AddOrEditDeviceDialog();
            Optional<EyetrackerDevice> res = await dialog.ShowAsync();
            if (res.Value != null)
            {

            }
            else
            {

            }
        }

        #endregion

        #region Public Methods

        #endregion

        #region Private Methods

        #endregion
    }
}
