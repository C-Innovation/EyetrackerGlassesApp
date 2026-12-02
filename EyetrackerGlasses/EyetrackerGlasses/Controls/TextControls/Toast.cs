using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Threading;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace EyetrackerGlasses;

/// <summary>Откуда выезжает сообщение.</summary>
public enum ToastDirection
{
    Left,
    Right,
    Top,
    Bottom
}

/// <summary>
/// Всплывающее на время сообщение. Разместите его поверх содержимого (например, в Grid
/// последним элементом) и вызывайте <see cref="ShowAsync"/>.
/// Клик по сообщению скрывает его досрочно.
/// </summary>
public class Toast : Border
{
    // ---------- Свойства шрифта/текста (наследуются дочерним TextBlock) ----------
    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<Toast>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<Toast>();

    public static readonly StyledProperty<FontStyle> FontStyleProperty =
        TextElement.FontStyleProperty.AddOwner<Toast>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<Toast>();

    public static readonly StyledProperty<FontStretch> FontStretchProperty =
        TextElement.FontStretchProperty.AddOwner<Toast>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<Toast>();

    public static readonly StyledProperty<string?> TextProperty =
        TextBlock.TextProperty.AddOwner<Toast>();

    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        TextBlock.TextWrappingProperty.AddOwner<Toast>();

    public static readonly StyledProperty<TextAlignment> TextAlignmentProperty =
        TextBlock.TextAlignmentProperty.AddOwner<Toast>();

    // ---------- Поведение ----------
    public static readonly StyledProperty<ToastDirection> DirectionProperty =
        AvaloniaProperty.Register<Toast, ToastDirection>(nameof(Direction), ToastDirection.Bottom);

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<Toast, TimeSpan>(nameof(Duration), TimeSpan.FromSeconds(3));

    public static readonly StyledProperty<TimeSpan> AnimationDurationProperty =
        AvaloniaProperty.Register<Toast, TimeSpan>(nameof(AnimationDuration), TimeSpan.FromMilliseconds(300));

    /// <summary>Автоматически выставлять Horizontal/VerticalAlignment по направлению.</summary>
    public static readonly StyledProperty<bool> AutoAlignProperty =
        AvaloniaProperty.Register<Toast, bool>(nameof(AutoAlign), true);

    static Toast()
    {
        // Значения по умолчанию
        BackgroundProperty.OverrideDefaultValue<Toast>(new SolidColorBrush(Color.Parse("#F0323232")));
        ForegroundProperty.OverrideDefaultValue<Toast>(Brushes.White);
        CornerRadiusProperty.OverrideDefaultValue<Toast>(new CornerRadius(8));
        PaddingProperty.OverrideDefaultValue<Toast>(new Thickness(16, 10));
        MarginProperty.OverrideDefaultValue<Toast>(new Thickness(16));
        MaxWidthProperty.OverrideDefaultValue<Toast>(420);
        IsVisibleProperty.OverrideDefaultValue<Toast>(false);
        CursorProperty.OverrideDefaultValue<Toast>(new Cursor(StandardCursorType.Hand));
        TextWrappingProperty.OverrideDefaultValue<Toast>(TextWrapping.Wrap);
    }

    private readonly TextBlock _textBlock = new();
    private readonly TranslateTransform _translate = new();
    private CancellationTokenSource? _session; // текущий показ (отменяется при новом показе)
    private CancellationTokenSource? _wait;    // ожидание (отменяется кликом)

