using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MintMic.Core;
using MintMic.Native;
using MintMic.UI;
using Page = MintMic.UI.Page;

namespace MintMic.Views;

public sealed record ProfileRow(Profile? Profile, string Name, string State, string Note, bool Favorite, Geometry Icon)
{
    public Visibility StarVisibility => Favorite ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A line in the list of apps. Neither an app nor picking one means off.</summary>
public sealed record AppChoice(string? App, string Name, string Note = "", bool Pick = false)
{
    public override string ToString() => Name;
}

/// <summary>Saved sounds: the list, and everything about the one that's picked. Picking only shows it; Use puts it on the mic.</summary>
public partial class ProfilesView : ScreenBase, IPage
{
    const string FileFilter = "MintMic profile (*.mintmic)|*.mintmic";

    bool _filling;
    /// <summary>The profile the details are about. Null is the tuning itself.</summary>
    Profile? _shown;

    public ProfilesView(Flow flow) : base(flow)
    {
        InitializeComponent();
        _shown = Desk.Profile;
        Shortcut.Connect(flow.Core, () => _shown?.Hotkey, h => _shown is { } p ? Flow.Core.SetProfileHotkey(p, h) : null, ShortcutHint);
        Preview.Changed += ShowActions;
        ShowDetails();
        Fill();
    }

    public Page Page => Page.Profiles;

    SoundDesk Desk => Flow.Core.Desk;

    public override void OnShown()
    {
        Desk.Changed += Fill;
        Flow.Core.Changed += OnCoreChanged;
    }

    public override void OnLeaving()
    {
        Shortcut.Cancel();
        Keep();
        Desk.Changed -= Fill;
        Flow.Core.Changed -= OnCoreChanged;
        Preview.Forget();
    }

    public override void OnWindowShown(bool shown)
    {
        if (shown) return;
        Keep();
        Preview.Forget();
    }

    void OnCoreChanged() => Dispatcher.BeginInvoke(Fill);

    // ---------------------------------------------------------------- showing

    void Fill()
    {
        if (Flow.Settings.Current is not { IsTuned: true } mic) return;
        if (_shown is not null && !Desk.Profiles.Contains(_shown))
        {
            _shown = Desk.Profile;
            ShowDetails();
        }
        string used = Desk.Unsaved ? "In use, with changes" : "In use";
        var rows = new List<ProfileRow>
        {
            new(null, ProfileChoice.TunedName, Desk.Profile is null ? used : "", Desk.Profile is null ? "" : "What MintMic found for you", false, Icons.For(mic.Mode)),
        };
        rows.AddRange(Desk.Ordered.Select(p => new ProfileRow(p, p.Name, p == Desk.Profile ? used : "",
            p == Desk.Profile ? "" : string.Join(" · ", new[] { ModeText.Title(p.Mode), p.Hotkey?.ToString(), p.App }.Where(t => t is not null)), p.Favorite, Icons.For(p.Mode))));

        _filling = true;
        // Only when something changed, so the keyboard's place in the list isn't lost for nothing.
        if (List.ItemsSource is not List<ProfileRow> old || !old.SequenceEqual(rows))
        {
            bool focused = List.IsKeyboardFocusWithin;
            List.ItemsSource = rows;
            List.SelectedItem = rows.First(r => r.Profile == _shown);
            if (focused) FocusRow();
        }
        else List.SelectedItem = rows.First(r => r.Profile == _shown);
        Empty.Visibility = rows.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        _filling = false;
        ShowActions();
    }

    void FocusRow()
    {
        List.UpdateLayout();
        (List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) as UIElement)?.Focus();
    }

    /// <summary>Everything about the picked profile, from scratch.</summary>
    void ShowDetails()
    {
        if (Flow.Settings.Current is not { IsTuned: true } mic) return;
        var p = _shown;
        _filling = true;
        NameRow.Visibility = Fields.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        TunedTitle.Visibility = p is null ? Visibility.Visible : Visibility.Collapsed;
        TunedTitle.Text = ProfileChoice.TunedName;
        NameBox.Text = p?.Name ?? "";
        CreatorBox.Text = p?.Creator ?? "";
        MicBox.Text = p?.Mic ?? "";
        CreatorRow.Visibility = p?.FromOthers == true ? Visibility.Collapsed : Visibility.Visible;
        DescriptionBox.Text = p?.Description ?? "";
        Meta.Text = p is null
            ? $"What MintMic found for {mic.Name}, for {ModeText.Long(mic.Mode)}"
            : string.Join(" · ", new[]
            {
                ModeText.Long(p.Mode), p.FromOthers && p.Creator.Length > 0 ? "By " + p.Creator : null, p.FromOthers && p.Mic.Length > 0 ? "Made with " + p.Mic : null,
            }.Where(t => t is not null));
        Star.IsChecked = p?.Favorite == true;
        StarGlyph.Solid = p?.Favorite == true ? StarGlyph.Data : null;
        Shortcut.Show(p is not null && Flow.Core.TakenHotkeys.Contains(p.Id) ? "Another app is using this one" : null);
        FillApps(open: false);
        _filling = false;

        ShowPreview();
        // Tuned to this voice is what someone picked last time, if that's what is on the mic now.
        Preview.Choose(p is not null && p == Desk.Profile && p.FromOthers && Desk.Sound == p.Sound!.FittedTo(mic.Measurements!, p.Mode) && Desk.Unsaved);
        Scroll.ScrollToTop();
        ShowActions();
    }

