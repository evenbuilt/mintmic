using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MintMic.UI;

public enum Unit { Signed, SignedDb, Db, Hz, Ms, Percent, Ratio, Q }

/// <summary>
/// A named slider with its value written out. Frequencies and times move in even steps to the ear (logarithmic),
/// and every value lands on a round number.
/// </summary>
public sealed class ParamSlider : UserControl
{
    readonly TextBlock _label = new(), _value = new(), _hint = new();
    readonly Slider _slider = new();
    double _min, _max = 1, _step = 1;
    bool _log, _setting;

    /// <summary>The person moved it. Not raised by <see cref="Set"/>.</summary>
    public event Action<double>? Moved;

    public ParamSlider()
    {
        Focusable = false;
        _label.SetResourceReference(StyleProperty, "Field.Label");
        _value.SetResourceReference(StyleProperty, "Field.Value");
        _hint.SetResourceReference(StyleProperty, "Field.Hint");
        _hint.Visibility = Visibility.Collapsed;
        _slider.SetResourceReference(StyleProperty, "Slider.Line");
        _slider.Margin = new Thickness(-12, 2, -12, 0);
        _slider.ValueChanged += (_, e) =>
        {
            Show();
            if (!_setting) Moved?.Invoke(Value);
        };
        var top = new Grid { Height = 20 };
        top.Children.Add(_label);
        top.Children.Add(_value);
        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(_hint);
        all.Children.Add(_slider);
        Content = all;
    }

    public string Label { get => _label.Text; set { _label.Text = value; AutomationProperties.SetName(_slider, value); } }

    /// <summary>One plain line under the name.</summary>
    public string Hint
    {
        get => _hint.Text;
        set { _hint.Text = value; _hint.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
    }

    public Unit Unit { get; set; }
    public double Min { get => _min; set { _min = value; Range(); } }
    public double Max { get => _max; set { _max = value; Range(); } }
    public double Step { get => _step; set { _step = value; Range(); } }
    public bool Log { get => _log; set { _log = value; Range(); } }

    /// <summary>Overrides the written value, for sliders whose steps have names.</summary>
    public Func<double, string>? Format { get; set; }

    public bool Steps { set => _slider.TickPlacement = value ? System.Windows.Controls.Primitives.TickPlacement.TopLeft : System.Windows.Controls.Primitives.TickPlacement.None; }

    void Range()
    {
        if (_max <= _min || _log && _min <= 0) return;
        _setting = true;
        (_slider.Minimum, _slider.Maximum) = _log ? (0, 1) : (_min, _max);
        _slider.IsSnapToTickEnabled = !_log;
        _slider.TickFrequency = _log ? 0.01 : _step;
        _slider.SmallChange = _log ? 0.01 : _step;
        _slider.LargeChange = _log ? 0.1 : Math.Max(_step, (_max - _min) / 10);
        _setting = false;
    }

    public double Value => _log
        ? Math.Clamp(Math.Round(_min * Math.Pow(_max / _min, _slider.Value) / _step) * _step, _min, _max)
        : Math.Round(_slider.Value / _step) * _step;

    public void Set(double value)
    {
        // Leave the thumb alone when it already says this, or it would fight the person dragging it.
        if (Math.Abs(Value - value) < _step * 0.01) { Show(); return; }
        _setting = true;
        _slider.Value = _log ? Math.Log(Math.Clamp(value, _min, _max) / _min) / Math.Log(_max / _min) : value;
        _setting = false;
        Show();
    }

    void Show() => _value.Text = Format?.Invoke(Value) ?? Text(Value, Unit);

    public static string Text(double v, Unit unit)
    {
        var inv = CultureInfo.InvariantCulture;
        string Sign(string format) => Math.Abs(v) < 0.05 ? "0" : v.ToString($"+{format};−{format}", inv);
        string Minus(string format) => v.ToString($"{format};−{format}", inv);
        return unit switch
        {
            Unit.Signed => Sign("0.#"),
            Unit.SignedDb => Sign("0.#") + " dB",
            Unit.Db => Minus("0.#") + " dB",
            Unit.Hz => v >= 1000 ? (v / 1000).ToString("0.##", inv) + " kHz" : v.ToString("0", inv) + " Hz",
            Unit.Ms => v >= 1000 ? (v / 1000).ToString("0.##", inv) + " s" : v.ToString("0.#", inv) + " ms",
            Unit.Percent => v.ToString("0", inv) + "%",
            Unit.Ratio => v.ToString("0.#", inv) + ":1",
            _ => v.ToString("0.0#", inv),
        };
    }
}
