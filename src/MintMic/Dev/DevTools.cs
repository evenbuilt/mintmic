#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MintMic.Analysis;
using MintMic.Audio;
using MintMic.Core;
using MintMic.UI;
using MintMic.Views;

namespace MintMic.Dev;

/// <summary>
/// Debug-only design tooling (not compiled into Release):
///   --snapshot &lt;dir&gt; [states]   render screens to PNG at 100/150/200% scale
///   --dump-mics &lt;file&gt;          write every capture endpoint property
///   --apo-status &lt;file&gt;         Equalizer APO install and per-mic state
/// </summary>
internal static class DevTools
{
    public static bool TryRun(App app, string[] args)
    {
        if (args.Length >= 2 && args[0] == "--dump-mics")
        {
            File.WriteAllText(args[1], MicCatalog.Dump());
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--apo-status")
        {
            var install = MintMic.Apo.ApoInfo.FindInstall();
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(install is null ? "Equalizer APO: not installed"
                : $"Equalizer APO {install.Version} at {install.InstallPath}, config {install.ConfigPath}, writable {MintMic.Apo.ApoInfo.CanWrite(install)}");
            foreach (var mic in MicCatalog.GetActive())
                sb.AppendLine($"{mic.Name} {MintMic.Apo.ApoInfo.EndpointGuid(mic.Id)} {mic.SampleRate} Hz: " +
                              $"{MintMic.Apo.ApoInfo.StateFor(mic.Id, install)}, enhancements off: {MintMic.Apo.ApoInfo.EnhancementsDisabled(mic.Id)}");
            File.WriteAllText(args[1], sb.ToString());
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--make-icon")
        {
            AppIcons.WriteIco(args[1], 16, 20, 24, 32, 40, 48, 64, 128, 256);
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--installer-art")
        {
            InstallerArt.Write(args[1]);
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--tray-preview")
        {
            TrayPreview(args[1]);
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--bench-capture")
        {
            // Capture only, no window: what listening costs by itself.
            var mic = MicCatalog.GetActive().OrderByDescending(m => m.IsDefault).First();
            var l = MicListener.Start(mic);
            var p = System.Diagnostics.Process.GetCurrentProcess();
            Thread.Sleep(2000);
            p.Refresh();
            var c0 = p.TotalProcessorTime;
            Thread.Sleep(10000);
            p.Refresh();
            File.WriteAllText(args[1], $"{mic.Name} {l.SampleRate} Hz healthy {l.IsHealthy}: " +
                                       $"{(p.TotalProcessorTime - c0).TotalMilliseconds / 10:N1} ms CPU per second\n");
            l.Dispose();
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--seed")
        {
            Seed(args[1]);
            app.Shutdown();
            return true;
        }
        if (args.Length >= 2 && args[0] == "--snapshot")
        {
            Snapshot(app, args[1], args.Length > 2 ? args[2].Split(',') : null);
            return true;
        }
        return false;
    }

    static void Snapshot(App app, string dir, string[]? only)
    {
        Directory.CreateDirectory(dir);
        Motion.ForceOff();
        // MINTMIC_THEME=Light renders the light theme.
        var theme = Enum.TryParse<Theme>(Environment.GetEnvironmentVariable("MINTMIC_THEME"), true, out var t) ? t : Theme.Dark;
        Themes.Use(theme);

        var window = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        // MINTMIC_WINDOW=960x640 renders another window size than the default.
        if (Environment.GetEnvironmentVariable("MINTMIC_WINDOW")?.Split('x') is [var ww, var wh])
            (window.Width, window.Height) = (double.Parse(ww), double.Parse(wh));
        window.Show();
        // MINTMIC_SWITCH=1 goes to the other theme and back first, the way someone does it in Settings.
        if (Environment.GetEnvironmentVariable("MINTMIC_SWITCH") == "1")
            foreach (var other in new[] { theme == Theme.Dark ? Theme.Light : Theme.Dark, theme })
            {
                Flush(window);
                Themes.Use(other);
                window.Restyle();
            }
        var mics = MicCatalog.GetActive();
        if (mics.Count == 0)
            mics.Add(new MicInfo("demo-1", "Studio Mic", "Microphone (Studio Mic)", MicKind.Mic, "USB", 48000, 1, true, false));
        if (mics.Count == 1)
            mics.Add(new MicInfo("demo-2", "Wireless Headset", "Microphone (Wireless Headset)", MicKind.Headset, "Bluetooth", 16000, 1, false, false));
        var mic = mics[0];

        // Settings live in a throwaway folder and are never saved; nothing on this PC changes.
        var core = new AppCore(new SettingsStore(Path.Combine(Path.GetTempPath(), "mintmic-snapshot")));
        core.Settings.Theme = theme;
        var flow = new Flow(window, core);
        var (session, result) = DemoSession(core, mic, Mode.Gaming);

        string[] all =
        {
            "detect-idle", "detect-scanning", "detect-found", "detect-choosing", "detect-blocked", "detect-nomic", "detect-silent",
            "setup-virtualmic", "setup-found", "setup-checking", "connect-waiting", "connect-arrived", "connect-obs", "connect-windows", "connect-trouble",
            "choose", "choose-streaming", "choose-artist", "choose-pressed", "listen-quiet", "listen-read", "listen-unplugged", "listen-interrupted",
            "tune-progress", "tune-done", "tune-clipping", "tune-coach", "reveal", "reveal-playing",
            "dashboard", "dashboard-muted", "dashboard-before", "dashboard-notice", "dashboard-blocked", "dashboard-restarted", "dashboard-clipping", "dashboard-artist",
            "sound-simple", "sound-tested", "sound-highpass", "sound-hum", "sound-noise", "sound-gate", "sound-eq", "sound-deesser",
            "sound-compressor", "sound-limiter", "sound-echo", "sound-finish", "sound-effects", "profiles", "profiles-empty", "profiles-fields", "profiles-other", "profiles-tuned", "profiles-import", "settings", "settings-engine", "settings-update", "settings-loading", "settings-capturing", "removed",
#if COMMUNITY
            "community", "community-empty", "community-used", "community-share",
#endif
            "diagnostics-intro", "diagnostics-muted", "diagnostics-quiet", "diagnostics-read", "diagnostics-done",
            "notice-moved", "notice-crash", "notice-name", "notice-headphones",
        };
        foreach (var name in only ?? all)
        {
            var dash = name.IndexOf('-');
            string screen = dash < 0 ? name : name[..dash], state = dash < 0 ? "" : name[(dash + 1)..];
            if (screen == "notice")
            {
                var notice = state == "name"
                    ? NoticeWindow.ForName("Name this profile", "It keeps the sound exactly as it is now.", "Save", "My Gaming sound")
                    : state == "headphones"
                    ? new NoticeWindow(SoundView.HeadphonesTitle, SoundView.HeadphonesText, "I'm wearing headphones", "Cancel")
                    : state == "crash"
                    ? new NoticeWindow("MintMic ran into a problem", "It needs to close. Your settings are saved.",
                        "Open again", "Close", "Object reference not set to an instance of an object.", problem: true)
                    : new NoticeWindow("Clearcut is now MintMic",
                        "The old version is still running. Close it and MintMic picks up your mics, tunings and shortcut.",
                        "Close it and continue", "Not now");
                notice.WindowStartupLocation = WindowStartupLocation.Manual;
                notice.Left = notice.Top = -20000;
                notice.ShowActivated = notice.ShowInTaskbar = false;
                notice.Show();
                Flush(notice);
                foreach (var scale in new[] { 1.0, 1.5, 2.0 })
                    Save(notice.Root, Path.Combine(dir, $"{name}@{scale * 100:0}.png"), scale);
                notice.Close();
                continue;
            }
            flow.DemoState(mic, session, Mode.Gaming);
            core.Settings.Extras = state is "artist" or "effects" or "echo" ? Extras.Full : new();
            window.RingView.DemoProgress(double.NaN);
            switch (screen)
            {
                case "detect":
                    var detect = new DetectView(window);
                    window.StageScreen(detect);
                    detect.Demo(state, mics);
                    break;
                case "setup":
                    var setupState = state switch
                    {
                        "virtualmic" => SetupState.NeedsVirtualMic,
                        "found" => SetupState.FoundVirtualMic,
                        _ => SetupState.Checking,
                    };
                    var setup = new SetupView(flow, setupState);
                    window.StageScreen(setup);
                    setup.Demo(setupState);
                    break;
                case "connect":
                    var connect = new ConnectView(flow);
                    window.StageScreen(connect);
                    connect.Demo(state);
                    break;
                case "choose":
                    var choose = new ChooseView(flow);
                    window.StageScreen(choose);
                    choose.Demo(state switch { "streaming" => Mode.Streaming, "artist" => Mode.Rap, _ => Mode.Gaming }, studio: state != "");
                    if (state == "pressed") Press(choose);
                    break;
                case "listen":
                    var listen = new ListenView(flow, after: false);
                    window.StageScreen(listen);
                    listen.Demo(state);
                    break;
                case "tune":
                    var tune = new TuneView(flow);
                    window.StageScreen(tune);
                    if (state == "clipping") tune.Demo(result with { Issue = GainIssue.Clipping }, 1, 0, true);
                    else if (state == "coach") tune.Demo(result, -1, 0, true);
                    else tune.Demo(result, state == "done" ? 1 : 0.55, state == "done" ? 5 : 2, state == "done");
                    break;
                case "reveal":
                    var reveal = new RevealView(flow);
                    window.StageScreen(reveal);
                    reveal.Demo(session, session.Comparison!, result, state == "playing");
                    break;
                case "dashboard":
                    DemoSound(core, session, mic, profiles: true);
                    var dashboard = new DashboardView(flow);
                    window.StageScreen(dashboard);
                    dashboard.Demo(state);
                    break;
                case "sound":
                    DemoSound(core, session, mic, profiles: true);
                    var sound = new SoundView(flow);
                    window.StageScreen(sound);
                    sound.Demo(state);
                    break;
                case "profiles":
                    DemoSound(core, session, mic, profiles: state != "empty");
                    var list = new ProfilesView(flow);
                    window.StageScreen(list);
                    list.Demo(state);
                    break;
#if COMMUNITY
                case "community":
                    DemoSound(core, session, mic, profiles: true);
                    // The made-up server from the environment, or nothing to show.
                    if (flow.Community is not { } community) continue;
                    var tab = new MintMic.Community.CommunityView(flow, community);
                    window.StageScreen(tab);
                    var ready = tab.DemoAsync(state);
                    while (!ready.IsCompleted) Flush(window);
                    break;
#endif
                case "removed":
                    var removed = new RemovedView(flow, new MintMic.Apo.RemoveResult(true, Array.Empty<string>()));
                    window.StageScreen(removed);
                    removed.Demo();
                    break;
                case "settings":
                    var settings = new SettingsView(flow);
                    window.StageScreen(settings);
                    settings.Demo(state);
                    break;
                case "diagnostics":
                    var tuned = core.Settings.Mic(mic.Id, mic.Name);
                    tuned.Measurements = session.Before;
                    core.Settings.CurrentMicId = mic.Id;
                    var diagnostics = new DiagnosticsView(flow);
                    window.StageScreen(diagnostics);
                    diagnostics.Demo(state);
                    break;
            }
            Flush(window);
            foreach (var scale in new[] { 1.0, 1.5, 2.0 })
                Save(window.Root, Path.Combine(dir, $"{name}@{scale * 100:0}.png"), scale);
        }
        app.Shutdown();
    }

    /// <summary>A tuned mic with a few changes made, and two saved profiles.</summary>
    static void DemoSound(AppCore core, TuningSession session, MicInfo mic, bool profiles)
    {
        var s = core.Settings;
        var m = s.Mic(mic.Id, mic.Name);
        m.Measurements = session.Before;
        m.Mode = Mode.Gaming;
        m.TunedAt = DateTimeOffset.Now;
        m.Modes.Clear();
        s.CurrentMicId = mic.Id;
        s.Profiles.Clear();
        if (!profiles) return;
        var sound = m.Tuned(Mode.Gaming)! with { Clarity = 1.5, VolumeDb = 2 };
        s.Profiles.Add(new Profile
        {
            Id = "a", Name = "Late night", Mode = Mode.Gaming, Sound = sound, Mic = mic.Name, Creator = "Sam", Description = "Softer, for when the house is asleep.",
            Hotkey = new(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.D1), App = "game.exe",
        });
        s.Profiles.Add(new Profile { Id = "b", Name = "Podcast, close to the mic", Mode = Mode.Podcast, Sound = m.Tuned(Mode.Podcast), Mic = mic.Name, Favorite = true });
        s.Profiles.Add(new Profile
        {
            Id = "c", Name = "Deep and close", Mode = Mode.Streaming, Mic = "Test mic", Creator = "Example", FromOthers = true, Description = "Test data for screenshots.",
            Sound = m.Tuned(Mode.Streaming)! with { Warmth = 3, Clarity = 2, Eq = new(true, new EqPoint[] { new(EqShape.LowShelf, 140, 4, 0.7), new(EqShape.Bell, 420, -5, 1.2), new(EqShape.Bell, 3400, 4, 1) }) },
        });
        m.For(Mode.Gaming).ProfileId = "a";
        m.For(Mode.Gaming).Sound = sound with { Warmth = 1, Gate = sound.Gate with { On = true }, Compressor = sound.Compressor with { On = true } };
    }

    /// <summary>Tray icons at 100/150/200% (shown 4x, pixel for pixel) and the tray menu, on dark and light taskbars.</summary>
    static void TrayPreview(string path)
    {
        var core = new AppCore(new SettingsStore(Path.Combine(Path.GetTempPath(), "mintmic-snapshot")));
        var mics = MicCatalog.GetActive();
        if (mics.Count > 0)
        {
            var m = core.Settings.Mic(mics[0].Id, mics[0].Name);
            m.Measurements = new Measurements { SampleRate = 48000 };
            core.Settings.CurrentMicId = mics[0].Id;
        }

        var root = new StackPanel { Background = (Brush)Application.Current.FindResource("B.Bg"), Margin = new Thickness(0) };
        foreach (var taskbar in new[] { Color.FromRgb(0x20, 0x20, 0x20), Color.FromRgb(0xEE, 0xEE, 0xEE) })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(taskbar) };
            foreach (var kind in new[] { AppIcons.Kind.Tray, AppIcons.Kind.TrayOff, AppIcons.Kind.TrayMuted, AppIcons.Kind.App })
            foreach (var px in new[] { 16, 24, 32 })
            {
                var img = new Image { Source = AppIcons.Render(px, kind), Width = px * 4, Height = px * 4, Margin = new Thickness(8) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                row.Children.Add(img);
            }
            root.Children.Add(row);
        }
        // A ContextMenu can't have a parent, so it is laid out and rendered on its own.
        var menu = Tray.BuildMenu(core, () => { }, () => { });
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        Save(menu, Path.ChangeExtension(path, ".menu.png"), 2);

        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        root.UpdateLayout();
        Save(root, path, 1);
    }

    /// <summary>
    /// Writes a settings.json in <paramref name="dir"/> with the demo tuning saved for this PC's default mic,
    /// so the tray-only start can be tried (with MINTMIC_SETTINGS_DIR) without a real tuning run.
    /// </summary>
    static void Seed(string dir)
    {
        var mic = MicCatalog.GetActive().OrderByDescending(m => m.IsDefault).First();
        var store = new SettingsStore(dir);
        var core = new AppCore(store);
        var (session, _) = DemoSession(core, mic, Mode.Gaming);
        session.ApplyCandidateAsync(CancellationToken.None).GetAwaiter().GetResult(); // no APO sync: completes at once
        var tuned = core.Settings.Mics["demo-offline"];
        core.Settings.Mics.Remove("demo-offline");
        tuned.Name = mic.Name;
        core.Settings.Mics[mic.Id] = tuned;
        core.Settings.CurrentMicId = mic.Id;
        core.Settings.StartWithWindows = false; // never touch the Run key from a test
        session.Listener.Dispose();
        store.Save(core.Settings);
    }

    // ------------------------------------------------------------ demo audio

    /// <summary>
    /// A before/after pair measured by the real analyzer: a muddy, humming, noisy "before" take,
    /// and an "after" take of new speech run through the real tuning with a quieter background.
    /// </summary>
    static (TuningSession, TuneResult) DemoSession(AppCore core, MicInfo mic, Mode mode)
    {
        const int fs = 48000;
        var fake = mic with { Id = "demo-offline", SampleRate = fs };
        var listener = MicListener.Start(fake); // fails to open: no capture runs
        var session = new TuningSession(core.Settings, null, listener, mode);

        var rng = new Random(7);
        float[] bNoise = Background(fs, 4, rng, -50, hum: true);
        float[] bSpeech = Mix(Speech(fs, 10, rng, muddy: true), Background(fs, 10, rng, -50, hum: true));

        // Measure the before take to get the real tuning, then make the after take through it.
        session.DemoTakes(bNoise, bSpeech, bNoise, bSpeech);
        var result = session.Result!;
        float[] aNoise = Through(Background(fs, 3, rng, -68, hum: false), result, fs);
        float[] aSpeech = Through(Mix(Speech(fs, 8, rng, muddy: true), Background(fs, 8, rng, -68, hum: false)), result, fs);
        session.DemoTakes(bNoise, bSpeech, aNoise, aSpeech);
        return (session, session.Result!);
    }

    /// <summary>A made-up diagnostics result (USB tone plus noise, boosted by the chain) for snapshots.</summary>
    internal static (MintMic.Diagnostics.Verdict, IReadOnlyList<MintMic.Diagnostics.StageNumbers>, IReadOnlyList<MintMic.Diagnostics.Check>) DemoDiagnostics()
    {
        const int fs = 48000;
        var rng = new Random(3);
        var room = Background(fs, 6, rng, -58, hum: true);
        MintMic.Diagnostics.SignalReport At(double db) =>
            MintMic.Diagnostics.SignalCheck.Analyze(room.Select(v => (float)(v * Math.Pow(10, db / 20))).ToArray(), fs);
        var stages = new List<MintMic.Diagnostics.StageNumbers>
        {
            new("off", "App off", At(0), At(0), null, 0),
            new("bypass", "App on, everything bypassed", At(0), At(0), null, 0),
            new("highpass", "High-pass only", At(-2), At(0), null, 0),
            new("noise", "Noise removal only (High)", At(-40), At(0), null, 0),
            new("gain", "Volume only (+13 dB)", At(13), At(0), null, 0),
            new("full", "Your full chain", At(11), At(0), null, 0),
        };
        return (MintMic.Diagnostics.Verdict.For(stages), stages, new MintMic.Diagnostics.Check[]
        {
            new("Sample rate", true, "48 kHz, what noise removal needs"),
            new("Windows mic level", false, "100%, which adds 16 dB of gain and noise"),
        });
    }

    static float[] Speech(int fs, double seconds, Random rng, bool muddy)
    {
        int n = (int)(fs * seconds);
        var x = new float[n];
        var formants = new[]
        {
            MintMic.Audio.Dsp.Biquad.Peaking(fs, 550, 4, 14),
            MintMic.Audio.Dsp.Biquad.Peaking(fs, 1600, 4, 10),
            MintMic.Audio.Dsp.Biquad.Peaking(fs, 2700, 4, 8),
            MintMic.Audio.Dsp.Biquad.LowPass(fs, 5000, 0.707),
        };
        var mud = MintMic.Audio.Dsp.Biquad.Peaking(fs, 300, 1.2, muddy ? 6 : 0);
        double phase = 0, syllable = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)fs;
            double f0 = 128 + 14 * Math.Sin(2 * Math.PI * 0.7 * t) + 6 * Math.Sin(2 * Math.PI * 5.1 * t);
            phase += f0 / fs;
            double pulse = phase >= 1 ? 1 : 0;
            if (phase >= 1) phase -= 1;
            syllable += (4.2 + 0.8 * Math.Sin(t * 1.3)) / fs;
            double env = Math.Pow(Math.Max(0, Math.Sin(Math.PI * (syllable % 1))), 1.5);
            if ((int)(t / 2.3) % 3 == 2 && t % 2.3 > 1.7) env = 0; // breath pauses
            double v = pulse * 4 + (rng.NextDouble() - 0.5) * 0.02;
            foreach (var f in formants) v = f.Process((float)v);
            v = mud.Process((float)v);
            x[i] = (float)(v * env * 0.11);
        }
        return x;
    }

    static float[] Background(int fs, double seconds, Random rng, double db, bool hum)
    {
        int n = (int)(fs * seconds);
        var x = new float[n];
        var lp = MintMic.Audio.Dsp.Biquad.LowPass(fs, 3000, 0.707);
        double a = Math.Pow(10, db / 20) * 1.7;
        for (int i = 0; i < n; i++)
        {
            double v = lp.Process((float)((rng.NextDouble() * 2 - 1) * a));
            if (hum) v += 0.004 * Math.Sin(2 * Math.PI * 60 * i / fs) + 0.0015 * Math.Sin(2 * Math.PI * 180 * i / fs);
            x[i] = (float)v;
        }
        return x;
    }

    static float[] Mix(float[] a, float[] b)
    {
        var x = new float[Math.Min(a.Length, b.Length)];
        for (int i = 0; i < x.Length; i++) x[i] = a[i] + b[i];
        return x;
    }

    static float[] Through(float[] x, TuneResult r, int fs)
    {
        var filters = r.Bands.Select(b => b.ToBiquad(fs)).ToList();
        float g = (float)Math.Pow(10, r.PreampDb / 20);
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            float v = x[i];
            foreach (var f in filters) v = f.Process(v);
            y[i] = Math.Clamp(v * g, -1f, 1f);
        }
        return y;
    }

    /// <summary>Holds down the second list item on a screen, to see its pressed state.</summary>
    static void Press(FrameworkElement screen)
    {
        screen.UpdateLayout();
        var item = Items(screen).ElementAt(1);
        item.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
        });

        static IEnumerable<ListBoxItem> Items(DependencyObject o)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var child = VisualTreeHelper.GetChild(o, i);
                if (child is ListBoxItem item) yield return item;
                else foreach (var inner in Items(child)) yield return inner;
            }
        }
    }

    static void Flush(Window window)
    {
        window.UpdateLayout();
        // Let control state transitions (switches, toggles) finish; they run on the render clock.
        var end = DateTime.UtcNow.AddMilliseconds(400);
        while (DateTime.UtcNow < end)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Thread.Sleep(15);
        }
        window.UpdateLayout();
    }

    static void Save(FrameworkElement root, string path, double scale)
    {
        int w = (int)Math.Round(root.ActualWidth * scale), h = (int)Math.Round(root.ActualHeight * scale);
        var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        png.Save(fs);
    }
}
#endif
