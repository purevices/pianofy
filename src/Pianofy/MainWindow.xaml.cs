using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Pianofy.Engine;

namespace Pianofy;

public partial class MainWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    readonly KeyboardOutput keyboard = new();
    IPiano synth;
    readonly Player player;
    List<SongEntry> songs = [];

    SongEntry? current;
    string? sheetText;
    SongPrefs prefs = new();
    readonly TapTempo taps = new();
    (double Bpm, double PerBeat, double Speed, string? Auto)? beforeGuess;
    /// <summary>The guess menu is kept, with a function that fills in each row, because making it is the slowest part of opening it.</summary>
    ContextMenu? guessMenu;
    readonly List<Action<double, double>> guessRows = [];
    TargetWindow? target;
    bool loading = true, mini;
    Rect fullBounds;
    string? message;
    Button? capturing;
    nint handle;

    public MainWindow()
    {
        App.UseTheme(settings.Dark);
        InitializeComponent();
        var sounds = Pianos.Names();
        Sound.ItemsSource = sounds;
        Sound.SelectedItem = settings.Sound is { } chosen && sounds.Contains(chosen) ? chosen : sounds[0];
        synth = Pianos.Create((string)Sound.SelectedItem);
        player = new Player(settings.SendKeys ? keyboard : synth);
        Roll.Player = Seek.Player = player;
        Seek.Seeked += () => Roll.InvalidateVisual();
        player.Finished += () => Dispatcher.BeginInvoke(OnFinished);
        player.Failed += e => Dispatcher.BeginInvoke(() => message = e.Message);


        ShowSettings();
        BuildShortcutRows();
        loading = false;

        if (settings.Folder == AppSettings.DefaultFolder && !Directory.Exists(settings.Folder))
            Try(() => Library.AddStarterSongs(settings.Folder), "Couldn't create the song folder");
        RefreshSongs();
        LoadSong(settings.LastSong is { } last && File.Exists(last) ? EntryFor(last) : songs.FirstOrDefault());
        View(Source.All);

        CompositionTarget.Rendering += (_, _) => OnFrame();
        Activated += (_, _) => RefreshSongs();
        PreviewKeyDown += OnPreviewKey;
        Native.UsePreciseTiming();
        if (!settings.SendKeys) synth.Open();
        player.Start();
    }

    // ---- window ----
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)!.AddHook(OnMessage);
        RegisterShortcuts();
        StyleTitleBar(this);
        FindTarget();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        CommitFocusedField();
        SaveSpeed();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        player.Dispose();
        synth.Dispose();
        UnregisterShortcuts();
        settings.LastSong = current?.Path;
        try { settings.Save(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        base.OnClosed(e);
    }

    void StyleTitleBar(Window w) => Native.StyleTitleBar(new WindowInteropHelper(w).EnsureHandle(), settings.Dark,
        ((SolidColorBrush)w.Background).Color);

    void FlipTheme(object s, RoutedEventArgs e)
    {
        settings.Dark = !settings.Dark;
        App.UseTheme(settings.Dark);
        guessMenu = null; // A closed menu keeps its old colours.
        StyleTitleBar(this);
        ShowToggles();
    }

    void TogglePin(object s, RoutedEventArgs e)
    {
        settings.OnTop = !settings.OnTop;
        ShowToggles();
    }

    void ToggleMini(object s, RoutedEventArgs e)
    {
        CommitFocusedField();
        mini = !mini;
        var full = mini ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Visibility = StatusBar.Visibility = LibraryPane.Visibility = HeaderButtons.Visibility = RollArea.Visibility = Controls.Visibility = RightTools.Visibility = NoteBox.Visibility = full;
        RollRow.Height = mini ? new(0) : new(1, GridUnitType.Star);
        PlayerCard.Margin = mini ? new(0, 10, 0, 10) : new(0);
        SongTitle.FontSize = mini ? 15 : 18;
        if (mini)
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            fullBounds = new(Left, Top, Width, Height);
            MinWidth = MinHeight = 0;
            ResizeMode = ResizeMode.CanMinimize;
            Width = 480;
            SizeToContent = SizeToContent.Height;
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            ResizeMode = ResizeMode.CanResize;
            (Left, Top, Width, Height) = (fullBounds.X, fullBounds.Y, fullBounds.Width, fullBounds.Height);
            (MinWidth, MinHeight) = (1090, 680);
        }
        ShowToggles();
    }

    // ---- library ----
    void RefreshSongs()
    {
        List<string> files;
        try { files = Library.Scan(settings.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = "Couldn't read the song folder: " + e.Message; return; }
        if (current is not null && !File.Exists(current.Path)) LoadSong(null);
        if (files.SequenceEqual(songs.Select(s => s.Path))) return;
        songs = [.. files.Select(EntryFor)];
        ShowSources();
        ShowList();
    }

    void SearchChanged(object s, TextChangedEventArgs e) => ShowList();

    void LoadSong(SongEntry? entry)
    {
        // Clear the old song first, so a failed load cannot save its settings into another file.
        CommitFocusedField();
        SaveSpeed();
        current = null;
        sheetText = null;
        prefs = new();
        beforeGuess = null;
        guessMenu?.IsOpen = false; // A playlist can move on while it is open.
        message = null;
        Song? song = null;
        if (entry is not null)
            try
            {
                string? text = entry.IsMidi ? null : File.ReadAllText(entry.Path);
                prefs = Library.ReadPrefs(entry.Path, text, settings);
                song = Library.Read(entry.Path, text, prefs);
                sheetText = text;
                current = entry;
                bool untuned = prefs.Untuned, worked = Library.AutoTempo(song, prefs);
                if (song.Notes.Length == 0) message = "This sheet has no notes. Use Edit to paste some in.";
                else if (song.Skipped > 0) message = $"{song.Skipped} characters in this sheet are not piano keys and will be silent.";
                else if (untuned && worked) message = $"Tempo set automatically: {prefs.Bpm} BPM.";
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                message = $"Couldn't open {entry.Name}: {e.Message}";
            }
        ShowSpeed();
        player.Load(song, CurrentSettings(newSeed: true));
        ShowSong();
    }

    void ShowSong()
    {
        loading = true;
        var song = player.Song;
        bool sheet = song is { IsMidi: false };
        SongTitle.Text = song is null ? "Pick a song" : current!.Artist.Length > 0 ? $"{current.Name}, {current.Artist}" : current.Name;
        NoteBox.Text = prefs.Note;
        NoteBox.IsEnabled = FavButton.IsEnabled = song is not null;
        PlayButton.IsEnabled = StopButton.IsEnabled = LoopButton.IsEnabled = song is { Notes.Length: > 0 };
        EditButton.IsEnabled = sheet;
        SheetTempo.Visibility = song is { IsMidi: true } ? Visibility.Collapsed : Visibility.Visible;
        SheetTempo.IsEnabled = TapButton.IsEnabled = GuessButton.IsEnabled = sheet;
        TapButton.Visibility = GuessButton.Visibility = SheetTempo.Visibility;
        MidiTempo.Visibility = song is { IsMidi: true } ? Visibility.Visible : Visibility.Collapsed;
        bool auto = sheet && prefs.Auto is not null && !song!.ChangesTempo;
        Light(GuessButton, auto, "Text");
        GuessButton.Content = auto ? "Auto" : "Guess";
        Bpm.Text = prefs.Bpm.ToString("0.##");
        PerBeat.Text = prefs.PerBeat.ToString("0.###");
        LengthBox.Text = song is null ? "" : Clock(song.Length * prefs.SlotSeconds);
        Timing.SelectedIndex = prefs.Spaced ? 1 : 0;
        TransposeText.Text = prefs.Transpose.ToString("+0;\u22120;0");
        FavButton.Content = current?.Favorite == true ? "\uE735" : "\uE734";
        loading = false;
        ShowLoop();
        Redraw();
    }

    void ToggleFavorite(object s, RoutedEventArgs e)
    {
        if (current is null) return;
        SetFavorite(current, !current.Favorite);
    }

    void ChooseFolder(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = settings.Folder, Title = "Choose the folder with your songs" };
        if (dialog.ShowDialog(this) != true) return;
        settings.Folder = dialog.FolderName;
        RefreshSongs();
        View(Source.All);
        if (current is null) { playingFrom = viewing; LoadSong(songs.FirstOrDefault()); ShowList(); }
    }

    void ImportClick(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Songs|*.txt;*.mid;*.midi|All files|*.*", Title = "Import songs" };
        if (dialog.ShowDialog(this) == true) Import(dialog.FileNames);
    }

    void OnDragOver(object s, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDrop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Import(files);
    }

    void Import(string[] files)
    {
        string? last = null;
        var added = new List<string>();
        string? problem = null;
        foreach (string file in files)
        {
            if (!File.Exists(file) || !Library.IsSong(file)) { problem = $"{Path.GetFileName(file)} is not a .txt or .mid file."; continue; }
            Try(() => { Directory.CreateDirectory(settings.Folder); last = Library.Import(file, settings.Folder); added.Add(last); }, "Couldn't import " + Path.GetFileName(file));
        }
        // Everything dropped on a playlist belongs in it, not only the last file.
        if (last is not null) Open(last, added);
        if (problem is not null) message = problem;
    }

    /// <param name="added">New songs, which join the playlist being viewed. Empty after editing an old one.</param>
    void Open(string path, List<string> added)
    {
        RefreshSongs();
        if (viewing.Playlist is { } list && added.Count > 0) { foreach (string p in added) list.Add(p); Try(settings.Save, "Couldn't save your playlists"); }
        else if (added.Count > 0) viewing = Source.All;
        Search.Clear();
        var entry = EntryFor(path);
        if (added.Count > 0) playingFrom = viewing;
        LoadSong(entry);
        ShowSources();
        ShowList();
        if (shown.Contains(entry)) Songs.ScrollIntoView(entry);
    }

    void NewSheet(object s, RoutedEventArgs e) => EditFile(null);
    void EditSheet(object s, RoutedEventArgs e) { if (current is not null) EditFile(current.Path); }

    /// <param name="searched">The song being looked up in the browser, whose sheet is saved once copied.</param>
    void EditFile(string? path, string? searched = null)
    {
        CommitFocusedField();
        SaveSpeed();
        SheetEditor? editor = null;
        Try(() => editor = new(settings.Folder, path) { Owner = this, Topmost = Topmost }, "Couldn't open the sheet");
        if (editor is null) return;
        if (searched is not null) editor.WaitForCopy(searched);
        StyleTitleBar(editor);
        if (editor.ShowDialog() != true) return;
        current = null; // The old text is out of date, so nothing should be saved from it.
        Open(editor.SavedPath!, path is null ? [editor.SavedPath!] : []);
    }

    // ---- song settings ----
    void SavePrefs()
    {
        if (current is not null)
            Try(() => sheetText = Library.WritePrefs(current.Path, sheetText, prefs, settings), "Couldn't save this song's settings");
    }

    /// <summary>Speed can change many times a second, so it is saved when leaving the song.</summary>
    void SaveSpeed()
    {
        double speed = Math.Round(Speed.Value) / 100;
        if (current is null || speed == prefs.Speed || !File.Exists(current.Path)) return;
        prefs.Speed = speed;
        SavePrefs();
    }

    void CommitOnEnter(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    void CommitFocusedField()
    {
        if (Keyboard.FocusedElement is TextBox box && box != Search) Keyboard.ClearFocus();
    }

    void CommitNote(object s, RoutedEventArgs e)
    {
        if (loading || current is null || NoteBox.Text.Trim() == prefs.Note) return;
        prefs.Note = NoteBox.Text.Trim();
        SavePrefs();
    }

    void CommitTempo(object s, RoutedEventArgs e)
    {
        if (loading || current is null) return;
        // Untouched boxes show rounded values, so only read the ones that changed.
        if (Bpm.Text != prefs.Bpm.ToString("0.##") || PerBeat.Text != prefs.PerBeat.ToString("0.###"))
        {
            bool ok = TryNumber(Bpm.Text, 1, 2000, out double bpm) & TryNumber(PerBeat.Text, 0.05, 64, out double per);
            if (ok)
            {
                if (PerBeat.Text != prefs.PerBeat.ToString("0.###")) prefs.PerBeat = per;
                // The real BPM of a song whose beat was only guessed: find the beat that goes with it.
                else if (prefs.Auto is not null && player.Song is { } song && TempoGuess.Of(song) is { } guess) prefs.PerBeat = guess.PerBeatAt(bpm);
                if (Bpm.Text != prefs.Bpm.ToString("0.##")) prefs.Bpm = bpm;
                message = null;
                TempoChanged();
            }
            else message = "BPM must be 1 to 2000, and notes per beat 0.05 to 64.";
        }
        ShowSong();
    }

    void CommitLength(object s, RoutedEventArgs e)
    {
        if (loading || current is null || player.Song is not { Length: > 0 } song) return;
        if (LengthBox.Text != Clock(song.Length * prefs.SlotSeconds))
        {
            double? seconds = ParseClock(LengthBox.Text);
            double per = seconds is > 0 ? song.Length * 60 / (prefs.Bpm * seconds.Value) : 0;
            if (per is >= 0.05 and <= 64) { prefs.PerBeat = per; message = null; TempoChanged(); }
            else message = seconds is null ? "Type the length as minutes and seconds, like 2:34." : "That length needs a different BPM first.";
        }
        ShowSong();
    }

    void TapClick(object s, RoutedEventArgs e)
    {
        if (current is null) return;
        double? step = taps.Tap(Environment.TickCount64 / 1000.0);
        if (step is null) { message = $"Tap once for every note or chord. {TapTempo.Needed - taps.Count} more to go."; return; }
        prefs.PerBeat = Math.Clamp(60 / (prefs.Bpm * step.Value), 0.05, 64);
        TempoChanged();
        ShowSong();
        message = taps.Count < 16 ? $"Speed set from {taps.Count} taps. Keep going to 16 for the best result." : $"Speed set from {taps.Count} taps.";
    }

    /// <summary>Lists what this song's tempo would be as each kind of music.</summary>
    void GuessClick(object s, RoutedEventArgs e)
    {
        if (current is null || player.Song is not { IsMidi: false } song) return;
        if (song.ChangesTempo) { message = "This sheet already sets its tempo with #BPM lines."; return; }
        if (TempoGuess.Of(song) is not { } guess) { message = "There are too few notes here to guess from."; return; }

        if (guessMenu is null)
        {
            guessRows.Clear();
            guessMenu = new() { PlacementTarget = GuessButton, Placement = PlacementMode.Top, HorizontalOffset = -16 };
            foreach (var genre in Genre.All)
                AddRow(genre.Name, () =>
                {
                    var before = beforeGuess ?? (prefs.Bpm, prefs.PerBeat, Speed.Value / 100, prefs.Auto);
                    var (bpm, perBeat) = TempoGuess.Of(player.Song!)!.Value.As(genre);
                    SetTempo(bpm, perBeat, 1, genre.Name);
                    beforeGuess = before;
                    message = $"Guessed {bpm} BPM from the notes.";
                });
            AddRow("Undo guess", () =>
            {
                if (beforeGuess is var (bpm, perBeat, speed, auto)) SetTempo(bpm, perBeat, speed, auto);
                message = null;
            });
        }
        foreach (var (genre, show) in Genre.All.Zip(guessRows)) { var (bpm, perBeat) = guess.As(genre); show(bpm, perBeat); }
        if (beforeGuess is var (oldBpm, oldPerBeat, _, _)) guessRows[^1](oldBpm, oldPerBeat);
        ((MenuItem)guessMenu.Items[^1]!).Visibility = beforeGuess is null ? Visibility.Collapsed : Visibility.Visible;
        guessMenu.IsOpen = true;

        void AddRow(string name, Action pick)
        {
            var row = new DockPanel { Width = 290 };
            var tick = new TextBlock { Width = 24, TextAlignment = TextAlignment.Right, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            var (length, tempo) = (Value(48), Value(80));
            foreach (var part in new[] { tick, length, tempo }) { DockPanel.SetDock(part, Dock.Right); row.Children.Add(part); }
            row.Children.Add(new TextBlock { Text = name });
            var item = new MenuItem { Header = row };
            item.Click += (_, _) => pick();
            guessMenu.Items.Add(item);
            guessRows.Add((bpm, perBeat) =>
            {
                tick.Text = name == prefs.Auto ? "\uE73E" : "";
                tempo.Text = $"{bpm:0.##} BPM";
                length.Text = Clock(player.Song!.Length * 60 / (bpm * perBeat));
                AutomationProperties.SetName(item, $"{name}, {tempo.Text}, {length.Text}");
            });
        }

        TextBlock Value(double width)
        {
            var value = new TextBlock { Width = width, Style = (Style)FindResource("Value"), FontWeight = FontWeights.Normal };
            value.SetResourceReference(ForegroundProperty, "Muted");
            return value;
        }
    }

    void SetTempo(double bpm, double perBeat, double speed, string? auto)
    {
        (prefs.Bpm, prefs.PerBeat, prefs.Speed) = (bpm, perBeat, speed);
        ShowSpeed();
        TempoChanged(auto);
        ShowSong();
    }

    void ShowSpeed()
    {
        loading = true;
        Speed.Value = Math.Round(prefs.Speed * 100);
        loading = false;
        ShowSettingText();
    }

    /// <param name="auto">The genre it was worked out for, or null if someone set it.</param>
    void TempoChanged(string? auto = null)
    {
        prefs.Auto = auto;
        beforeGuess = null;
        SavePrefs();
        if (player.Song is { ChangesTempo: true }) Reparse(); else player.Apply(CurrentSettings());
    }

    /// <summary>Rereads the sheet when its slot positions change, which starts the song over.</summary>
    void Reparse() => player.Load(Library.Read(current!.Path, sheetText, prefs), CurrentSettings());

    void TimingChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading || current is null || player.Song is not { } song) return;
        double seconds = song.Length * prefs.SlotSeconds;
        prefs.Spaced = Timing.SelectedIndex == 1;
        beforeGuess = null;
        message = null;
        song = Library.Read(current.Path, sheetText, prefs);
        // The rhythm changes but the song should still last as long.
        if (!Library.AutoTempo(song, prefs) && seconds > 0) prefs.PerBeat = Math.Clamp(song.Length * 60 / (prefs.Bpm * seconds), 0.05, 64);
        SavePrefs();
        player.Load(song, CurrentSettings());
        ShowSong();
    }

    void TransposeDown(object s, RoutedEventArgs e) => SetTranspose(prefs.Transpose - 1);
    void TransposeUp(object s, RoutedEventArgs e) => SetTranspose(prefs.Transpose + 1);
    void BestFit(object s, RoutedEventArgs e) { if (player.Song is { } song) SetTranspose(PianoLayout.BestTranspose(song.Notes)); }
    void SetTranspose(int value)
    {
        if (current is null) return;
        prefs.Transpose = Math.Clamp(value, -24, 24);
        SavePrefs();
        player.Apply(CurrentSettings());
        ShowSong();
    }

    PlaySettings CurrentSettings(bool newSeed = false) => new(
        UnitSeconds: current?.IsMidi == true ? 1 : prefs.SlotSeconds,
        Speed: Speed.Value / 100, Hold: settings.Hold, Feel: settings.Feel, Mistakes: settings.Mistakes,
        Transpose: prefs.Transpose, Seed: newSeed ? Random.Shared.Next() : player.Settings.Seed, Expressive: settings.Expressive);

    // ---- app settings ----
    void ShowSettings()
    {
        Feel.Value = settings.Feel * 100;
        Mistakes.Value = settings.Mistakes * 100;
        Hold.Value = settings.Hold * 100;
        CountIn.Value = settings.CountIn;
        ShiftHold.Value = settings.ShiftMs;
        FocusBox.IsChecked = settings.RequireFocus;
        ExpressiveBox.IsChecked = settings.Expressive;
        (settings.SendKeys ? KeysMode : ListenMode).IsChecked = true;
        ShowOutputRow();
        ShowSettingText();
        ShowToggles();
    }

    void ShowSettingText()
    {
        SpeedText.Text = $"{Speed.Value:0}%";
        FeelText.Text = $"{Feel.Value:0}%";
        MistakesText.Text = $"{Mistakes.Value:0}%";
        HoldText.Text = $"{Hold.Value:0}%";
        CountText.Text = $"{CountIn.Value:0} s";
        ShiftText.Text = $"{ShiftHold.Value:0} ms";
        keyboard.RequireFocus = settings.RequireFocus;
        keyboard.ShiftMs = settings.ShiftMs;
    }

    void ShowToggles()
    {
        Topmost = settings.OnTop || mini;
        ThemeButton.Content = settings.Dark ? "\uE706" : "\uE708";
        PinButton.Content = settings.OnTop ? "\uE840" : "\uE718";
        PinButton.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        MiniButton.Content = mini ? "\uE740" : "\uE73F";
        MiniButton.ToolTip = mini ? "Full window" : "Mini player";
        AutomationProperties.SetName(MiniButton, mini ? "Full window" : "Mini player");
        Light(PinButton, settings.OnTop);
        RepeatButton.Content = settings.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        Light(RepeatButton, settings.Repeat != RepeatMode.Off);
        RepeatButton.ToolTip = settings.Repeat switch { RepeatMode.One => "Repeating this song", RepeatMode.All => "Repeating the whole list", _ => "Repeat is off" };
        player?.RepeatSong = settings.Repeat == RepeatMode.One;
    }

    static void Light(Button button, bool on, string off = "Muted")
    {
        button.SetResourceReference(ForegroundProperty, on ? "Text" : off);
        if (on) button.SetResourceReference(BackgroundProperty, "Wash"); else button.ClearValue(BackgroundProperty);
    }

    void PlaySettingChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        settings.Feel = Feel.Value / 100;
        settings.Mistakes = Mistakes.Value / 100;
        settings.Hold = Hold.Value / 100;
        ShowSettingText();
        player.Apply(CurrentSettings());
        Redraw();
    }

    void ExpressiveChanged(object s, RoutedEventArgs e)
    {
        settings.Expressive = ExpressiveBox.IsChecked == true;
        player.Apply(CurrentSettings());
    }

    void WindowSettingChanged(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.RequireFocus = FocusBox.IsChecked == true;
        settings.CountIn = (int)CountIn.Value;
        settings.ShiftMs = (int)ShiftHold.Value;
        ShowSettingText();
    }

    void CycleRepeat(object s, RoutedEventArgs e) { settings.Repeat = (RepeatMode)(((int)settings.Repeat + 1) % 3); ShowToggles(); }

    void OpenSettings(object s, RoutedEventArgs e) => SettingsPopup.IsOpen = true;

    // ---- target window ----
    void RefreshTargets(object? s, EventArgs e)
    {
        loading = true;
        var items = new List<object> { "Any window I click" };
        items.AddRange(Native.Windows());
        Target.ItemsSource = items;
        Target.SelectedItem = items.OfType<TargetWindow>().FirstOrDefault(w => w.Handle == target?.Handle) ?? items[0];
        loading = false;
    }

    void TargetChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading) return;
        SetTarget(Target.SelectedItem as TargetWindow);
        settings.TargetTitle = target?.Title;
        settings.TargetProcess = target?.Process;
        if (target is not null) KeysMode.IsChecked = true;
    }

    void SetTarget(TargetWindow? w) { target = w; keyboard.Target = w?.Handle ?? 0; }

    /// <summary>Finds the remembered window again after it, or Pianofy, has restarted.</summary>
    void FindTarget()
    {
        if (settings.TargetProcess is null || (target is not null && Native.IsWindow(target.Handle))) return;
        SetTarget(Native.Windows().Where(w => w.Process == settings.TargetProcess)
            .OrderByDescending(w => w.Title == settings.TargetTitle).FirstOrDefault());
        RefreshTargets(null, EventArgs.Empty);
    }

    void OutputChanged(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.SendKeys = KeysMode.IsChecked == true;
        if (player.State is not (PlayState.Stopped or PlayState.Paused)) player.Pause();
        if (!settings.SendKeys) synth.Open();
        player.SetOutput(settings.SendKeys ? keyboard : synth);
        ShowOutputRow();
    }

    void ShowOutputRow()
    {
        SoundRow.Visibility = settings.SendKeys ? Visibility.Collapsed : Visibility.Visible;
        TargetRow.Visibility = settings.SendKeys ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A song that is playing waits for the new piano and carries on.</summary>
    void SoundChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading) return;
        settings.Sound = (string)Sound.SelectedItem;
        var old = synth;
        synth = Pianos.Create(settings.Sound);
        message = null;
        if (!settings.SendKeys)
        {
            synth.Open();
            player.SetOutput(synth);
        }
        old.Dispose();
    }

    // ---- transport ----
    void PlayClick(object s, RoutedEventArgs e) => TogglePlay();
    void StopClick(object s, RoutedEventArgs e) => player.Stop();
    void Previous(object s, RoutedEventArgs e)
    {
        if (player.Position > 3 * player.Settings.UnitsPerSecond) player.Seek(0); else Step(-1);
    }
    void Next(object s, RoutedEventArgs e) => Step(1);

    void TogglePlay()
    {
        if (player.State is PlayState.Stopped or PlayState.Paused) Play(); else player.Pause();
    }

    void Play()
    {
        CommitFocusedField();
        message = null;
        if (!settings.SendKeys) { player.Play(); return; }
        FindTarget();
        if (settings.TargetProcess is not null && target is null)
        {
            message = $"{settings.TargetTitle} isn't open. Start it, or choose another window.";
            return;
        }
        bool fromHere = Native.OwnWindowFocused();
        if (fromHere && target is not null) Native.Activate(target.Handle);
        player.Play(fromHere ? settings.CountIn : 0);
    }

    void Step(int by)
    {
        var list = SongsOf(playingFrom);
        if (list.Count == 0) return;
        bool playing = player.State is PlayState.Playing or PlayState.Waiting or PlayState.CountIn;
        int at = current is null ? -1 : list.IndexOf(current);
        var next = list[((at < 0 ? 0 : at + by) + list.Count) % list.Count];
        LoadSong(next);
        ShowList();
        if (shown.Contains(next)) Songs.ScrollIntoView(next);
        if (playing) player.Play();
    }

    void OnFinished()
    {
        // The user may have started something else before this message arrived.
        if (player.State != PlayState.Stopped || current is null) return;
        // A playlist plays through on its own. The whole library only does so when repeat is on.
        var list = SongsOf(playingFrom);
        bool more = playingFrom != Source.All && list.IndexOf(current) is >= 0 and var at && at < list.Count - 1;
        if (settings.Repeat != RepeatMode.All && !more) return;
        Step(1);
        player.Play();
    }

    void CycleLoop(object s, RoutedEventArgs e)
    {
        double at = player.Position;
        if (player.LoopStart is not double start) player.SetLoop(at, null);
        else if (player.LoopEnd is null && at > start + 0.1 * player.Settings.UnitsPerSecond) player.SetLoop(start, at);
        else player.SetLoop(null, null);
        ShowLoop();
        Redraw();
    }

    void ShowLoop() => LoopButton.Content = player.LoopStart is null ? "Loop from here" : player.LoopEnd is null ? "Loop to here" : "Clear loop";

    // ---- display ----
    PlayState shownState = (PlayState)(-1);

    void OnFrame()
    {
        var state = player.State;
        if (state != shownState)
        {
            shownState = state;
            bool active = state is not (PlayState.Stopped or PlayState.Paused);
            PlayButton.Content = active ? "\uE769" : "\uE768";
            PlayButton.ToolTip = $"{(active ? "Pause" : "Play")} ({settings.PlayKey})";
            AutomationProperties.SetName(PlayButton, active ? "Pause" : "Play");
            Redraw();
        }
        if (state == PlayState.Playing) Redraw();
        Set(BigCount, state == PlayState.CountIn ? Math.Ceiling(player.CountInLeft).ToString("0") : "");
        Set(Status, StatusText(state));
        double rate = player.Settings.UnitsPerSecond;
        Set(Time, $"{Clock(player.Position / rate)} / {Clock((player.Song?.Length ?? 0) / rate)}");
    }

    static void Set(TextBlock block, string text) { if (block.Text != text) block.Text = text; }

    string StatusText(PlayState state)
    {
        string where = target?.Title ?? "the window you click";
        return state switch
        {
            PlayState.CountIn => $"Starting in {Math.Ceiling(player.CountInLeft):0}" + (target is null ? ". Click the window to play into." : ""),
            PlayState.Waiting when !settings.SendKeys => "Starting the piano sound",
            PlayState.Waiting => $"Waiting for {where} to be in front",
            _ when message is not null => message,
            PlayState.Playing => settings.SendKeys ? "Pressing keys" : "Playing here",
            PlayState.Paused => "Paused",
            _ => player.Song is null ? "" : $"{player.Song.Notes.Length:N0} notes",
        };
    }

    void Redraw() { Roll.InvalidateVisual(); Seek.InvalidateVisual(); }

    static string Clock(double seconds)
    {
        int s = (int)Math.Round(Math.Min(seconds, 359999));
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    internal static double? ParseClock(string text)
    {
        double total = 0;
        foreach (string part in text.Trim().Split(':'))
        {
            if (!TryNumber(part, 0, 36000, out double n)) return null;
            total = total * 60 + n;
        }
        return total;
    }

    internal static bool TryNumber(string text, double min, double max, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && value >= min && value <= max;

    void Try(Action action, string problem)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = $"{problem}: {e.Message}"; }
    }

    // ---- shortcuts ----
    (string Name, Func<Shortcut> Get, Action<Shortcut> Set, Action Run)[] Shortcuts =>
    [
        ("Play or pause", () => settings.PlayKey, k => settings.PlayKey = k, TogglePlay),
        ("Stop", () => settings.StopKey, k => settings.StopKey = k, player.Stop),
        ("Slower", () => settings.SlowerKey, k => settings.SlowerKey = k, () => Speed.Value -= 5),
        ("Faster", () => settings.FasterKey, k => settings.FasterKey = k, () => Speed.Value += 5),
        ("Previous song", () => settings.PreviousKey, k => settings.PreviousKey = k, () => Previous(this, new())),
        ("Next song", () => settings.NextKey, k => settings.NextKey = k, () => Next(this, new())),
    ];

    void BuildShortcutRows()
    {
        foreach (var (name, get, _, _) in Shortcuts)
        {
            var button = new Button { Content = get().ToString(), MinWidth = 88, Height = 30, FontSize = 12 };
            AutomationProperties.SetName(button, name + " shortcut");
            button.Click += (_, _) => { StopCapture(); UnregisterShortcuts(); capturing = button; button.Content = "Press keys"; };
            button.PreviewKeyDown += CaptureShortcut;
            button.LostKeyboardFocus += (_, _) => StopCapture();
            var row = new DockPanel { Margin = new(0, 0, 0, 6) };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            ShortcutRows.Children.Add(row);
        }
        ShowHints();
    }

    void ShowHints() => Hints.ItemsSource = Shortcuts.Take(4).Select(s => new { s.Name, Key = s.Get().ToString() }).ToList();

    void CaptureShortcut(object s, KeyEventArgs e)
    {
        if (capturing != s) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { StopCapture(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        var shortcut = new Shortcut(key, Keyboard.Modifiers & ~ModifierKeys.Windows);
        int index = ShortcutRows.Children.IndexOf((UIElement)((Button)s).Parent);
        if (!shortcut.IsSafe) { ShortcutInfo.Text = "Use a function key, or add Ctrl or Alt. Pianofy types letters and numbers itself."; return; }
        if (Shortcuts.Where((_, i) => i != index).Any(x => x.Get() == shortcut)) { ShortcutInfo.Text = $"{shortcut} is already used here."; return; }
        Shortcuts[index].Set(shortcut);
        ShortcutInfo.Text = "Saved.";
        ShowHints();
        shownState = (PlayState)(-1);
        StopCapture();
    }

    void StopCapture()
    {
        if (capturing is null) return;
        int index = ShortcutRows.Children.IndexOf((UIElement)capturing.Parent);
        capturing.Content = Shortcuts[index].Get().ToString();
        capturing = null;
        RegisterShortcuts();
    }

    void UnregisterShortcuts() { for (int i = 1; i <= Shortcuts.Length; i++) Native.UnregisterHotKey(handle, i); }

    void RegisterShortcuts()
    {
        UnregisterShortcuts();
        var taken = new List<string>();
        for (int i = 0; i < Shortcuts.Length; i++)
        {
            var k = Shortcuts[i].Get();
            // WPF's modifier values match the ones RegisterHotKey wants. 0x4000 ignores key repeat.
            if (!Native.RegisterHotKey(handle, i + 1, (uint)k.Modifiers | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(k.Key)))
                taken.Add(k.ToString());
        }
        if (taken.Count > 0) message = ShortcutInfo.Text = $"{string.Join(", ", taken)} is used by another app. Pick a different shortcut in Settings.";
    }

    nint OnMessage(nint window, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam >= 1 && wParam <= Shortcuts.Length) { Shortcuts[(int)wParam - 1].Run(); handled = true; }
        return 0;
    }

    void OnPreviewKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && !mini)
        {
            Search.Focus();
            Search.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Space || Keyboard.FocusedElement is TextBoxBase or ButtonBase or ComboBox) return;
        TogglePlay();
        e.Handled = true;
    }
}
