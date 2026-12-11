using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;
using EyetrackerGlasses.Core;

namespace EyetrackerGlasses.ViewModels;

public sealed class DeviceManagerPageViewModel : ViewModelBase
{
    private readonly AppConfig _config = AppConfig.GetInstance();
    private bool _isCompact = true;
    private bool _dialogOpen;

    public IReadOnlyList<EyetrackerDevice> Devices => _config.Devices.Devices;
    public bool IsEmpty => Devices.Count == 0;
    public bool IsCompact { get => _isCompact; set => SetProperty(ref _isCompact, value); }

    public ICommand GoHomeCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand AddDeviceCommand { get; }

    public DeviceManagerPageViewModel()
    {
        GoHomeCommand = new RelayCommand(() => IoC.Application.GoToPage(ApplicationPage.Main));
        AddDeviceCommand = new AsyncRelayCommand(() => EditDeviceAsync(null));
        EditCommand = new AsyncRelayParameterizedCommand(item =>
            item is EyetrackerDevice device ? EditDeviceAsync(device) : Task.CompletedTask);
        RemoveCommand = new AsyncRelayParameterizedCommand(item =>
            item is EyetrackerDevice device ? RemoveDeviceAsync(device) : Task.CompletedTask);
    }

    public void Reload()
    {
        _config.ReloadDevices();
        RefreshList();
    }

    private async Task EditDeviceAsync(EyetrackerDevice? current)
    {
        if (_dialogOpen)
            return;
        _dialogOpen = true;
        try
        {
            var result = await new AddOrEditDeviceDialog(current).ShowAsync();
            if (!result.HasValue || result.Value is not { } device)
                return;

            var updated = new EyetrackerDevices { Devices = [.. Devices] };
            if (current is null)
                updated.Devices.Add(device);
            else
            {
                int index = updated.Devices.IndexOf(current);
                if (index < 0)
                    return;
                updated.Devices[index] = device;
            }

            await SaveAsync(updated);
        }
        finally { _dialogOpen = false; }
    }

    private async Task RemoveDeviceAsync(EyetrackerDevice device)
    {
        if (_dialogOpen)
            return;
        _dialogOpen = true;
        try
        {
            string question = string.Format(AppResources.GetString("DeviceManagerDeleteConfirm",
                "Delete device “{0}”?"), device.HostName);
            if (await IoC.UI.ShowConfirmAsync(question, AppResources.GetString("DeviceManagerDelete", "Delete"),
                    AppResources.GetString("CancelText", "Cancel")) != MessageBoxResult.Yes)
                return;

            var updated = new EyetrackerDevices { Devices = [.. Devices] };
            if (updated.Devices.Remove(device))
                await SaveAsync(updated);
        }
        finally { _dialogOpen = false; }
    }

    private async Task SaveAsync(EyetrackerDevices updated)
    {
        if (!_config.SaveDevices(updated))
        {
            await IoC.UI.ShowMessageAsync(AppResources.GetString("DeviceManagerSaveError",
                "Could not save devices.xml."));
            return;
        }

        RefreshList();
    }

    private void RefreshList()
    {
        OnPropertyChanged(nameof(Devices));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
