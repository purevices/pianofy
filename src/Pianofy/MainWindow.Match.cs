using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>Finding a sheet in a real recording of the song, for its exact tempo and rhythm.</summary>
public partial class MainWindow
{
    /// <summary>The length of a recording that someone picked but that didn't sound like the sheet.</summary>
    double pickedSeconds;
    Listener? listener;
    /// <summary>What listening has found so far. Checking takes a second or more, so it happens now and then, next to everything else.</summary>
    SheetMatch? found;
    bool checking;
    long nextCheck;

    const double FirstCheck = 20, Between = 10, Shortest = 10, LongEnough = 900;

    void PickRecording()
    {
        string types = string.Join(';', Recording.Types.Concat([".mid", ".midi"]).Select(t => "*" + t));
        var dialog = new OpenFileDialog { Filter = $"Recordings and MIDI files|{types}|All files|*.*", Title = "Pick a recording or MIDI file of this song" };
        if (dialog.ShowDialog(this) == true) MatchFile(dialog.FileName);
    }

    /// <summary>The sheet the way it is typed, which is what gets looked for in a recording.</summary>
    Song PlainSheet()
    {
        var plain = prefs.Copy();
        (plain.Spaced, plain.Recorded) = (true, false);
        return Library.Read(current!.Path, sheetText, plain);
    }

    async void MatchFile(string path)
    {
        string name = Path.GetFileName(path);
        if (testing || current is not { IsMidi: false } entry || player.Song is not { Notes.Length: > 0 }) { message = "Open the sheet of that song first. Then drop its recording here."; return; }
        ForgetRecording();
        message = "Looking for the sheet in the recording";
        var sheet = PlainSheet();
        try
        {
            var (match, seconds) = await Task.Run(() =>
            {
                if (Library.IsMidi(path))
                {
                    var midi = MidiReader.Read(name, path, File.ReadAllBytes(path));
                    return (SheetMatch.Find(sheet, FirstStep(sheet), often => HeardKeys.Of(midi, often)), midi.Length);
                }
                var recording = Recording.Read(path);
                return (Find(sheet, recording.Samples), recording.Seconds);
            });
            if (current != entry) return; // They moved on to another song.
            if (match is { IsSame: true }) UseMatch(sheet, match);
            else
            {
                pickedSeconds = seconds;
                message = $"That doesn't sound like this sheet. You can still use its length, under {GuessButton.Content}.";
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (current == entry) message = $"Couldn't read {name}: {e.Message}";
        }
    }

    static SheetMatch? Find(Song sheet, float[] samples)
    {
        double tuning = HeardKeys.TuningOf(samples);
        return SheetMatch.Find(sheet, FirstStep(sheet), often => HeardKeys.Of(samples, often, tuning));
    }

    static double FirstStep(Song sheet) => Library.Tempo(sheet, new(), Genre.Automatic) is var (bpm, perBeat, _) ? 60 / (bpm * perBeat) : 0.25;

    void UseMatch(Song sheet, SheetMatch match)
    {
        var before = beforeGuess ?? prefs.Copy();
        var (bpm, perBeat) = Library.Matched(sheet, match);
        prefs.Rhythm = Rhythm.Write(sheet, Rhythm.Of(sheet, match), bpm, perBeat);
        (prefs.Spaced, prefs.Recorded) = (true, true);
        SetTempo(bpm, perBeat, null);
        beforeGuess = before;
        message = match.IsClear ? $"Found it: {bpm:0.##} BPM, with the rhythm of the recording."
            : $"Probably {bpm:0.##} BPM, but the recording is quite different. Undo is under {GuessButton.Content}.";
    }

    // ---- listening to what this PC plays ----
    void Listen()
    {
        if (testing || current is not { IsMidi: false }) return;
        ForgetRecording();
        player.Stop(); // Or it would hear itself.
        try { listener = new(); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { message = "This PC has no sound to listen to right now."; return; }
        nextCheck = Environment.TickCount64;
        ShowSong();
    }

    string ListeningText()
    {
        double seconds = listener!.Heard.Seconds;
        return seconds < 1 ? "Play the real song on this PC, like a video in your browser"
            : found is null ? $"{Clock(seconds)}  Listening. A minute of the song is usually enough."
            : $"{Clock(seconds)}  Found it. Let it play on for the rhythm of the rest, or click Stop.";
    }

    async void KeepListening()
    {
        var (started, sound) = (listener, listener!.Heard);
        // The song is over, or somebody forgot about it.
        if (sound.Seconds > LongEnough || sound.Quiet > (found is not null ? 4 : sound.Seconds > FirstCheck ? 30 : 300)) { StopListening(); return; }
        if (checking || found is not null || sound.Seconds < FirstCheck || Environment.TickCount64 < nextCheck) return;
        checking = true;
        var (sheet, samples) = (PlainSheet(), sound.Samples);
        var match = await Task.Run(() => Find(sheet, samples));
        checking = false;
        nextCheck = Environment.TickCount64 + (long)(Between * 1000);
        if (listener == started && match is { IsClear: true }) found = match;
    }

    /// <summary>Looks for the sheet in everything that was heard.</summary>
    async void StopListening()
    {
        if (listener is null || current is not { } entry) return;
        var samples = listener.Heard.Samples;
        ForgetRecording();
        message = samples.Length < Shortest * HeardKeys.Rate ? "That was too short. A minute of the song is usually enough." : "Looking for the sheet in what you played";
        ShowSong();
        if (samples.Length < Shortest * HeardKeys.Rate) return;
        var sheet = PlainSheet();
        var match = await Task.Run(() => Find(sheet, samples));
        if (current != entry) return;
        if (match is { IsSame: true }) UseMatch(sheet, match);
        else message = "That didn't sound like this sheet. Play the real song, or a piano cover of it.";
    }

    void ForgetRecording()
    {
        listener?.Dispose();
        (listener, found, pickedSeconds) = (null, null, 0);
    }
}