    void ShowPreview()
    {
        if (Flow.Settings.Current is not { IsTuned: true } mic) return;
        if (_shown is { Sound: { } s } p) Preview.Show(Flow, s, p.Mode, canFit: p.FromOthers);
        else Preview.Show(Flow, mic.Tuned(mic.Mode)!, mic.Mode, canFit: false);
    }

    void ShowActions()
    {
        if (Flow.Settings.Current is not { IsTuned: true }) return;
        ShowPreview(); // saving or changing the mode changes what's behind it
        bool inUse = Desk.Profile == _shown;
        bool exactly = inUse && Desk.Sound == Preview.Sound;
        bool others = _shown?.FromOthers == true, changed = inUse && Desk.Unsaved;
        // Changes to your own profile are there to be saved; for someone else's, the choice of variant comes first.
        (UseText.Text, _main, _other) = exactly ? ("In use", null, changed ? Desk.Save : null)
            : others ? (Preview.IsFitted ? "Use tuned to my voice" : "Use as is", Use, changed ? Desk.Save : null)
            : !changed ? ("Use", Use, null)
            : _shown is null ? ("Save as profile", SaveAs, Use)
            : ("Save changes", (Action)Desk.Save, (Action?)Use);
        UseButton.IsEnabled = _main is not null;
        OtherButton.Content = others ? "Save changes" : "Undo changes";
        OtherButton.ToolTip = others ? "Writes the sound you have now into this profile" : "Goes back to the sound that was saved";
        OtherButton.Visibility = _other is null ? Visibility.Collapsed : Visibility.Visible;
        CopyButton.Visibility = ExportButton.Visibility = DeleteButton.Visibility = _shown is null ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(UseButton, UseText.Text);
    }

    void Pick(Profile? p)
    {
        Keep();
        Shortcut.Cancel();
        _shown = p;
        ShowDetails();
        Fill();
    }

