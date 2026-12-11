using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaDialogs.Views;

namespace EyetrackerGlasses;

public partial class AddOrEditDeviceDialog : BaseDialog<EyetrackerDevice>
{
    public static Func<Uri, string?>? ResolveDocumentPath { get; set; }
    public static Func<string, Uri?>? GetPickerFolderUri { get; set; }

    private readonly ObservableCollection<string> _models;
    private readonly TextBox[] _required;
    private TopLevel? _topLevel;
    private IInputPane? _inputPane;
    private bool _importing;

    public AddOrEditDeviceDialog() : this(null) { }

    public AddOrEditDeviceDialog(EyetrackerDevice? device)
    {
        InitializeComponent();
        HostnameTextBox.Text = device?.HostName;
        GroupTextBox.Text = device?.GroupLSL;
        UserTextBox.Text = device?.UserLSL;
        SshUserTextBox.Text = device?.UsernameSSH ?? "mdmuser";
        SshPasswordTextBox.Text = device?.PassSSH ?? "mdm";
        TitleText.Text = device is null
            ? AppResources.GetString("DeviceManagerAddDevice", "Add device")
            : AppResources.GetString("DeviceManagerEditDevice", "Edit device");

        _models = new ObservableCollection<string>(device?.AiModels ?? []);
        ModelsList.ItemsSource = _models;
        NoModelsText.IsVisible = _models.Count == 0;
        _models.CollectionChanged += (_, _) => NoModelsText.IsVisible = _models.Count == 0;

        _required = [HostnameTextBox, GroupTextBox, UserTextBox, SshUserTextBox, SshPasswordTextBox];
        foreach (var field in _required)
            field.TextChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(field.Text))
                    field.Classes.Remove("requiredMissing");
                RequiredError.IsVisible = _required.Any(input => input.Classes.Contains("requiredMissing"));
            };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is null)
            return;
        _topLevel.SizeChanged += TopLevelSizeChanged;
        _inputPane = _topLevel.InputPane;
        if (_inputPane is not null)
            _inputPane.StateChanged += InputPaneStateChanged;
        ResizeDialog(_topLevel.Bounds.Width, _topLevel.Bounds.Height, _inputPane?.OccludedRect ?? default);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null)
            _topLevel.SizeChanged -= TopLevelSizeChanged;
        _topLevel = null;
        if (_inputPane is not null)
            _inputPane.StateChanged -= InputPaneStateChanged;
        _inputPane = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void TopLevelSizeChanged(object? sender, SizeChangedEventArgs e) =>
        ResizeDialog(e.NewSize.Width, e.NewSize.Height, _inputPane?.OccludedRect ?? default);

    private void InputPaneStateChanged(object? sender, InputPaneStateEventArgs e)
    {
        if (_topLevel is { } top)
            ResizeDialog(top.Bounds.Width, top.Bounds.Height, e.EndRect);
    }

    private void ResizeDialog(double width, double height, Rect keyboard)
    {
        bool singleView = Avalonia.Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime or IActivityApplicationLifetime;
        if (width > 4)
            Width = singleView ? width - 4 : Math.Min(600, width - 24);
        double keyboardHeight = singleView && keyboard.Height > 0
            ? Math.Clamp(height - keyboard.Top, 0, Math.Min(keyboard.Height, height))
            : 0;
        Margin = new Thickness(0, 0, 0, keyboardHeight);
        if (height > 24)
            Height = singleView ? Math.Max(1, height - 4 - keyboardHeight) : Math.Min(650, height - 24);

        LslFields.Columns = SshFields.Columns = Width < 490 ? 1 : 2;
        CloseButton.Content = singleView ? "fa-solid fa-arrow-left" : "fa-solid fa-xmark";
    }

    private void TogglePasswordClicked(object? sender, RoutedEventArgs e)
    {
        SshPasswordTextBox.RevealPassword = !SshPasswordTextBox.RevealPassword;
        if (sender is Button button)
        {
            bool shown = SshPasswordTextBox.RevealPassword;
            button.Content = shown ? "fa-solid fa-eye-slash" : "fa-solid fa-eye";
            string label = shown
                ? AppResources.GetString("DeviceManagerHidePassword", "Hide password")
                : AppResources.GetString("DeviceManagerShowPassword", "Show password");
            ToolTip.SetTip(button, label);
            AutomationProperties.SetName(button, label);
        }
    }

    private void RemoveModelClicked(object? sender, RoutedEventArgs e)
    {
        if (!_importing && sender is Button { Tag: string model })
            _models.Remove(model);
    }

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        if (!_importing)
            Close(null);
    }

    private void SaveClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing)
            return;

        TextBox? firstMissing = null;
        foreach (var field in _required)
        {
            bool missing = string.IsNullOrWhiteSpace(field.Text);
            field.Classes.Set("requiredMissing", missing);
            if (missing)
                firstMissing ??= field;
        }

        RequiredError.IsVisible = firstMissing is not null;
        if (firstMissing is not null)
        {
            firstMissing.BringIntoView();
            firstMissing.Focus();
            return;
        }

        Close(new EyetrackerDevice
        {
            HostName = HostnameTextBox.Text!.Trim(),
            GroupLSL = GroupTextBox.Text!.Trim(),
            UserLSL = UserTextBox.Text!.Trim(),
            UsernameSSH = SshUserTextBox.Text!.Trim(),
            PassSSH = SshPasswordTextBox.Text!,
            AiModels = [.. _models]
        });
    }

    private async void AddModelClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing || _topLevel?.StorageProvider is not { CanOpen: true } storage)
            return;

        SetImporting(true);
        ModelError.IsVisible = false;
        try
        {
            string aiDirectory = AppConfig.GetInstance().AiDirectoryPath;
            Uri? folderUri = GetPickerFolderUri?.Invoke(aiDirectory);
            using var suggested = folderUri is null
                ? await storage.TryGetFolderFromPathAsync(aiDirectory)
                : await storage.TryGetFolderFromPathAsync(folderUri);
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = AppResources.GetString("DeviceManagerChooseModel", "Choose model XML"),
                SuggestedStartLocation = suggested,
                FileTypeFilter = [new FilePickerFileType("XML") { Patterns = ["*.xml"], MimeTypes = ["application/xml", "text/xml"] }]
            });
            if (files.Count == 0 || _topLevel is null)
                return;

            using var xml = files[0];
            XDocument metadata;
            await using (var stream = await xml.OpenReadAsync())
                metadata = await DeviceModelImport.ReadXmlAsync(stream);
            string name = DeviceModelImport.Validate(metadata);
            if (_models.Contains(name, StringComparer.OrdinalIgnoreCase))
                return;

            await using var modelStream = await OpenModelAsync(storage, xml, metadata, name);
            if (_topLevel is null)
                return;
            if (modelStream is null)
            {
                ShowModelError(string.Format(AppResources.GetString("DeviceManagerMissingModel",
                    "The file {0} must be in the same folder as the XML."), name));
                return;
            }

            await DeviceModelImport.InstallAsync(aiDirectory, metadata, name, modelStream);
            _models.Add(name);
        }
        catch (XmlException)
        {
            ShowModelError(AppResources.GetString("DeviceManagerInvalidModelXml",
                "Invalid model XML. Expected an AiModelParams document with valid values."));
        }
        catch (Exception error)
        {
            ShowModelError(error.Message);
        }
        finally { SetImporting(false); }
    }

    private static async Task<Stream?> OpenModelAsync(IStorageProvider storage, IStorageFile xml,
        XDocument metadata, string name)
    {
        string? xmlPath = xml.TryGetLocalPath() ?? ResolveDocumentPath?.Invoke(xml.Path);
        if (xmlPath is not null)
        {
            string modelPath = Path.Combine(Path.GetDirectoryName(xmlPath)!, name);
            return File.Exists(modelPath) ? File.OpenRead(modelPath) : null;
        }

        if (!OperatingSystem.IsAndroid())
        {
            using var parent = await xml.GetParentAsync();
            using var adjacent = parent is null ? null : await parent.GetFileAsync(name);
            return adjacent is null ? null : await adjacent.OpenReadAsync();
        }

        // Android may grant access only to the chosen document. A folder picker grants access to its siblings.
        if (!storage.CanPickFolder)
            return null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = AppResources.GetString("DeviceManagerChooseModelFolder", "Choose the folder containing the XML and MNN files")
        });
        if (folders.Count == 0)
            return null;
        using var folder = folders[0];
        using var siblingXml = await folder.GetFileAsync(xml.Name);
        if (siblingXml is null)
            return null;

        await using var siblingStream = await siblingXml.OpenReadAsync();
        var sibling = await DeviceModelImport.ReadXmlAsync(siblingStream);
        if (!XNode.DeepEquals(metadata.Root, sibling.Root))
            return null;

        using var model = await folder.GetFileAsync(name);
        return model is null ? null : await model.OpenReadAsync();
    }

    private void SetImporting(bool importing)
    {
        _importing = importing;
        SaveButton.IsEnabled = CancelButton.IsEnabled = CloseButton.IsEnabled =
            AddModelButton.IsEnabled = ModelsList.IsEnabled = !importing;
    }

    private void ShowModelError(string message)
    {
        ModelError.Text = message;
        ModelError.IsVisible = true;
        ModelError.BringIntoView();
    }
}
