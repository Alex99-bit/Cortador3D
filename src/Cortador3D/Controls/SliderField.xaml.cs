using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cortador3D.Controls;

public partial class SliderField : UserControl
{
    public SliderField()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SliderField),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged, CoerceValue));

    public static readonly DependencyProperty ValueTextProperty = DependencyProperty.Register(
        nameof(ValueText), typeof(string), typeof(SliderField), new PropertyMetadata("0"));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SliderField), new PropertyMetadata(""));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(SliderField), new PropertyMetadata(""));
    public static readonly DependencyProperty TooltipProperty = DependencyProperty.Register(nameof(Tooltip), typeof(string), typeof(SliderField), new PropertyMetadata(null));
    public static readonly DependencyProperty MinProperty = DependencyProperty.Register(nameof(Min), typeof(double), typeof(SliderField), new PropertyMetadata(0.0));
    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(nameof(Max), typeof(double), typeof(SliderField), new PropertyMetadata(100.0));
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(nameof(Step), typeof(double), typeof(SliderField), new PropertyMetadata(1.0));
    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(nameof(Decimals), typeof(int), typeof(SliderField), new PropertyMetadata(0, OnFormatChanged));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string ValueText { get => (string)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string? Tooltip { get => (string?)GetValue(TooltipProperty); set => SetValue(TooltipProperty, value); }
    public double Min { get => (double)GetValue(MinProperty); set => SetValue(MinProperty, value); }
    public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }

    private static object CoerceValue(DependencyObject d, object baseValue)
    {
        var c = (SliderField)d;
        double v = (double)baseValue;
        if (double.IsNaN(v)) return c.Min;
        v = Math.Clamp(v, c.Min, c.Max);
        if (c.Step > 0)
        {
            v = c.Min + Math.Round((v - c.Min) / c.Step) * c.Step;
            v = Math.Clamp(v, c.Min, c.Max);
        }
        return Math.Round(v, 6);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var c = (SliderField)d;
        c.ValueText = Format((double)e.NewValue, c.Decimals);
    }

    private static void OnFormatChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var c = (SliderField)d;
        c.ValueText = Format(c.Value, c.Decimals);
    }

    private static string Format(double v, int decimals) => v.ToString("F" + Math.Clamp(decimals, 0, 4), CultureInfo.CurrentCulture);

    private void CommitText()
    {
        var text = ValueBox.Text?.Trim() ?? "";
        text = text.Replace(" ", "");
        double parsed;
        var style = NumberStyles.Float;
        var culture = CultureInfo.CurrentCulture;
        if (!double.TryParse(text, style, culture, out parsed))
        {
            // Accept both comma and dot as decimal separator regardless of the system locale.
            if (!double.TryParse(text.Replace(',', '.'), style, CultureInfo.InvariantCulture, out parsed))
            {
                ValueText = Format(Value, Decimals);
                return;
            }
        }
        Value = parsed; // coercion clamps + snaps
        ValueText = Format(Value, Decimals);
    }

    private void ValueBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitText();
            ValueBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ValueText = Format(Value, Decimals);
            ValueBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            Value = Value + Step; e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            Value = Value - Step; e.Handled = true;
        }
    }

    private void ValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitText();
    private void ValueBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ValueBox.SelectAll();
}