    void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || List.SelectedItem is not ProfileRow r || r.Profile == _shown) return;
        // After the click is done with the list, which may be filled again by this.
        Dispatcher.BeginInvoke(() => Pick(r.Profile));
    }

    // ---------------------------------------------------------------- text

    /// <summary>Text fields save when they're left, and when the page is.</summary>
    void Keep()
    {
        if (_shown is not { } p || !Desk.Profiles.Contains(p)) return;
        if (!Desk.Rename(p, NameBox.Text) || NameBox.Text != p.Name) NameBox.Text = p.Name;
        Desk.Describe(p, CreatorBox.Text, DescriptionBox.Text, MicBox.Text);
    }

    void OnFieldLeft(object sender, KeyboardFocusChangedEventArgs e) => Keep();

    void OnFieldKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _shown is { } p)
        {
            NameBox.Text = p.Name;
            CreatorBox.Text = p.Creator;
            MicBox.Text = p.Mic;
        }
        else if (e.Key != Key.Enter) return;
        e.Handled = true;
        Keep();
        ((TextBox)sender).SelectAll();
    }

    // ---------------------------------------------------------------- actions

    Action? _main, _other;

    void Use() => Desk.Use(_shown, Preview.IsFitted ? Preview.Sound : null);

    void OnMain(object sender, RoutedEventArgs e) => _main?.Invoke();

    void OnOther(object sender, RoutedEventArgs e) => _other?.Invoke();

    void OnListDouble(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem) UseOther();
    }

    void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _shown is not null) OnDelete(sender, e);
        else if (e.Key == Key.Enter) UseOther();
        else return;
        e.Handled = true;
    }

    /// <summary>From the list: switches to another profile, but never throws away changes to the one in use.</summary>
    void UseOther()
    {
        if (Desk.Profile != _shown) Use();
    }

    void OnSaveAs(object sender, RoutedEventArgs e) => SaveAs();

    void SaveAs()
    {
        string idea = $"My {ModeText.Title(Flow.Settings.Current?.Mode ?? Mode.Gaming)} sound";
        if (NoticeWindow.AskName(Shell, "Name this profile", "It keeps the sound exactly as it is now.", "Save", idea) is { } name && Desk.SaveAs(name) is { } p) Pick(p);
    }

    void OnStar(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } p) return;
        StarGlyph.Solid = Star.IsChecked == true ? StarGlyph.Data : null;
        Desk.SetFavorite(p, Star.IsChecked == true);
    }

    void OnDuplicate(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } p) return;
        Keep();
        Pick(Desk.Duplicate(p));
    }

    void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } p) return;
        if (NoticeWindow.Ask(Shell, $"Delete \"{p.Name}\"?", p == Desk.Profile ? "Your mic keeps the sound it has now." : "This can't be undone.", "Delete", "Cancel")) Desk.Delete(p);
    }

    // ---------------------------------------------------------------- files

    void OnExport(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } p) return;
        Keep();
        var d = new SaveFileDialog { Title = "Export profile", Filter = FileFilter, DefaultExt = ProfileFile.Extension, FileName = ProfileFile.FileName(p.Name) };
        if (d.ShowDialog(Shell) != true) return;
        try { File.WriteAllBytes(d.FileName, ProfileFile.Write(p.Share())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NoticeWindow.Tell(Shell, "Couldn't save the file", "Pick another folder and try again.", problem: true);
        }
    }

    void OnImport(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Import profiles", Filter = FileFilter, Multiselect = true };
        if (d.ShowDialog(Shell) == true) Import(d.FileNames);
    }

    /// <summary>Adds each file that is a valid profile, shows the last one, and says what was wrong with the others.</summary>
    internal void Import(IEnumerable<string> files)
    {
        Profile? last = null;
        var problems = new List<string>();
        foreach (var file in files)
        {
            try { last = Desk.Add(ProfileFile.ReadFile(file)); }
            catch (ProfileFileException ex) { problems.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        if (last is not null) Pick(last);
        if (problems.Count > 0)
            NoticeWindow.Tell(Shell, problems.Count == 1 ? "This file can't be used" : $"{problems.Count} files can't be used",
                string.Join("\n", problems.Take(5)), problem: true);
    }

    static string[] Dropped(DragEventArgs e) =>
        (e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>()).Where(f => f.EndsWith(ProfileFile.Extension, StringComparison.OrdinalIgnoreCase)).ToArray();

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        // Afterwards, so a message about it doesn't hold up the window the file came from.
        if (Dropped(e) is { Length: > 0 } files) Dispatcher.BeginInvoke(() => Import(files));
    }

    // ---------------------------------------------------------------- the app that brings it along

    void FillApps(bool open)
    {
        var current = _shown?.App;
        var list = new List<AppChoice> { new(null, "Off") };
        if (current is not null) list.Add(new(current, current));
        if (open)
        {
            list.AddRange(RunningApps.WithWindows().Where(a => !a.Equals(current, StringComparison.OrdinalIgnoreCase))
                .Select(a => new AppChoice(a, a, Desk.Profiles.FirstOrDefault(p => p != _shown && a.Equals(p.App, StringComparison.OrdinalIgnoreCase)) is { } other ? other.Name : "")));
            list.Add(new(null, "Another app…", Pick: true));
        }
        bool was = _filling;
        _filling = true;
        AppPicker.ItemsSource = list;
        AppPicker.SelectedItem = list.First(a => a.App == current && !a.Pick);
        _filling = was;
    }

    void OnAppsOpened(object? sender, EventArgs e) => FillApps(open: true);

    void OnAppPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _shown is not { } p || AppPicker.SelectedItem is not AppChoice c) return;
        if (!c.Pick)
        {
            Desk.SetApp(p, c.App);
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            var d = new OpenFileDialog { Title = "Pick the app", Filter = "Apps (*.exe)|*.exe", DereferenceLinks = true };
            // Only its name is kept.
            if (d.ShowDialog(Shell) == true) Desk.SetApp(p, Path.GetFileName(d.FileName));
            FillApps(open: false);
        });
    }

#if DEBUG
    internal void Demo(string state)
    {
        if (state is "other" or "tuned") Pick(Desk.Profiles.First(p => p.FromOthers));
        if (state == "tuned")
        {
            Preview.Choose(true);
            ShowActions();
        }
        if (state == "other") Preview.Demo();
        if (state == "import")
        {
            var file = Path.Combine(Path.GetTempPath(), $"mintmic-snapshot-{Environment.ProcessId}.mintmic");
            File.WriteAllBytes(file, ProfileFile.Write(Desk.Profiles.First(p => p.FromOthers).Share() with { Name = "Imported from a file" }));
            Import(new[] { file });
            File.Delete(file);
        }
        if (state == "fields")
        {
            UpdateLayout();
            Scroll.ScrollToBottom();
        }
    }
#endif
}
