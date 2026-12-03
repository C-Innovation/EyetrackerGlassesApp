using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using System;
using System.Text.Json;
using System.Windows.Input;

namespace EyetrackerGlasses;

public partial class AiModelNameItem : UserControl
{
    #region Styled Properties

    public static readonly StyledProperty<ICommand?> RemoveCommandProperty =
        AvaloniaProperty.Register<AiModelNameItem, ICommand?>(nameof(RemoveCommand));

    public ICommand? RemoveCommand
    {
        get => GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public static readonly StyledProperty<string> HeaderProperty =
        AvaloniaProperty.Register<AiModelNameItem, string>(nameof(Header), defaultValue: string.Empty);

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
        }

        base.OnPropertyChanged(change);

    }

    #endregion

    #region Private Members


    #endregion

    #region Public Events

    public event EventHandler<string> OnRemoveClicked;

    #endregion

    public AiModelNameItem()
    {

        InitializeComponent();
    }

    public AiModelNameItem(string header)
    {

        InitializeComponent();
        this.SetValue(AiModelNameItem.HeaderProperty, header);
    }

    private void RemoveButton_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var command = RemoveCommand;
        if (command?.CanExecute(Header) == true)
            command.Execute(Header);

        OnRemoveClicked?.Invoke(this, Header);
    }


}

