using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using MintMic.Audio;
using MintMic.UI;

namespace MintMic.Views;

/// <summary>One mic in the "which one hears you best" list.</summary>
public sealed class MicRow : INotifyPropertyChanged
{
    readonly double _meterWidth;
    double _level;
    bool _isBest;
    string? _status;

    public MicRow(MicInfo mic, double meterWidth)
    {
        Mic = mic;
        _meterWidth = meterWidth;
    }

    public MicInfo Mic { get; }
    public string Name => Mic.Name;
    public Geometry Icon => Mic.Kind == MicKind.Headset ? Icons.Headphones : Icons.Mic;

    /// <summary>Set when the mic can't be used, for example "Muted in Windows".</summary>
    public string? Status
    {
        get => _status;
        set { _status = value; Changed(); Changed(nameof(IsUsable)); Changed(nameof(Detail)); }
    }

    public bool IsUsable => _status is null;

    public bool IsBest
    {
        get => _isBest;
        set { if (_isBest == value) return; _isBest = value; Changed(); Changed(nameof(Detail)); }
    }

    public string Detail => _status ?? (_isBest ? "Hears you best" : Mic.Detail);

    /// <summary>Display level 0..1, smoothed by the caller.</summary>
    public double Level
    {
        get => _level;
        set
        {
            if (Math.Abs(value - _level) < 0.003) return;
            _level = value;
            Changed(nameof(MeterWidth));
        }
    }

    public double MeterWidth => Math.Round(_meterWidth * _level);

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
