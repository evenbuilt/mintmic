using System.Windows;
using System.Windows.Controls.Primitives;
using MintMic.Analysis;
using MintMic.Audio;
using MintMic.Core;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>
/// Step 5. The two real takes side by side: play either one, volume-matched, and see what
/// changed, measured the same way on both. Keep it or try again.
/// </summary>
public partial class RevealView : ScreenBase
{
    Player? _player;
    ToggleButton? _playing;
    bool _ticking, _missingAfter;
    readonly List<Action> _counters = new();

    public RevealView(Flow flow) : base(flow)
    {
        InitializeComponent();
    }

    public override void OnShown()
    {
        MoveRing(Place.Mini, RingMode.Live, Icons.Wave, Tone.Bright);
        Ring.LevelSource = () => _player?.IsPlaying == true ? _player.Level01 : 0;
        Header.Opacity = 1;

        var s = Flow.Session;
        if (s?.Comparison is not { } c || s.Result is not { } result)
        {
            Flow.CancelTuning();
            return;
        }
        Fill(s, c, result, animate: true);
    }

    void Fill(TuningSession s, Comparison c, TuneResult result, bool animate)
    {
        AfterCaption.Text = $"{ModeText.Title(s.Mode)} sound";
        BeforeWave.SetSamples(s.BeforeSpeech, Player.MatchGainDb(c.Before.SpeechDb));
        AfterWave.SetSamples(s.AfterSpeech, Player.MatchGainDb(c.After.SpeechDb));
        ToneLabel.Text = $"Match to {ModeText.Title(s.Mode)} sound";

        _missingAfter = c.After.SpeechSeconds < Tuner.MinSpeechSeconds;
        if (_missingAfter)
        {
            TitleText.Text = "We didn't catch the second take";
            BodyText.Text = "Read the line out loud so there's something to compare.";
            Metrics.Visibility = Visibility.Collapsed;
            Primary.Content = "Record it again";
            return;
        }

        bool gaming = s.Mode == Mode.Gaming && result.NoiseAvailable && result.Noise != NoiseLevel.Off;
        DiscordText.Text = ModeText.DiscordNote;
        DiscordNote.Visibility = gaming ? Visibility.Visible : Visibility.Collapsed;

        var delay = animate ? TimeSpan.FromMilliseconds(250) : TimeSpan.Zero;
        var time = animate ? TimeSpan.FromSeconds(1.2) : TimeSpan.Zero;

        // Background noise relative to the voice: what you actually hear between words.
        double noise = c.NoiseReductionDb;
        if (Math.Abs(noise) < 1) NoiseValue.Text = "About the same";
        else _counters.Add(Motion.Count(v => NoiseValue.Text = $"{Math.Abs(v):0} dB {(noise > 0 ? "quieter" : "louder")}", 0, noise, time, delay));

        double from = c.Before.SpeechDb, to = c.After.SpeechDb;
        _counters.Add(Motion.Count(v => LevelValue.Text = $"{Db(from)} → {Db(v)} dB", from, to, time, delay));

        // How far the voice's shape is from the mode's target, before vs after.
        double before = c.ToneOffBeforeDb, after = c.ToneOffAfterDb;
        if (before < 1.0) ToneValue.Text = "Already close";
        else
        {
            double closer = Math.Clamp((before - after) / before * 100, -100, 100);
            if (Math.Abs(closer) < 5) ToneValue.Text = "About the same";
            else _counters.Add(Motion.Count(v => ToneValue.Text = $"{Math.Abs(v):0}% {(closer > 0 ? "closer" : "further")}", 0, closer, time, delay));
        }
    }

    static string Db(double v) => Math.Round(v) < 0 ? $"−{Math.Abs(Math.Round(v)):0}" : $"{Math.Round(v):0}";

    public override void OnLeaving()
    {
        StopPlayback();
        foreach (var cancel in _counters) cancel();
        Ring.LevelSource = null;
        var p = _player;
        _player = null;
        if (p is not null) _ = Task.Run(p.Dispose);
    }

    public override void OnWindowShown(bool shown)
    {
        if (!shown) StopPlayback();
    }

    // ------------------------------------------------------------- playback

    void OnPlay(object sender, RoutedEventArgs e)
    {
        var toggle = (ToggleButton)sender;
        if (toggle.IsChecked != true)
        {
            StopPlayback();
            return;
        }
        var s = Flow.Session;
        if (s?.Comparison is not { } c)
        {
            toggle.IsChecked = false;
            return;
        }

        StopPlayback(keep: toggle);
        bool after = toggle == PlayAfter;
        var samples = after ? s.AfterSpeech : s.BeforeSpeech;
        double gain = Player.MatchGainDb(after ? c.After.SpeechDb : c.Before.SpeechDb);

        try
        {
            _player ??= CreatePlayer();
            _player.Play(samples, s.SampleRate, gain);
        }
        catch
        {
            // No speakers or headphones, or the output device is busy.
            toggle.IsChecked = false;
            BodyText.Text = "Couldn't play sound. Check your speakers or headphones.";
            return;
        }

        _playing = toggle;
        (after ? AfterGlyph : BeforeGlyph).Data = Icons.Pause;
        (after ? AfterWave : BeforeWave).Active = true;
        if (!_ticking)
        {
            _ticking = true;
            FrameClock.Add(Tick);
        }
    }

    Player CreatePlayer()
    {
        var p = new Player();
        p.Ended += () => Dispatcher.BeginInvoke(() => StopPlayback());
        return p;
    }

    void Tick(double dt)
    {
        if (_player is null || _playing is null) return;
        var wave = _playing == PlayAfter ? AfterWave : BeforeWave;
        wave.Progress = _player.Progress01;
    }

    void StopPlayback(ToggleButton? keep = null)
    {
        _player?.Stop();
        if (_ticking)
        {
            _ticking = false;
            FrameClock.Remove(Tick);
        }
        foreach (var (toggle, glyph, wave) in new[] { (PlayBefore, BeforeGlyph, BeforeWave), (PlayAfter, AfterGlyph, AfterWave) })
        {
            if (toggle != keep) toggle.IsChecked = false;
            glyph.Data = Icons.Play;
            wave.Active = false;
            wave.Progress = 0;
        }
        _playing = null;
    }

    // ------------------------------------------------------------- actions

    void OnPrimary(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        if (_missingAfter) Flow.ShowAfterTake();
        else Flow.Accept();
    }

    void OnSecondary(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        Flow.RetryTuning();
    }

#if DEBUG
    internal void Demo(TuningSession session, Comparison c, TuneResult result, bool playingAfter)
    {
        MoveRing(Place.Mini, RingMode.Live, Icons.Wave, Tone.Bright);
        Ring.Demo(RingMode.Live, playingAfter ? 0.5 : 0.1);
        Header.Opacity = 1;
        Fill(session, c, result, animate: false);
        if (playingAfter)
        {
            PlayAfter.IsChecked = true;
            AfterGlyph.Data = Icons.Pause;
            AfterWave.Active = true;
            AfterWave.Progress = 0.42;
        }
    }
#endif
}
