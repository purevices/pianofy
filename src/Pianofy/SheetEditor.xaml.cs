using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Pianofy.Engine;

namespace Pianofy;

public partial class SheetEditor : Window
{
    readonly string folder;
    readonly string? original;
    string initialBody;
    string? transposition;

    /// <summary>Where the sheet was saved, once the dialog returns true.</summary>
    public string? SavedPath { get; private set; }

    /// <param name="path">The sheet to edit, or null for a new one.</param>
    public SheetEditor(string folder, string? path)
    {
        InitializeComponent();
        this.folder = folder;
        original = path;
        Title = path is null ? "New sheet" : "Edit sheet";
        if (path is not null)
        {
            NameBox.Text = Path.GetFileNameWithoutExtension(path);
            NameBox.IsEnabled = false;
            TempoRow.Visibility = Visibility.Collapsed;
            Body.Text = SheetParser.Body(Library.ReadText(path));
        }
        initialBody = Body.Text;
        Changed(this, null);
        Loaded += OnLoaded;
    }

    void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (original is null && !WaitingForCopy && Body.Text.Length == 0)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText();
                    if (PastedSheet.LooksLikeSheet(clip))
                    {
                        Body.Text = clip;
                        initialBody = Body.Text;
                    }
                }
            }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        if (original is null && Body.Text.Length > 0 && NameBox.Text.Trim().Length == 0)
            NameBox.Focus();
        else
            Body.Focus();
    }

    bool WaitingForCopy => Title == "Copy the sheet in your browser";

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DialogResult != true && !WaitingForCopy)
        {
            bool dirty = Body.Text != initialBody;
            if (dirty && MessageBox.Show(this, "Discard your unsaved changes?", "Unsaved changes",
                    MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            {
                e.Cancel = true;
                return;
            }
        }
        base.OnClosing(e);
    }

    /// <summary>Saves the song once its notes are copied anywhere.</summary>
    public void WaitForCopy(string title)
    {
        NameBox.Text = string.Concat(title.Split(Path.GetInvalidFileNameChars()));
        Title = "Copy the sheet in your browser";
        Info.Text = "Waiting. Copy the notes in your browser and this saves itself.";

        // The clipboard is only read while this window is open and waiting.
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle)!.AddHook(OnMessage);
        Native.AddClipboardFormatListener(handle);
        Closed += (_, _) => Native.RemoveClipboardFormatListener(handle);
    }

    nint OnMessage(nint window, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Let the browser finish with the clipboard first.
        if (msg == 0x031D) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            string text;
            try { text = Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.COMException) { Info.Text = "Couldn't read what you copied. Copy it again."; return; }
            Copied(text);
        });
        return 0;
    }

    void Copied(string text)
    {
        // Copying from inside this window, or anything that is not notes, is left alone.
        if (!IsVisible || IsActive || Body.Text.Length > 0 || !PastedSheet.LooksLikeSheet(text)) return;
        Body.Text = text;
        System.Media.SystemSounds.Asterisk.Play();
        Save(this, new());
        if (SavedPath is null) Activate();
    }

    void Changed(object sender, RoutedEventArgs? e)
    {
        if (original is null && PastedSheet.Read(Body.Text) is { } pasted)
        {
            if (pasted.Length is not null) LengthBox.Text = pasted.Length;
            if (pasted.Bpm is not null) BpmBox.Text = pasted.Bpm;
            transposition = pasted.Transposition ?? transposition;
            if (NameBox.Text.Trim().Length == 0 && pasted.Title is not null)
                NameBox.Text = string.Concat(pasted.Title.Split(Path.GetInvalidFileNameChars()));
            if (pasted.Length is not null) TempoHint.Text = "Length found, speed set";
            Body.Text = pasted.Sheet; // Comes back here with the details gone.
            return;
        }
        var song = SheetParser.Parse("", "", Body.Text, false);
        var parts = new List<string>();
        if (song.Notes.Length == 0) parts.Add("No notes yet");
        else parts.Add($"{song.Notes.Length:N0} notes");
        if (song.Doubts is { } doubts) parts.Add(doubts);
        Info.Text = string.Join(" · ", parts);
        SaveButton.IsEnabled = song.Notes.Length > 0;
    }

    /// <summary>Adds the typed tempo to a new sheet. Returns null, with a message, if it makes no sense.</summary>
    string? WithTempo(string text)
    {
        bool hasBpm = BpmBox.Text.Trim().Length > 0, hasLength = LengthBox.Text.Trim().Length > 0;
        if (!hasBpm && !hasLength && transposition is null) return text; // Opening it works the tempo out.
        var meta = SheetParser.ReadMeta(text);
        var prefs = Library.ReadPrefs("", text, new());
        if (prefs.Spaced) meta["timing"] = "spaced";
        if (transposition is not null) meta["note"] = "Transposition: " + transposition;
        double bpm = 0, seconds = 0;
        if (hasBpm && !MainWindow.TryNumber(BpmBox.Text, 1, 2000, out bpm)) { Info.Text = "BPM must be 1 to 2000."; BpmBox.Focus(); return null; }
        if (hasLength) seconds = MainWindow.ParseClock(LengthBox.Text) ?? -1;
        if (hasBpm || hasLength)
        {
            if (hasBpm) prefs.Bpm = bpm;
            prefs.Said = (Math.Max(seconds, 0), bpm);
            var song = Library.Read(NameBox.Text.Trim() + ".txt", text, prefs);
            var tempo = Library.Tempo(song, prefs, Genre.Automatic);
            if (tempo is var (shown, perBeat, _)) (prefs.Bpm, prefs.PerBeat) = (shown, perBeat);
            if (seconds < 0 || prefs.PerBeat is < 0.05 or > 64) { Info.Text = "That length doesn't fit this sheet. Type it like 2:34."; LengthBox.Focus(); return null; }
            prefs.Auto = null;
            Library.PutTempo(meta, prefs);
        }
        return SheetParser.WithMeta(SheetParser.Body(text), meta);
    }

    void Save(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (name.Length == 0) { Info.Text = "Give the song a title first."; NameBox.Focus(); return; }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Info.Text = "The title can't contain \\ / : * ? \" < > |"; NameBox.Focus(); return; }
        string path = original ?? Path.Combine(folder, name + ".txt");
        if (original is null && File.Exists(path)) { Info.Text = "A song with this title already exists. Choose another title."; NameBox.Focus(); return; }
        try
        {
            string? text = original is null ? WithTempo(Body.Text) : Body.Text;
            if (text is null) return;
            if (original is not null && SheetParser.ReadMeta(Library.ReadText(original)) is { Count: > 0 } meta)
                text = SheetParser.WithMeta(text, meta);
            Directory.CreateDirectory(folder);
            SafeFile.Write(path, text);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Info.Text = "Couldn't save: " + x.Message; return; }
        SavedPath = path;
        DialogResult = true;
    }
}
