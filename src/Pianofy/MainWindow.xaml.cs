using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
    readonly SynthOutput synth = new();
    readonly Player player;
    readonly ObservableCollection<SongEntry> songs = [];
    readonly ICollectionView view;

    SongEntry? current;
    string? sheetText;
    SongPrefs prefs = new();
    readonly TapTempo taps = new();
    TargetWindow? target;
    bool loading = true, favoritesOnly, mini;
    Rect fullBounds;
    string? message;
    Button? capturing;
    nint handle;

    public MainWindow()
    {
        App.UseTheme(settings.Dark);
        InitializeComponent();
        player = new Player(settings.SendKeys ? keyboard : synth);
        Roll.Player = Seek.Player = player;
        Seek.Seeked += () => Roll.InvalidateVisual();
        player.Finished += () => Dispatcher.BeginInvoke(OnFinished);
        player.Failed += e => Dispatcher.BeginInvoke(() => message = e.Message);

        view = CollectionViewSource.GetDefaultView(songs);
        view.Filter = o => o is SongEntry s && (!favoritesOnly || s.Favorite)
            && (s.Name + " " + s.Artist).Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        Songs.ItemsSource = view;

        ShowSettings();
        BuildShortcutRows();
        loading = false;

        if (settings.Folder == AppSettings.DefaultFolder && !Directory.Exists(settings.Folder))
            Try(() => Library.AddStarterSongs(settings.Folder), "Couldn't create the song folder");
        RefreshSongs();
        Songs.SelectedItem = songs.FirstOrDefault(s => s.Path == settings.LastSong) ?? songs.FirstOrDefault();
        if (Songs.SelectedItem is null) LoadSong(null);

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
        ((SolidColorBrush)Application.Current.Resources["Surface"]).Color);

    void FlipTheme(object s, RoutedEventArgs e)
    {
        settings.Dark = !settings.Dark;
        App.UseTheme(settings.Dark);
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
        LibraryPane.Visibility = HeaderButtons.Visibility = RollArea.Visibility = Controls.Visibility = RightTools.Visibility = NoteBox.Visibility = full;
        RollRow.Height = mini ? new(0) : new(1, GridUnitType.Star);
        SongTitle.FontSize = mini ? 16 : 24;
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
            (MinWidth, MinHeight) = (980, 640);
        }
        ShowToggles();
    }

    // ---- library ----
    void RefreshSongs()
    {
        List<string> files;
        try { files = Library.Scan(settings.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = "Couldn't read the song folder: " + e.Message; return; }
        if (!files.SequenceEqual(songs.Select(s => s.Path)))
        {
            foreach (var gone in songs.Where(s => !files.Contains(s.Path)).ToList()) songs.Remove(gone);
            for (int i = 0; i < files.Count; i++)
                if (i >= songs.Count || songs[i].Path != files[i])
                    songs.Insert(i, new(files[i], settings.Favorites.Contains(files[i])));
        }
        ShowEmptyList();
    }

    void ShowEmptyList()
    {
        EmptyList.Visibility = view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyList.Text = songs.Count == 0 ? "No songs here yet. Drop in .txt or .mid files, or paste a sheet."
            : Search.Text.Trim().Length > 0 ? "No songs match your search." : "No favourites yet. Star a song to keep it here.";
    }

    void SearchChanged(object s, TextChangedEventArgs e) => Refilter();
    void ToggleFavFilter(object s, RoutedEventArgs e)
    {
        favoritesOnly = !favoritesOnly;
        FavFilter.Content = favoritesOnly ? "\uE735" : "\uE734";
        Refilter();
    }

    void Refilter()
    {
        if (view is null) return;
        view.Refresh();
        // A filter that hides the loaded song must not stop it.
        if (current is not null && view.Contains(current)) Songs.SelectedItem = current;
        ShowEmptyList();
    }

    void SongSelected(object s, SelectionChangedEventArgs e)
    {
        if (Songs.SelectedItem is SongEntry entry) { if (entry != current) LoadSong(entry); }
        else if (current is not null && !songs.Contains(current)) LoadSong(null);
    }

    void SongDoubleClick(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: SongEntry } && player.State == PlayState.Stopped) Play();
    }

    void LoadSong(SongEntry? entry)
    {
        // Clear the old song first, so a failed load cannot save its settings into another file.
        CommitFocusedField();
        SaveSpeed();
        current = null;
        sheetText = null;
        prefs = new();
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
                if (song.Notes.Length == 0) message = "This sheet has no notes. Use Edit to paste some in.";
                else if (song.Skipped > 0) message = $"{song.Skipped} characters in this sheet are not piano keys and will be silent.";
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                message = $"Couldn't open {entry.Name}: {e.Message}";
            }
        loading = true;
        Speed.Value = Math.Round(prefs.Speed * 100);
        loading = false;
        ShowSettingText();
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
        SheetTempo.IsEnabled = TapButton.IsEnabled = sheet;
        TapButton.Visibility = SheetTempo.Visibility;
        MidiTempo.Visibility = song is { IsMidi: true } ? Visibility.Visible : Visibility.Collapsed;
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
        current.Favorite = !current.Favorite;
        if (current.Favorite) settings.Favorites.Add(current.Path); else settings.Favorites.Remove(current.Path);
        FavButton.Content = current.Favorite ? "\uE735" : "\uE734";
        if (favoritesOnly) Refilter();
    }

    void ChooseFolder(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = settings.Folder, Title = "Choose the folder with your songs" };
        if (dialog.ShowDialog(this) != true) return;
        settings.Folder = dialog.FolderName;
        RefreshSongs();
        Songs.SelectedItem ??= songs.FirstOrDefault();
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
        string? problem = null;
        foreach (string file in files)
        {
            if (!File.Exists(file) || !Library.IsSong(file)) { problem = $"{Path.GetFileName(file)} is not a .txt or .mid file."; continue; }
            Try(() => { Directory.CreateDirectory(settings.Folder); last = Library.Import(file, settings.Folder); }, "Couldn't import " + Path.GetFileName(file));
        }
        if (last is not null) Open(last);
        if (problem is not null) message = problem;
    }

    void Open(string path)
    {
        RefreshSongs();
        Search.Clear();
        if (favoritesOnly) ToggleFavFilter(this, new());
        var entry = songs.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return;
        Songs.SelectedItem = entry;
        Songs.ScrollIntoView(entry);
        if (entry != current) LoadSong(entry);
    }

    void NewSheet(object s, RoutedEventArgs e) => EditFile(null);
    void EditSheet(object s, RoutedEventArgs e) { if (current is not null) EditFile(current.Path); }

    void EditFile(string? path)
    {
        CommitFocusedField();
        SaveSpeed();
        SheetEditor? editor = null;
        Try(() => editor = new(settings.Folder, path) { Owner = this, Topmost = Topmost }, "Couldn't open the sheet");
        if (editor is null) return;
        StyleTitleBar(editor);
        if (editor.ShowDialog() != true) return;
        current = null; // Force a reload even when the same song is still selected.
        Open(editor.SavedPath!);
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
                if (Bpm.Text != prefs.Bpm.ToString("0.##")) prefs.Bpm = bpm;
                if (PerBeat.Text != prefs.PerBeat.ToString("0.###")) prefs.PerBeat = per;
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

    void TempoChanged()
    {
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
        song = Library.Read(current.Path, sheetText, prefs);
        // The rhythm changes but the song should still last as long.
        if (seconds > 0) prefs.PerBeat = Math.Clamp(song.Length * 60 / (prefs.Bpm * seconds), 0.05, 64);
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
        Transpose: prefs.Transpose, Seed: newSeed ? Random.Shared.Next() : player.Settings.Seed);

    // ---- app settings ----
    void ShowSettings()
    {
        Feel.Value = settings.Feel * 100;
        Mistakes.Value = settings.Mistakes * 100;
        Hold.Value = settings.Hold * 100;
        CountIn.Value = settings.CountIn;
        ShiftHold.Value = settings.ShiftMs;
        FocusBox.IsChecked = settings.RequireFocus;
        (settings.SendKeys ? KeysMode : ListenMode).IsChecked = true;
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
        PinButton.SetResourceReference(ForegroundProperty, settings.OnTop ? "AccentText" : "Text");
        RepeatButton.Content = settings.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        RepeatButton.SetResourceReference(ForegroundProperty, settings.Repeat == RepeatMode.Off ? "Muted" : "AccentText");
        RepeatButton.ToolTip = settings.Repeat switch { RepeatMode.One => "Repeating this song", RepeatMode.All => "Playing all songs", _ => "Repeat is off" };
        player?.RepeatSong = settings.Repeat == RepeatMode.One;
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
        player.SetOutput(settings.SendKeys ? keyboard : synth);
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
        var list = view.Cast<SongEntry>().ToList();
        if (list.Count == 0) return;
        bool playing = player.State is PlayState.Playing or PlayState.Waiting or PlayState.CountIn;
        int at = current is null ? -1 : list.IndexOf(current);
        Songs.SelectedItem = list[((at < 0 ? 0 : at + by) + list.Count) % list.Count];
        Songs.ScrollIntoView(Songs.SelectedItem);
        if (playing) player.Play();
    }

    void OnFinished()
    {
        // The user may have started something else before this message arrived.
        if (settings.Repeat != RepeatMode.All || player.State != PlayState.Stopped) return;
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
            var button = new Button { Content = get().ToString(), MinWidth = 88 };
            button.SetResourceReference(BackgroundProperty, "Hover");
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
    }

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
        if (e.Key != Key.Space || Keyboard.FocusedElement is TextBoxBase or ButtonBase or ComboBox) return;
        TogglePlay();
        e.Handled = true;
    }
}
