using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace EyetrackerGlasses;

/// <summary>
/// Текстовый блок, который при нехватке места бесконечно и циклически
/// прокручивает текст (бегущая строка). Если текст помещается — ведёт себя как обычный TextBlock.
/// </summary>
public class MarqueeTextBlock : Control
{
    // ---------- Styled properties ----------

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, string?>(nameof(Text));

    /// <summary>Скорость прокрутки, px/сек. Отрицательное значение — движение вправо.</summary>
    public static readonly StyledProperty<double> SpeedProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, double>(nameof(Speed), 50d);

    /// <summary>Расстояние между концом текста и началом его повтора, px.</summary>
    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, double>(nameof(Gap), 40d);

    /// <summary>Останавливать прокрутку, пока курсор над контролом.</summary>
    public static readonly StyledProperty<bool> PauseOnPointerOverProperty =
        AvaloniaProperty.Register<MarqueeTextBlock, bool>(nameof(PauseOnPointerOver));

    // Шрифтовые свойства — те же, что у TextBlock (наследуются дочерними TextBlock'ами)
    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<MarqueeTextBlock>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<MarqueeTextBlock>();

    public static readonly StyledProperty<FontStyle> FontStyleProperty =
        TextElement.FontStyleProperty.AddOwner<MarqueeTextBlock>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<MarqueeTextBlock>();

    public static readonly StyledProperty<FontStretch> FontStretchProperty =
        TextElement.FontStretchProperty.AddOwner<MarqueeTextBlock>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MarqueeTextBlock>();

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Speed { get => GetValue(SpeedProperty); set => SetValue(SpeedProperty, value); }
    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public bool PauseOnPointerOver { get => GetValue(PauseOnPointerOverProperty); set => SetValue(PauseOnPointerOverProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontStyle FontStyle { get => GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStretch FontStretch { get => GetValue(FontStretchProperty); set => SetValue(FontStretchProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    // ---------- Внутреннее состояние ----------

    private readonly TextBlock _first = CreateTextBlock();
    private readonly TextBlock _second = CreateTextBlock();   // копия для бесшовного цикла
    private readonly TranslateTransform _translate = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();

    private TimeSpan _last;
    private double _offset;
    private double _textWidth;
    private bool _scrolling;

    static MarqueeTextBlock()
    {
        AffectsMeasure<MarqueeTextBlock>(TextProperty, GapProperty);
        ClipToBoundsProperty.OverrideDefaultValue<MarqueeTextBlock>(true);
    }

    public MarqueeTextBlock()
    {
        _first.RenderTransform = _translate;
        _second.RenderTransform = _translate;
        _second.IsVisible = false;

        LogicalChildren.Add(_first);
        LogicalChildren.Add(_second);
        VisualChildren.Add(_first);
        VisualChildren.Add(_second);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
    }

    private static TextBlock CreateTextBlock() => new()
    {
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.None,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
    };

    // ---------- Реакция на изменения ----------

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty)
        {
            _first.Text = Text;
            _second.Text = Text;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateAnimationState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _clock.Stop();
    }

    // ---------- Layout ----------

    protected override Size MeasureOverride(Size availableSize)
    {
        // Меряем текст без ограничения по ширине, чтобы узнать его полную длину
        _first.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        _textWidth = _first.DesiredSize.Width;

        var width = Math.Min(_textWidth, availableSize.Width);
        return new Size(width, _first.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _scrolling = _textWidth > finalSize.Width + 0.5;

        _first.Arrange(new Rect(0, 0, _textWidth, finalSize.Height));

        if (_scrolling)
        {
            _second.IsVisible = true;
            _second.Measure(new Size(double.PositiveInfinity, finalSize.Height));
            _second.Arrange(new Rect(_textWidth + Gap, 0, _textWidth, finalSize.Height));
        }
        else
        {
            _second.IsVisible = false;
        }

        UpdateAnimationState();
        return finalSize;
    }

    // ---------- Анимация ----------

    private void UpdateAnimationState()
    {
        if (_scrolling && this.GetVisualParent() is not null)
        {
            if (!_timer.IsEnabled)
            {
                _clock.Restart();
                _last = TimeSpan.Zero;
                _timer.Start();
            }
        }
        else
        {
            _timer.Stop();
            _clock.Stop();
            _offset = 0;
            _translate.X = 0;
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var dt = Math.Min((now - _last).TotalSeconds, 0.1); // защита от больших скачков (лаги, сон)
        _last = now;

        if (!_scrolling || (PauseOnPointerOver && IsPointerOver))
            return;

        var period = _textWidth + Gap;
        if (period <= 0)
            return;

        _offset = (_offset + dt * Speed) % period;
        if (_offset < 0)
            _offset += period;

        _translate.X = -_offset;
    }
}
