<img src="assets/icon.svg" width="64" height="64" alt="">

# Pianofy

Plays Virtual Piano sheets and MIDI files for you on Windows, either through your speakers or by pressing keys in Roblox, virtualpiano.net or any other 61-key piano.

![Pianofy playing Moonlight Sonata](assets/screenshot.png)

## Install

1. Download `Pianofy.zip` from [Releases](https://github.com/purevices/pianofy/releases/latest). It is large because the pianos are inside.
2. Unzip it and open `Pianofy.exe`. Keep the `Sounds` folder next to it.
3. If Windows asks for .NET, install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Use it

1. Pick a song. Three come included. Add more by dropping in `.txt` or `.mid` files, or with **Paste a new sheet**.
2. **Listen here** plays it on your PC. Choose from seven recorded pianos under **Sound**. Pianofy brings out the melody and uses the pedal by itself; MIDI files keep the loudness and pedal they were recorded with. You can turn this off in Settings. To add your own, put a SoundFont (`.sf2`) in the `Sounds` folder next to `Pianofy.exe` and restart.
3. To play in a game, choose the game under **Play into** and press Play. Pianofy switches to that window, counts in, and pauses if you click away.

| Shortcut | Does |
|---|---|
| F4 | Play or pause |
| F6 | Stop |
| F7 / F8 | Slower / faster |
| F9 / F10 | Previous / next song |

Shortcuts work while the game is in front and can be changed in Settings.

**Getting the speed right:** when you copy a sheet from virtualpiano.net, include the part that says `LENGTH: 0:32`. Pianofy reads it, sets the speed, and removes it from the notes. A "How to Play" explanation of the symbols is removed too. You can also type the length yourself, or play the real song and press **Tap along** once for every note or chord.

**Sharps coming out as plain notes?** Raise **Shift hold** in Settings. If no notes arrive at all, the game may be running as administrator; Pianofy then has to as well.

## Playlists

Press **+** to make a playlist, then drag songs onto it. Inside a playlist, drag to change the order; it plays through on its own. Right-click a song or playlist for more. Removing a song from a playlist never deletes it.

**Find songs** searches the web for a sheet in your browser. Copy the notes there and Pianofy saves the song by itself. Copy the page's length too and the speed is set. It only looks at what you copy while that window is waiting.

## Sheets

New sheets use **Spaced** spacing: `asd` is quick, `a s d` is slower, and `|` or an empty line pauses longer. **Even** gives every note the same time, like VP Autoplayer. `[asd]` is a chord, `{asd}` is a fast run, each `-` is a pause as long as a note, and lines starting with `#` are ignored. Each song remembers its own tempo, speed and transposition. To change tempo partway, put a line like `#BPM 90` where it happens. Tempo and notes are kept in the file's first line, in the format VP Autoplayer uses, so its sheets work here:

```
#META {"bpm": 100, "subdiv": 4, "note": "Transposed -1"}
[adg] s s u o | s d f | o f f f d x
```

Songs live in `Documents\Pianofy Songs` unless you choose another folder. Settings are in `%AppData%\Pianofy`.

## Build

Needs the .NET 10 SDK.

The pianos are too big for the repository. The quickest way to get all seven is to copy the `.sf2` files from the release's `Sounds` folder into `sounds`. Otherwise, the script below downloads three of them; `tools/MakePianos` makes the other four from the recordings listed in [sounds/CREDITS.txt](sounds/CREDITS.txt), and needs ffmpeg. Without them, or with `dotnet run`, you get the sound built into Windows.

```
powershell -ExecutionPolicy Bypass -File sounds/get-sounds.ps1
dotnet run --project src/Pianofy
dotnet test
dotnet publish src/Pianofy -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Credits

Inspired by [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer). The three included sheets come from that project; see [THIRD-PARTY.md](THIRD-PARTY.md).

The grand piano is by Alexander Holm and the Accurate-Salamander Project, and the electric piano by Jeff Learman, both under CC BY. All seven are credited in [sounds/CREDITS.txt](sounds/CREDITS.txt).