    public Toast()
    {
        Child = _textBlock;
        RenderTransform = _translate;
        Opacity = 0;
    }

    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontStyle FontStyle { get => GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStretch FontStretch { get => GetValue(FontStretchProperty); set => SetValue(FontStretchProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public TextWrapping TextWrapping { get => GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }
    public TextAlignment TextAlignment { get => GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }

    public ToastDirection Direction { get => GetValue(DirectionProperty); set => SetValue(DirectionProperty, value); }
    public TimeSpan Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public TimeSpan AnimationDuration { get => GetValue(AnimationDurationProperty); set => SetValue(AnimationDurationProperty, value); }
    public bool AutoAlign { get => GetValue(AutoAlignProperty); set => SetValue(AutoAlignProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty) _textBlock.Text = Text;
        else if (change.Property == TextWrappingProperty) _textBlock.TextWrapping = TextWrapping;
        else if (change.Property == TextAlignmentProperty) _textBlock.TextAlignment = TextAlignment;
    }

    /// <summary>
    /// Показывает сообщение. Не блокирует UI: можно вызывать без await
    /// (<c>_ = toast.ShowAsync("...")</c>) или дождаться полного скрытия через await.
    /// Новый вызов во время показа заменяет текущее сообщение.
    /// </summary>
    public async Task ShowAsync(string? text = null, TimeSpan? duration = null, ToastDirection? direction = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => ShowAsync(text, duration, direction));
            return;
        }

        // Прерываем предыдущий показ, если он ещё идёт
        if (Parent is null)
            throw new InvalidOperationException(
                "Toast должен быть добавлен в визуальное дерево (например, в Grid) до вызова ShowAsync. " +
                "Либо используйте Toast.ShowAsync(Panel host, ...).");

        _session?.Cancel();

        var session = new CancellationTokenSource();
        var wait = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        _session = session;
        _wait = wait;

        if (text is not null) Text = text;
        if (direction is not null) Direction = direction.Value;
        var time = duration ?? Duration;

        ApplyAlignment();

        // Делаем видимым (прозрачным) и измеряем, чтобы знать расстояние для выезда
        Opacity = 0;
        IsVisible = true;
        UpdateLayout();

        try
        {
            await AnimateAsync(show: true, session.Token);
            if (session.IsCancellationRequested) return;

            try { await Task.Delay(time, wait.Token); }
            catch (OperationCanceledException) { /* клик — скрываем досрочно */ }

            if (session.IsCancellationRequested) return; // заменено новым сообщением

            await AnimateAsync(show: false, session.Token);
        }
        catch (OperationCanceledException)
        {
            // заменено новым сообщением
        }
        finally
        {
            if (ReferenceEquals(_session, session))
            {
                IsVisible = false;
                _session = null;
                _wait = null;
            }
            wait.Dispose();
            session.Dispose();
        }
    }

    /// <summary>
    /// Создаёт Toast, добавляет его в <paramref name="host"/> (например, корневой Grid окна),
    /// показывает и после скрытия удаляет из host. Настройки шрифта и т.п. задаются в <paramref name="configure"/>.
    /// </summary>
    public static async Task ShowAsync(Panel host, string? text, Action<Toast>? configure = null,
        TimeSpan? duration = null, ToastDirection? direction = null)
    {
        var toast = new Toast { Text = text };
        configure?.Invoke(toast);

        host.Children.Add(toast);
        try { await toast.ShowAsync(null, duration, direction); }
        finally { host.Children.Remove(toast); }
    }

    /// <summary>Досрочно скрыть сообщение (с анимацией).</summary>
    public void Dismiss() => _wait?.Cancel();

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Dismiss();
        e.Handled = true;
    }

    private void ApplyAlignment()
    {
        if (!AutoAlign) return;

        (HorizontalAlignment, VerticalAlignment) = Direction switch
        {
            ToastDirection.Left => (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Center),
            ToastDirection.Right => (Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Center),
            ToastDirection.Top => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Top),
            _ => (Avalonia.Layout.HorizontalAlignment.Center, Avalonia.Layout.VerticalAlignment.Bottom),
        };
    }

    private async Task AnimateAsync(bool show, CancellationToken token)
    {
        // Смещение «за край» контейнера
        var (dx, dy) = Direction switch
        {
            ToastDirection.Left => (-(Bounds.Width + Margin.Left), 0.0),
            ToastDirection.Right => (Bounds.Width + Margin.Right, 0.0),
            ToastDirection.Top => (0.0, -(Bounds.Height + Margin.Top)),
            _ => (0.0, Bounds.Height + Margin.Bottom),
        };

        var total = AnimationDuration.TotalMilliseconds;
        var sw = Stopwatch.StartNew();

        while (true)
        {
            token.ThrowIfCancellationRequested();

            var t = total <= 0 ? 1.0 : Math.Min(1.0, sw.Elapsed.TotalMilliseconds / total);

            // k: 1 = полностью за краем/прозрачно, 0 = на месте
            var k = show
                ? Math.Pow(1 - t, 3)        // ease-out при показе
                : Math.Pow(t, 3);           // ease-in при скрытии

            _translate.X = dx * k;
            _translate.Y = dy * k;
            Opacity = 1 - k;

            if (t >= 1.0) break;
            await Task.Delay(16, token);
        }
    }
}

