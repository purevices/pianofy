using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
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
    int lastListIndex = -1;
    string? sheetText;
    SongPrefs prefs = new();
    readonly TapTempo taps = new();
    /// <summary>The song's real BPM, if someone had typed it in before they started tapping.</summary>
    double tapBpm;
    /// <summary>What Undo goes back to.</summary>
    SongPrefs? beforeGuess;
    /// <summary>The guess menu is kept, with a function that fills in each row, because making it is the slowest part of opening it.</summary>
    ContextMenu? guessMenu;
    readonly List<Action<Song>> guessRows = [];
    TargetWindow? target;
    bool loading = true, mini;
    /// <summary>The test tune is loaded in place of a song, and this one comes back after it.</summary>
    bool testing;
    SongEntry? beforeTest;
    Rect fullBounds;
    string? message;
    Button? capturing;
    nint handle;

    public MainWindow()
    {
        App.UseTheme(settings.Dark);
        InitializeComponent();
        var sounds = Pianos.Choices();
        string chosen = settings.Sound is { } lastSound && sounds.Any(c => c.Name == lastSound) ? lastSound : Pianos.Names()[0];
        piano = Pianos.IsHere(chosen) ? chosen : Pianos.Names()[0];
        ShowSounds(chosen);
        synth = Pianos.Create(piano);
        synth.Volume = settings.Muted ? 0 : settings.Volume;
        player = new Player(settings.SendKeys ? keyboard : synth);
        Roll.Player = Seek.Player = player;
        Seek.Seeked += OnFrame;
        player.Finished += () => Dispatcher.BeginInvoke(OnFinished);
        player.Failed += e => Dispatcher.BeginInvoke(() => message = e.Message);

        FitWindowToScreen();
        VersionText.Text = "v" + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.2.0");
        ShowSettings();
        BuildShortcutRows();
        loading = false;

        if (settings.Folder == AppSettings.DefaultFolder && !Directory.Exists(settings.Folder))
            Try(() => Library.AddStarterSongs(settings.Folder), "Couldn't create the song folder");
        RefreshSongs();
        LoadSong(settings.LastSong is { } last && File.Exists(last) ? EntryFor(last) : songs.FirstOrDefault());
        if (AppSettings.LoadWarning is { } warn) message = warn;
        if (piano != chosen) GetPiano(chosen, false); // Chosen in an older version, which came with all of them.
        View(Source.All);

        clock.Tick += (_, _) => OnFrame();
        clock.Start();
        Activated += (_, _) => RefreshSongs();
        PreviewKeyDown += OnPreviewKey;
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
        getting?.Cancel();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!mini && WindowState == WindowState.Normal)
        {
            settings.WindowLeft = Left;
            settings.WindowTop = Top;
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
        }
        clock.Stop();
        listener?.Dispose();
        player.Dispose();
        synth.Dispose();
        UnregisterShortcuts();
        settings.LastSong = (testing ? beforeTest : current)?.Path;
        Library.Mark(settings);
        try { settings.Save(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        base.OnClosed(e);
    }

    void FitWindowToScreen()
    {
        Rect area = SystemParameters.WorkArea;
        double w = Math.Clamp(settings.WindowWidth ?? 1240, Math.Min(MinWidth, area.Width), area.Width);
        double h = Math.Clamp(settings.WindowHeight ?? 820, Math.Min(MinHeight, area.Height), area.Height);
        Width = w;
        Height = h;
        double left = settings.WindowLeft ?? (area.Left + (area.Width - w) / 2);
        double top = settings.WindowTop ?? (area.Top + (area.Height - h) / 2);
        Left = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - w));
        Top = Math.Clamp(top, area.Top, Math.Max(area.Top, area.Bottom - h));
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
            (MinWidth, MinHeight) = (1090, 600);
        }
        ShowToggles();
    }

    // ---- library ----
    void RefreshSongs()
    {
        List<string> files;
        try { files = Library.Scan(settings.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = "Couldn't read the song folder: " + e.Message; return; }
        bool same = files.SequenceEqual(songs.Select(s => s.Path));
        // Songs moved or renamed in File Explorer keep their playlists, their star and their settings.
        var moved = same ? [] : Library.Relink(settings, files);
        foreach (var (from, to) in moved) { entries.Remove(from); EntryFor(to).Favorite = settings.Favorites.Contains(to); }
        if (current is not null && !File.Exists(current.Path)) LoadSong(moved.TryGetValue(current.Path, out string? now) ? EntryFor(now) : null);
        if (same) return;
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
        ForgetRecording();
        testing = false;
        current = null;
        sheetText = null;
        prefs = new();
        beforeGuess = null;
        guessMenu?.IsOpen = false; // A playlist can move on while it is open.
        message = null;
        Song? song = null;
        if (entry is not null)
        {
            int idx = SongsOf(playingFrom).IndexOf(entry);
            if (idx >= 0) lastListIndex = idx;
            try
            {
                string? text = entry.IsMidi ? null : Library.ReadText(entry.Path);
                prefs = Library.ReadPrefs(entry.Path, text, settings);
                song = Library.Read(entry.Path, text, prefs);
                sheetText = text;
                current = entry;
                bool untuned = prefs.Untuned, worked = Library.AutoTempo(song, prefs);
                if (song.Notes.Length == 0) message = "This sheet has no notes. Use Edit to paste some in.";
                else if (song.Doubts is { } doubts) message = doubts;
                else if (untuned && worked) message = prefs.Said switch
                {
                    (> 0 and var length, _) => $"The sheet says it lasts {Clock(length)}, so it does.",
                    (_, > 0 and var bpm) => $"The sheet says {bpm:0.##} BPM, so that is its tempo.",
                    _ => $"Tempo worked out: {prefs.Bpm:0.##} BPM. If it sounds wrong, tap along to the real song.",
                };
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                message = $"Couldn't open {entry.Name}: {e.Message}";
            }
        }
        ShowSpeed();
        player.Load(song, CurrentSettings(newSeed: true));
        ShowSong();
    }

    void ShowSong()
    {
        loading = true;
        var song = player.Song;
        bool sheet = song is { IsMidi: false } && !testing;
        SongTitle.Text = testing ? "Test tune" : song is null ? "Pick a song" : current!.Artist.Length > 0 ? $"{current.Name}, {current.Artist}" : current.Name;
        NoteBox.Text = prefs.Note;
        NoteBox.IsEnabled = FavButton.IsEnabled = current is not null;
        PlayButton.IsEnabled = StopButton.IsEnabled = LoopButton.IsEnabled = song is { Notes.Length: > 0 };
        EditButton.IsEnabled = sheet;
        SheetTempo.Visibility = song is { IsMidi: true } ? Visibility.Collapsed : Visibility.Visible;
        SheetTempo.IsEnabled = TapButton.IsEnabled = GuessButton.IsEnabled = sheet;
        TapButton.Visibility = GuessButton.Visibility = SheetTempo.Visibility;
        MidiTempo.Visibility = song is { IsMidi: true } ? Visibility.Visible : Visibility.Collapsed;
        bool auto = sheet && prefs.Auto is not null && !song!.ChangesTempo;
        Light(GuessButton, auto || listener is not null, "Text");
        GuessButton.Content = listener is not null ? "Stop" : auto ? "Auto" : "Guess";
        SureText.Text = auto && Library.Tempo(song!, prefs, prefs.Auto!) is var (_, _, sure) ? sure < 1 ? $"{Math.Round(sure * 20) * 5}% sure" : "from the sheet" : "";
        Bpm.Text = prefs.Bpm.ToString("0.##");
        PerBeat.Text = prefs.PerBeat.ToString("0.###");
        LengthBox.Text = song is null ? "" : Clock(song.Length * prefs.SlotSeconds);
        RecordedItem.IsEnabled = prefs.Rhythm is not null; // Only hidden, the arrow keys could still choose it.
        RecordedItem.Visibility = RecordedItem.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Timing.SelectedIndex = song is { IsRecorded: true } ? 2 : prefs.Spaced ? 1 : 0;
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
            if (Recording.Is(file) && files.Length == 1) { MatchFile(file); return; }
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
            string? next = null;
            if (ok)
            {
                if (PerBeat.Text != prefs.PerBeat.ToString("0.###")) prefs.PerBeat = per;
                // The real BPM of a song whose beat was only guessed: find the beat that goes with it.
                else if (prefs.Auto is not null && player.Song is { } song && Library.Tempo(song, new() { Said = (0, bpm) }, Genre.Automatic) is var (_, beat, sure))
                    (prefs.PerBeat, next) = (beat, sure < 0.8 ? "BPM set. If the speed is still off, type the song's length or tap along." : null);
                if (Bpm.Text != prefs.Bpm.ToString("0.##")) prefs.Bpm = bpm;
                message = next;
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
        if (current is null || player.Song is not { IsMidi: false } song) return;
        double[] chords = [.. song.Notes.Select(n => n.Start).Distinct()];
        if (chords.Length < TapTempo.Needed) { message = "There are too few notes here to tap along to."; return; }
        var tapped = taps.Tap(Stopwatch.GetElapsedTime(0).TotalSeconds, chords);
        if (taps.Count == 1) tapBpm = prefs.Auto is null ? prefs.Bpm : 0;
        if (tapped is null) { message = $"Tap once for every note or chord. {TapTempo.Needed - taps.Count} more to go."; return; }
        (prefs.Bpm, prefs.PerBeat) = Library.Tapped(song, prefs, tapped.Value, tapBpm);
        TempoChanged();
        ShowSong();
        message = taps.Count < 16 ? $"Speed set from {taps.Count} taps. Keep going to 16 for the best result." : $"Speed set from {taps.Count} taps.";
    }

    /// <summary>Lists what this song's tempo would be as each kind of music, and the ways to make it exact.</summary>
    void GuessClick(object s, RoutedEventArgs e)
    {
        if (listener is not null) { StopListening(); return; }
        if (current is null || player.Song is not { IsMidi: false } song) return;
        if (guessMenu is null) MakeGuessMenu();
        // Guesses go by how the sheet is typed, also while it is played with the rhythm of a recording.
        if (song.IsRecorded) song = PlainSheet();
        foreach (var show in guessRows) show(song);
        guessMenu!.IsOpen = true;
    }

    void MakeGuessMenu()
    {
        guessRows.Clear();
        guessMenu = new() { PlacementTarget = GuessButton, Placement = PlacementMode.Top, HorizontalOffset = -16 };
        foreach (var genre in Genre.All)
            AddRow(genre.Name, song => Library.Tempo(song, prefs, genre.Name) is var (bpm, perBeat, _) ? (bpm, perBeat) : null, (bpm, perBeat) =>
            {
                var before = beforeGuess ?? prefs.Copy();
                SetTempo(bpm, perBeat, genre.Name);
                beforeGuess = before;
                message = $"Worked out {bpm:0.##} BPM from the notes{(genre.Name == Genre.Automatic && Library.Known(current!.Path) is not null ? " and the real song's length" : "")}.";
            });
        guessMenu.Items.Add(new Separator());
        // How long the recording lasts is all that is known, so the BPM is still a guess, but the speed is not.
        AddRow("Same length as the recording", song => (pickedSeconds > 0 ? pickedSeconds : Library.Known(song.Path)?.Seconds ?? 0) is > 0 and var seconds
            && Library.Tempo(song, new() { Said = (seconds, 0) }, Genre.Automatic) is var (bpm, perBeat, _) ? (bpm, perBeat) : null, (bpm, perBeat) =>
        {
            prefs.Recorded = false;
            SetTempo(bpm, perBeat, null);
            message = "This song now lasts as long as its recording.";
        });
        AddAction("Match a recording or MIDI file", "Finds every chord of the sheet in it, which gives the exact tempo and the real rhythm", PickRecording);
        AddAction("Listen to the song", "Does the same with whatever this PC plays, like a video in your browser. The sound is not saved.", Listen);
        AddRow("Keep this tempo", _ => prefs.Auto is null ? null : (prefs.Bpm, prefs.PerBeat), (_, _) =>
        {
            TempoChanged();
            ShowSong();
            message = "This tempo stays until you change it.";
        });
        AddRow("Undo guess", _ => beforeGuess is { } old ? (old.Bpm, old.PerBeat) : null, (_, _) =>
        {
            if (beforeGuess is not { } old) return;
            (prefs.Spaced, prefs.Recorded, prefs.Rhythm) = (old.Spaced, old.Recorded, old.Rhythm);
            SetTempo(old.Bpm, old.PerBeat, old.Auto, old.Speed);
            message = null;
        }, () => Library.Read(current!.Path, sheetText, beforeGuess!));

        void AddAction(string name, string does, Action run)
        {
            var item = new MenuItem { Header = name, ToolTip = does };
            item.Click += (_, _) => run();
            guessMenu.Items.Add(item);
        }

        // The row hides when there is no such tempo for the song.
        void AddRow(string name, Func<Song, (double Bpm, double PerBeat)?> tempo, Action<double, double> pick, Func<Song>? spaced = null)
        {
            var row = new DockPanel { MinWidth = 300 };
            var tick = new TextBlock { Width = 24, TextAlignment = TextAlignment.Right, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            var (length, bpm) = (Value(48), Value(80));
            foreach (var part in new[] { tick, length, bpm }) { DockPanel.SetDock(part, Dock.Right); row.Children.Add(part); }
            row.Children.Add(new TextBlock { Text = name });
            var item = new MenuItem { Header = row };
            item.Click += (_, _) => { if (player.Song is { } song && tempo(song.IsRecorded ? PlainSheet() : song) is var (bpm, perBeat)) pick(bpm, perBeat); };
            guessMenu.Items.Add(item);
            guessRows.Add(song =>
            {
                item.Visibility = Visibility.Collapsed;
                if (song.ChangesTempo || tempo(song) is not var (beats, perBeat)) return;
                item.Visibility = Visibility.Visible;
                tick.Text = name == prefs.Auto ? "\uE73E" : "";
                bpm.Text = $"{beats:0.##} BPM";
                length.Text = Clock((spaced?.Invoke() ?? song).Length * 60 / (beats * perBeat));
                AutomationProperties.SetName(item, $"{name}, {bpm.Text}, {length.Text}");
            });
        }

        TextBlock Value(double width)
        {
            var value = new TextBlock { Width = width, Style = (Style)FindResource("Value"), FontWeight = FontWeights.Normal };
            value.SetResourceReference(ForegroundProperty, "Muted");
            return value;
        }
    }

    void SetTempo(double bpm, double perBeat, string? auto, double speed = 1)
    {
        (prefs.Bpm, prefs.PerBeat, prefs.Speed) = (bpm, perBeat, speed);
        // A tempo from the notes goes with how they are typed.
        if (auto is not null) prefs.Recorded = false;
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
        if (player.Song is { } song && Library.IsStale(song, prefs)) Reparse(); else player.Apply(CurrentSettings());
    }

    /// <summary>Rereads the sheet when its slot positions change, which starts the song over.</summary>
    void Reparse() => player.Load(Library.Read(current!.Path, sheetText, prefs), CurrentSettings());

    void TimingChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading || current is null || player.Song is not { } song) return;
        double seconds = song.Length * prefs.SlotSeconds;
        (prefs.Spaced, prefs.Recorded) = (Timing.SelectedIndex > 0, Timing.SelectedIndex == 2);
        beforeGuess = null;
        message = null;
        song = Library.Read(current.Path, sheetText, prefs);
        Library.Respace(song, prefs, seconds);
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

    // Our own piano has every key and a real pedal. Only games are short of them.
    PlaySettings CurrentSettings(bool newSeed = false) => testing ? TestTune.Settings(settings.Fps, settings.Pedal, settings.Loudness) : new(
        UnitSeconds: current?.IsMidi == true ? 1 : prefs.SlotSeconds,
        Speed: Speed.Value / 100, Hold: settings.Hold, Feel: settings.Feel, Mistakes: settings.Mistakes,
        Transpose: prefs.Transpose, Seed: newSeed ? Random.Shared.Next() : player.Settings.Seed,
        Strength: settings.Strength, Sustain: settings.SendKeys ? settings.Pedal != GamePedal.None : settings.Strength > 0,
        Fps: settings.Fps, Wide: !settings.SendKeys || settings.Wide, Pedal: settings.Pedal, Loudness: settings.Loudness);

    // ---- app settings ----
    void ShowSettings()
    {
        Feel.Value = settings.Feel * 100;
        Mistakes.Value = settings.Mistakes * 100;
        Hold.Value = settings.Hold * 100;
        CountIn.Value = settings.CountIn;
        VolumeSlider.Value = settings.Volume * 100;
        FocusBox.IsChecked = settings.RequireFocus;
        PedalChoice.SelectedIndex = (int)settings.Pedal;
        WideBox.IsChecked = settings.Wide;
        LoudBox.IsChecked = settings.Loudness;
        var rates = FpsChoices.Children.OfType<RadioButton>();
        rates.MinBy(r => Math.Abs(Rate(r) - settings.Fps))!.IsChecked = true;
        Strength.Value = settings.Strength * 100;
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
        StrengthText.Text = $"{Strength.Value:0}%";
        VolumeText.Text = settings.Muted ? "0%" : $"{settings.Volume * 100:0}%";
        MuteButton.Content = settings.Muted || settings.Volume <= 0 ? "\uE74F" : "\uE767";
        MuteButton.ToolTip = settings.Muted ? "Unmute" : "Mute";
        keyboard.RequireFocus = settings.RequireFocus;
        synth.Volume = settings.Muted ? 0 : settings.Volume;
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
        player?.RepeatSong = settings.Repeat == RepeatMode.One && !testing;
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
        settings.Strength = Strength.Value / 100;
        ShowSettingText();
        player.Apply(CurrentSettings());
        Redraw();
    }

    void WindowSettingChanged(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.RequireFocus = FocusBox.IsChecked == true;
        settings.CountIn = (int)CountIn.Value;
        ShowSettingText();
    }

    static int Rate(RadioButton choice) => int.Parse((string)choice.Content, CultureInfo.InvariantCulture);

    void GameSettingChanged(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.Fps = Rate(FpsChoices.Children.OfType<RadioButton>().First(r => r.IsChecked == true));
        settings.Pedal = (GamePedal)PedalChoice.SelectedIndex;
        settings.Wide = WideBox.IsChecked == true;
        settings.Loudness = LoudBox.IsChecked == true;
        player.Apply(CurrentSettings());
        Redraw();
    }

    /// <summary>Plays something into the game that goes wrong in a way anyone can hear when the frame rate is set too high.</summary>
    void TestClick(object s, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        KeysMode.IsChecked = true;
        var before = testing ? beforeTest : current;
        LoadSong(null);
        (testing, beforeTest) = (true, before);
        player.Load(TestTune.Song, CurrentSettings());
        ShowSong();
        ShowToggles();
        Play();
        message ??= "Wrong or missing notes? Choose fewer frames a second in Settings.";
        OnFrame();
    }

    void EndTest()
    {
        if (!testing) return;
        LoadSong(beforeTest is { } song && File.Exists(song.Path) ? song : null);
        ShowToggles();
    }

    void CycleRepeat(object s, RoutedEventArgs e) { settings.Repeat = (RepeatMode)(((int)settings.Repeat + 1) % 3); ShowToggles(); }

    void VolumeChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        settings.Volume = VolumeSlider.Value / 100;
        if (settings.Volume > 0 && settings.Muted) settings.Muted = false;
        ShowSettingText();
    }

    void ToggleMute(object s, RoutedEventArgs e)
    {
        settings.Muted = !settings.Muted;
        ShowSettingText();
    }

    void OpenWebsite(object s, RoutedEventArgs e) => OpenUrl("https://purevices.github.io/pianofy/");
    void OpenIssues(object s, RoutedEventArgs e) => OpenUrl("https://github.com/purevices/pianofy/issues");
    void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { message = "Couldn't open your browser."; }
    }

    void OpenSettings(object s, RoutedEventArgs e) => SettingsPopup.IsOpen = true;
    /// <summary>Otherwise Tab would go on in the window behind it, and nobody could get in without a mouse.</summary>
    void SettingsOpened(object? s, EventArgs e) => SettingsPanel.Focus();
    void SettingsKey(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SettingsPopup.IsOpen = false;
        SettingsButton.Focus();
        e.Handled = true;
    }

    // ---- target window ----
    void RefreshTargets(object? s, EventArgs e)
    {
        loading = true;
        var items = new List<object> { "Any window I click" };
        items.AddRange(Native.Windows().OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase));
        var found = items.OfType<TargetWindow>().FirstOrDefault(w => w.Handle == target?.Handle);
        if (found is null && settings.TargetProcess is not null)
        {
            string missing = $"{settings.TargetTitle} (not open)";
            items.Insert(1, missing);
            Target.ItemsSource = items;
            Target.SelectedItem = missing;
        }
        else
        {
            Target.ItemsSource = items;
            Target.SelectedItem = found ?? items[0];
        }
        loading = false;
    }

    void TargetChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (Target.SelectedItem is string text && text.EndsWith(" (not open)", StringComparison.Ordinal)) return;
        keyboard.ClearLock();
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
        SetTarget(TargetWindow.Again(Native.Windows(), settings.TargetProcess, settings.TargetTitle ?? ""));
        RefreshTargets(null, EventArgs.Empty);
    }

    void OutputChanged(object s, RoutedEventArgs e)
    {
        if (loading) return;
        settings.SendKeys = KeysMode.IsChecked == true;
        if (player.State is not (PlayState.Stopped or PlayState.Paused)) player.Pause();
        if (testing) EndTest();
        if (!settings.SendKeys) synth.Open();
        player.SetOutput(settings.SendKeys ? keyboard : synth, CurrentSettings());
        if (settings.SendKeys) ForgetPiano();
        ShowOutputRow();
        Redraw();
    }

    /// <summary>Lets go of the piano recordings, 16 to 219 MB that a game has better use for. Loading them again takes about 0.1 seconds.</summary>
    void ForgetPiano()
    {
        synth.Dispose();
        synth = Pianos.Create(piano);
        synth.Volume = settings.Muted ? 0 : settings.Volume;
        Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true));
    }

    void ShowOutputRow()
    {
        SoundRow.Visibility = VolumeRow.Visibility = settings.SendKeys ? Visibility.Collapsed : Visibility.Visible;
        TargetRow.Visibility = settings.SendKeys ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The piano that is heard. The chosen one can still be on its way.</summary>
    string piano;
    CancellationTokenSource? getting;
    string? gettingText;

    void ShowSounds(string chosen)
    {
        bool was = loading;
        loading = true;
        var sounds = Pianos.Choices();
        Sound.ItemsSource = sounds;
        Sound.SelectedItem = sounds.First(c => c.Name == chosen);
        loading = was;
    }

    void SoundChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading || Sound.SelectedItem is not PianoChoice { Name: var name }) return;
        getting?.Cancel();
        (getting, gettingText, message) = (null, null, null);
        if (!Pianos.IsHere(name)) { GetPiano(name, true); return; }
        settings.Sound = name;
        if (name != piano) UsePiano(name);
    }

    /// <summary>Downloads a piano and changes to it. Until then the old one stays.</summary>
    async void GetPiano(string name, bool asked)
    {
        var mine = getting = new();
        void Show(double part)
        {
            string text = $"Getting {name}: {part:0%}";
            if (gettingText != text) Dispatcher.BeginInvoke(() => { if (getting == mine) { gettingText = text; OnFrame(); } });
        }
        gettingText = $"Getting {name}";
        OnFrame();
        string? problem = null;
        try { await Pianos.Get(name, Show, mine.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { problem = e.Message; }
        if (getting != mine) return;
        (getting, gettingText) = (null, null);
        if (problem is null)
        {
            settings.Sound = name;
            ShowSounds(name);
            UsePiano(name);
        }
        else
        {
            // One from an older version is tried again at the next start.
            if (asked) settings.Sound = piano;
            ShowSounds(piano);
            message = $"Couldn't get {name}. {problem}";
        }
        OnFrame();
    }

    /// <summary>A song that is playing waits for the new piano and carries on.</summary>
    void UsePiano(string name)
    {
        var old = synth;
        piano = name;
        synth = Pianos.Create(name);
        synth.Volume = settings.Muted ? 0 : settings.Volume;
        message = null;
        if (!settings.SendKeys)
        {
            synth.Open();
            player.SetOutput(synth, CurrentSettings());
        }
        old.Dispose();
    }

    // ---- transport ----
    void PlayClick(object s, RoutedEventArgs e) => TogglePlay();
    void StopClick(object s, RoutedEventArgs e) => Stop();
    void Stop() { player.Stop(); keyboard.ClearLock(); EndTest(); OnFrame(); }
    void Previous(object s, RoutedEventArgs e)
    {
        if (player.Position > 3 * player.Settings.UnitsPerSecond) player.Seek(0); else Step(-1);
        OnFrame();
    }
    void Next(object s, RoutedEventArgs e) => Step(1);

    void TogglePlay()
    {
        if (player.State is PlayState.Stopped or PlayState.Paused) Play(); else player.Pause();
        OnFrame();
    }

    void Play()
    {
        CommitFocusedField();
        if (listener is not null) StopListening();
        message = null;
        if (!settings.SendKeys) { player.Play(); return; }
        FindTarget();
        if (settings.TargetProcess is not null && target is null)
        {
            message = $"{settings.TargetTitle} isn't open. Start it, or choose another window under Play into.";
            return;
        }
        if (target is not null && Native.IsWindowElevated(target.Handle))
            message = $"{target.Title} runs as administrator, so Windows blocks key presses to it.";
        else if (Native.CapsLock()) message = "Caps Lock is on, which some games read as Shift.";
        bool fromHere = Native.OwnWindowFocused();
        if (fromHere && target is not null) Native.Activate(target.Handle);
        player.Play(fromHere ? settings.CountIn : 0);
    }

    void Step(int by)
    {
        var list = SongsOf(playingFrom);
        if (list.Count == 0) return;
        bool playing = player.State is PlayState.Playing or PlayState.Waiting or PlayState.CountIn;
        int at = current is null ? lastListIndex : list.IndexOf(current);
        var next = list[((at < 0 ? 0 : at + by) + list.Count) % list.Count];
        LoadSong(next);
        ShowList();
        if (shown.Contains(next)) Songs.ScrollIntoView(next);
        if (playing)
        {
            if (settings.SendKeys && target is not null) Native.Activate(target.Handle);
            player.Play();
        }
    }

    void OnFinished()
    {
        // The user may have started something else before this message arrived.
        if (player.State != PlayState.Stopped) return;
        if (testing) { EndTest(); message = "Did that sound right? If not, choose fewer frames a second in Settings, and turn off Shift Lock in Roblox."; return; }
        if (current is null) return;
        // A playlist plays through on its own. The whole library only does so when repeat is on.
        var list = SongsOf(playingFrom);
        bool more = playingFrom != Source.All && list.IndexOf(current) is >= 0 and var at && at < list.Count - 1;
        if (settings.Repeat != RepeatMode.All && !more) { keyboard.ClearLock(); return; }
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
    double shownAt;
    /// <summary>Keeps the text up to date. Ten times a second is plenty for that, and costs next to nothing while nothing moves.</summary>
    readonly DispatcherTimer clock = new(DispatcherPriority.Normal) { Interval = Resting };
    static readonly TimeSpan Resting = TimeSpan.FromMilliseconds(100), Behind = TimeSpan.FromMilliseconds(33);
    bool smooth;

    /// <summary>Draws every frame the screen can show, but only while there is movement and someone looking at it.</summary>
    void SetPace(bool moving)
    {
        bool front = IsActive || !settings.SendKeys;
        var pace = moving && !front && WindowState != WindowState.Minimized ? Behind : Resting;
        if (clock.Interval != pace) clock.Interval = pace;
        if (smooth == (moving && front)) return;
        smooth = !smooth;
        if (smooth) CompositionTarget.Rendering += EachFrame; else CompositionTarget.Rendering -= EachFrame;
    }

    /// <summary>A screen can show 240 frames a second. Half of that looks as smooth, and costs half as much.</summary>
    void EachFrame(object? s, EventArgs e)
    {
        var at = ((RenderingEventArgs)e).RenderingTime;
        if (at - lastFrame < LeastFrame) return;
        lastFrame = at;
        OnFrame();
    }

    static readonly TimeSpan LeastFrame = TimeSpan.FromMilliseconds(6);
    TimeSpan lastFrame;

    void OnFrame()
    {
        if (listener is not null) KeepListening();
        KeepShortcuts();
        var state = player.State;
        SetPace(state is PlayState.Playing or PlayState.CountIn);
        if (state != shownState)
        {
            shownState = state;
            bool active = state is not (PlayState.Stopped or PlayState.Paused);
            PlayButton.Content = active ? "\uE769" : "\uE768";
            PlayButton.ToolTip = $"{(active ? "Pause" : "Play")} ({settings.PlayKey})";
            AutomationProperties.SetName(PlayButton, active ? "Pause" : "Play");
            Redraw();
        }
        if (state == PlayState.Playing || player.Position != shownAt) { shownAt = player.Position; Roll.InvalidateVisual(); Seek.Follow(); }
        Set(BigCount, state == PlayState.CountIn ? Math.Ceiling(player.CountInLeft).ToString("0") : "");
        Set(Status, StatusText(state));
        double rate = player.Settings.UnitsPerSecond, length = player.Song?.Length ?? 0;
        // The last chord can ring on a little past the end.
        Set(Time, $"{Clock(Math.Min(player.Position, length) / rate)} / {Clock(length / rate)}");
    }

    static void Set(TextBlock block, string text)
    {
        if (block.Text == text) return;
        block.Text = text;
        if (AutomationProperties.GetLiveSetting(block) != AutomationLiveSetting.Off)
            UIElementAutomationPeer.FromElement(block)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    string StatusText(PlayState state)
    {
        if (listener is not null) return ListeningText();
        nint active = keyboard.ActiveTarget;
        string where = target?.Title ?? About(active)?.Title ?? "the window you click";
        return state switch
        {
            PlayState.CountIn => $"Starting in {Math.Ceiling(player.CountInLeft):0}" + (target is null ? ". Click the window to play into." : ""),
            PlayState.Waiting when !settings.SendKeys => "Starting the piano sound",
            PlayState.Waiting when active != 0 && active == Native.GetForegroundWindow() && Native.ShortcutKeyDown() => "Waiting until Ctrl, Alt or the Windows key is let go",
            PlayState.Waiting => $"Waiting for {where} to be in front",
            _ when gettingText is not null => gettingText,
            _ when message is not null => message,
            PlayState.Playing => settings.SendKeys ? (active != 0 ? $"Pressing keys into {where}" : "Pressing keys") : "Playing here",
            PlayState.Paused => "Paused",
            _ => player.Song is null ? "" : $"{player.Song.Notes.Length:N0} notes",
        };
    }

    (nint Window, TargetWindow? Is, long At) described;
    /// <summary>Asking Windows about a window is slow, so the answer is kept for a second.</summary>
    TargetWindow? About(nint window)
    {
        if (window == 0) return null;
        if (described.Window != window || Environment.TickCount64 - described.At > 1000) described = (window, Native.Describe(window), Environment.TickCount64);
        return described.Is;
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
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
         || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        && value >= min && value <= max;

    void Try(Action action, string problem)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = $"{problem}: {e.Message}"; }
    }

    // ---- shortcuts ----
    (string Name, Func<Shortcut> Get, Action<Shortcut> Set, Action Run)[] Shortcuts =>
    [
        ("Play or pause", () => settings.PlayKey, k => settings.PlayKey = k, TogglePlay),
        ("Stop", () => settings.StopKey, k => settings.StopKey = k, Stop),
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

    bool holding;
    string taken = "";

    /// <summary>Holds the shortcut keys only where they are of use. Everywhere else they belong to the other programs.</summary>
    void KeepShortcuts()
    {
        if (capturing is not null || holding == ShortcutsWanted()) return;
        if (holding) UnregisterShortcuts(); else RegisterShortcuts();
    }

    bool ShortcutsWanted()
    {
        bool anywhere = !settings.SendKeys || !settings.RequireFocus;
        if (Native.OwnWindowFocused() || anywhere && player.State != PlayState.Stopped) return true;
        nint front = Native.GetForegroundWindow(), game = keyboard.ActiveTarget;
        if (Native.IsWindow(game)) return front == game;
        // The game isn't open, or was started again since, so go by the program. Without one, any window can be the game.
        return settings.TargetProcess is null ? settings.SendKeys : About(front)?.Process == settings.TargetProcess;
    }

    void UnregisterShortcuts() { holding = false; for (int i = 1; i <= Shortcuts.Length; i++) Native.UnregisterHotKey(handle, i); }

    void RegisterShortcuts()
    {
        UnregisterShortcuts();
        holding = true;
        var refused = new List<string>();
        for (int i = 0; i < Shortcuts.Length; i++)
        {
            var k = Shortcuts[i].Get();
            // WPF's modifier values match the ones RegisterHotKey wants. 0x4000 ignores key repeat.
            if (!Native.RegisterHotKey(handle, i + 1, (uint)k.Modifiers | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(k.Key)))
                refused.Add(k.ToString());
        }
        // This runs again and again, but once is enough to say it.
        string before = taken;
        taken = string.Join(", ", refused);
        if (taken != "" && taken != before) message = ShortcutInfo.Text = $"{taken} is used by another app. Pick a different shortcut in Settings.";
    }

    /// <summary>What a second Pianofy says before it closes again.</summary>
    static readonly int ShowYourself = (int)Native.RegisterWindowMessage(AppSettings.Id);

    nint OnMessage(nint window, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam >= 1 && wParam <= Shortcuts.Length) { Shortcuts[(int)wParam - 1].Run(); handled = true; }
        else if (msg == ShowYourself) { Native.Activate(handle); handled = true; }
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
