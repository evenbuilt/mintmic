using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.UI;

namespace MintMic.Views;

/// <summary>
/// A sound before it's used: its curve, as it is or tuned to the person's own voice, and what it does to a few
/// seconds of their voice. The mic itself keeps sounding the way it does. The recording stays in memory and is
/// gone once the page is left or the window is hidden.
/// </summary>
public partial class SoundPreview : UserControl
{
    const double ClipSeconds = 6;
    const string Idle = "Records 6 seconds. It stays on this PC and is gone when you leave this page.";
    const string Ready = "Both play equally loud.";

    Flow? _flow;
    Sound? _asIs, _fitted;
    Mode _mode;
    bool _filling;

    float[]? _clip;
    int _rate;
    (Sound Sound, Mode Mode, float[] Audio)? _made;
    CancellationTokenSource? _recording;
    Player? _player;
    int _playing;

    public SoundPreview()
    {
        InitializeComponent();
        Note.Text = Idle;
    }

    /// <summary>The variant on show changed.</summary>
    public event Action? Changed;

    /// <summary>The sound on show, in the chosen variant.</summary>
    public Sound? Sound => IsFitted ? _fitted : _asIs;

    public bool IsFitted => _fitted is not null && Fit.SelectedIndex == 1;

    /// <param name="canFit">It was made for someone else's voice, so offer to tune it to this one.</param>
    public void Show(Flow flow, Sound sound, Mode mode, bool canFit)
    {
        var mic = flow.Settings.Current;
        var fitted = canFit && mic?.Measurements is { } m ? sound.FittedTo(m, mode) : null;
        bool same = sound == _asIs && mode == _mode && fitted == _fitted;
        (_flow, _asIs, _fitted, _mode) = (flow, sound, fitted, mode);
        if (!same) StopPlaying();
        _filling = true;
        Fit.Visibility = fitted is null ? Visibility.Collapsed : Visibility.Visible;
        if (!same || Fit.SelectedIndex < 0) Fit.SelectedIndex = 0;
        _filling = false;
        Draw();
    }

    /// <summary>Picks "tuned to my voice" if that's what's in use already.</summary>
    public void Choose(bool fitted)
    {
        _filling = true;
        Fit.SelectedIndex = fitted && _fitted is not null ? 1 : 0;
        _filling = false;
        Draw();
    }

    void Draw() => Curve.SetBands(Sound?.AllBands, _flow?.Settings.Current?.Measurements?.SampleRate ?? 48000);

    void OnFit(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        bool playing = PlaySound.IsChecked == true;
        StopPlaying();
        Draw();
        Changed?.Invoke();
        if (playing) Play(PlaySound); // the quickest way to compare the two
    }

    // ---------------------------------------------------------------- the clip

    async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_recording is { } running)
        {
            running.Cancel(); // keeps what was said so far
            return;
        }
        if (_flow is not { } flow) return;
        if (flow.Mic is null)
        {
            Note.Text = "Plug in your mic first";
            return;
        }
        Forget();
        var stop = _recording = new CancellationTokenSource();
        ShowRecorder(true);
        RecordText.Text = "Stop";
        Note.Text = "Say something, like you normally would";
        var take = await flow.RecordVoiceAsync(ClipSeconds, left => RecordText.Text = $"Stop · {Math.Ceiling(left):0} s left", stop.Token);
        if (_recording != stop) return; // left the page
        _recording = null;
        ShowRecorder(true);
        if (take is not { } t) Note.Text = "Your mic can't be opened right now";
        else if (!Player.HasVoice(t.Samples, t.Rate)) Note.Text = "No voice was heard. Is your mic muted?";
        else
        {
            (_clip, _rate) = (t.Samples, t.Rate);
            ShowRecorder(false);
            Note.Text = Ready;
            Play(PlaySound);
        }
    }

    void ShowRecorder(bool on)
    {
        RecordButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Takes.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        RecordGlyph.Data = _recording is null ? Icons.Headphones : Icons.Stop;
        RecordText.Text = "Hear it on your voice";
    }

    // ---------------------------------------------------------------- playing

    void OnPlay(object sender, RoutedEventArgs e)
    {
        var b = (ToggleButton)sender;
        if (b.IsChecked == true) Play(b);
        else StopPlaying();
    }

    async void Play(ToggleButton which)
    {
        StopPlaying();
        if (_clip is not { } clip || Sound is not { } sound || _flow is not { } flow) return;
        int v = ++_playing;
        which.IsChecked = true;
        try
        {
            var audio = clip;
            if (which == PlaySound)
            {
                if (_made is not { } made || made.Sound != sound || made.Mode != _mode)
                {
                    var (mode, rate) = (_mode, _rate);
                    var chain = MicChain.For("preview", "Preview", sound, mode, rate == RnNoise.RequiredSampleRate, Engine.VoiceEngine.Here(flow.Settings.Extras));
                    // Through whatever the mic will really go through.
                    bool engine = flow.Core.Engine is not null && rate == RnNoise.RequiredSampleRate;
                    var done = await Task.Run(() => engine
                        ? Engine.EngineProcess.Render(flow.Core.Store.EngineDir, clip, Engine.EngineSound.For(chain), chain.Studio)
                        : OfflineChain.Run(clip, rate, chain, flow.Core.Store.PreviewDir));
                    if (v != _playing || _clip != clip) return;
                    _made = made = (sound, mode, done);
                }
                audio = made.Audio;
            }
            if (_player is null)
            {
                _player = new Player();
                _player.Ended += () => Dispatcher.BeginInvoke(StopPlaying);
            }
            _player.Play(audio, _rate, Player.MatchGainDb(Player.Loudness(audio, _rate)));
            Note.Text = Ready;
        }
        catch (Exception ex)
        {
            if (v != _playing) return;
            StopPlaying();
            Note.Text = ex is ApoWriteException or System.IO.IOException or UnauthorizedAccessException or DllNotFoundException ? "The preview couldn't be made" : "There's nothing to play through";
        }
    }

    void StopPlaying()
    {
        _playing++;
        _player?.Stop();
        PlayMic.IsChecked = PlaySound.IsChecked = false;
    }

    /// <summary>Stops everything and forgets the recording.</summary>
    public void Forget()
    {
        StopPlaying();
        var stop = _recording;
        _recording = null;
        stop?.Cancel();
        if (_clip is not null) Array.Clear(_clip);
        if (_made is { } m) Array.Clear(m.Audio);
        (_clip, _made) = (null, null);
        if (_player is { } p) _ = Task.Run(p.Dispose);
        _player = null;
        ShowRecorder(true);
        Note.Text = Idle;
    }

#if DEBUG
    internal void Demo()
    {
        ShowRecorder(false);
        PlaySound.IsChecked = true;
        Note.Text = Ready;
    }
#endif
}
