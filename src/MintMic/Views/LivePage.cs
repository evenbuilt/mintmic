using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Diagnostics;
using MintMic.UI;

namespace MintMic.Views;

/// <summary>What Dashboard and Sound share: following the mic, the sound and the four simple sliders.</summary>
public abstract class LivePage : ScreenBase, ILivePage
{
    protected bool Shown { get; private set; }

    /// <summary>True while the page is setting its own controls, so they don't act on it.</summary>
    protected bool Syncing { get; set; }

    protected SoundDesk Desk => Flow.Core.Desk;
    protected MicSettings? Mic => Flow.Settings.Current;
    protected MicListener? Output { get; private set; }
    protected DiagCapture? Input { get; private set; }

    readonly DispatcherTimer _second;
    int _listening, _lostFor;
    bool _opening;

    protected LivePage(Flow flow) : base(flow)
    {
        _second = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _second.Tick += (_, _) =>
        {
            // Changing the mic's settings in Windows ends every open recording; pick it up again.
            bool lost = Output is not { IsHealthy: true } && Flow.Mic is not null && !_opening;
            _lostFor = lost ? _lostFor + 1 : 0;
            if (_lostFor >= 2)
            {
                _lostFor = 0;
                Listen();
            }
            EverySecond();
        };
    }

    public abstract Page Page { get; }

    /// <summary>Everything on the page, from settings. Leaves for the first screen when no mic is tuned.</summary>
    public virtual void Reload()
    {
        ShowState();
        ShowSound();
    }

    /// <summary>On or off, muted, plugged in, problems.</summary>
    protected virtual void ShowState() { }

    /// <summary>The sound and its profile. Runs on every step of a slider, so it has to be light.</summary>
    protected abstract void ShowSound();

    /// <summary>The meters have a new mic, or none.</summary>
    protected abstract void Connect();

    protected virtual void EverySecond() { }

    public override void OnShown()
    {
        Shown = true;
        Flow.Core.Changed += OnCoreChanged;
        Desk.Changed += OnDeskChanged;
        _second.Start();
        Reload();
        Listen();
    }

    public override void OnLeaving()
    {
        Shown = false;
        Flow.Core.Changed -= OnCoreChanged;
        Desk.Changed -= OnDeskChanged;
        _second.Stop();
        Desk.Flush();
    }

    public override void OnWindowShown(bool shown)
    {
        if (shown)
        {
            _second.Start();
            Reload();
            Listen();
            return;
        }
        _second.Stop();
        (Output, Input) = (null, null);
        Connect();
    }

    public async void Listen()
    {
        int v = ++_listening;
        (Output, Input) = (null, null);
        _opening = true;
        var output = await Flow.ListenerAsync();
        if (!Shown || v != _listening) return;
        _opening = false;
        Output = output is { IsHealthy: true } ? output : null;
        Connect();
        var input = await Flow.InputAsync();
        if (!Shown || v != _listening) return;
        Input = input;
        Connect();
    }

    void OnCoreChanged() => Dispatcher.BeginInvoke(() => 
    {
        if (!Shown || Mic is not { IsTuned: true }) return;
        ShowState();
        ShowSound();
    });

    void OnDeskChanged() { if (Shown && Mic is { IsTuned: true }) ShowSound(); }

    // ---------------------------------------------------------------- the simple sliders

    protected void Wire(ParamSlider finish, ParamSlider warmth, ParamSlider clarity, ParamSlider noise, ParamSlider volume)
    {
        finish.Format = FinishName;
        finish.Moved += v => Desk.Edit(s => s.WithFinish(v), "finish");
        noise.Format = v => !(Mic?.NoiseAvailable ?? true) ? "Needs your mic at 48 kHz" : NoiseName((NoiseLevel)(int)v);
        warmth.Moved += v => Desk.Edit(s => s with { Warmth = v }, "warmth");
        clarity.Moved += v => Desk.Edit(s => s with { Clarity = v }, "clarity");
        volume.Moved += v => Desk.Edit(s => s with { VolumeDb = v }, "volume");
        noise.Moved += v => Desk.Edit(s => s with { Noise = v < 0.5 ? s.Noise with { On = false } : new(true, (NoiseLevel)(int)Math.Round(v)) }, "noise");
    }

    protected void Fill(ParamSlider finish, ParamSlider warmth, ParamSlider clarity, ParamSlider noise, ParamSlider volume)
    {
        if (Desk.Sound is not { } s) return;
        finish.Set(s.Finish.On ? s.Finish.Amount : 0);
        warmth.Set(s.Warmth);
        clarity.Set(s.Clarity);
        volume.Set(s.VolumeDb);
        noise.IsEnabled = Mic!.NoiseAvailable;
        noise.Set(s.Noise.On && Mic.NoiseAvailable ? (int)s.Noise.Strength : 0);
    }

    public static string FinishName(double amount) => amount switch
    {
        <= 0 => "Off",
        <= 35 => "Natural",
        <= 70 => "Polished",
        _ => "Broadcast",
    };

    public static string NoiseName(NoiseLevel l) => l switch
    {
        NoiseLevel.Off => "Off",
        NoiseLevel.Low => "Light",
        NoiseLevel.Medium => "Medium",
        _ => "Strong",
    };

    /// <summary>Saves into the profile in use, or asks for a name when the sound isn't in one yet.</summary>
    protected void SaveOrAsk()
    {
        if (Desk.Profile is not null) Desk.Save();
        else SaveAs();
    }

    protected void SaveAs()
    {
        string idea = Desk.Profile is { } p ? p.Name + " 2" : $"My {ModeText.Title(Mic?.Mode ?? Mode.Gaming)} sound";
        if (NoticeWindow.AskName(Shell, "Name this profile", "It keeps the sound exactly as it is now.", "Save", idea) is { } name) Desk.SaveAs(name);
    }
}

/// <summary>How much of the whole computer MintMic's own process uses, like Task Manager shows it.</summary>
sealed class CpuUse
{
    TimeSpan _cpu = Environment.CpuUsage.TotalTime;
    long _at = Stopwatch.GetTimestamp();

    public double Percent()
    {
        var cpu = Environment.CpuUsage.TotalTime;
        long now = Stopwatch.GetTimestamp();
        double share = (cpu - _cpu) / Stopwatch.GetElapsedTime(_at, now) / Environment.ProcessorCount * 100;
        (_cpu, _at) = (cpu, now);
        return Math.Clamp(share, 0, 100);
    }
}

/// <summary>A line in the mic picker.</summary>
public sealed record MicChoice(string Id, string Name, string Note, bool Tuned)
{
    public override string ToString() => Name;
}

/// <summary>A line in the profile picker. No profile means the tuning itself.</summary>
public sealed record ProfileChoice(Profile? Profile, string Name, string Note)
{
    public const string TunedName = "My tuning";

    public override string ToString() => Name;

    public static List<ProfileChoice> For(SoundDesk desk, Mode mode)
    {
        var list = new List<ProfileChoice> { new(null, TunedName, ModeText.Title(mode)) };
        list.AddRange(desk.Ordered.Select(p => new ProfileChoice(p, p.Name, ModeText.Title(p.Mode))));
        return list;
    }
}
