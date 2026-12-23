<img src="assets/icon.svg" width="64" height="64" alt="">

# Pianofy

Plays Virtual Piano sheets and MIDI files for you on Windows, either through your speakers or by pressing keys in Roblox, virtualpiano.net or any other 61-key piano.

![Pianofy playing Moonlight Sonata](assets/screenshot.png)

## Use it

1. Pick a song. Three come included. Add more by dropping in `.txt` or `.mid` files, or with **Paste a new sheet**.
2. **Listen here** previews it on your PC.
3. To play in a game, choose the game under **Play into** and press Play. Pianofy switches to that window, counts in, and pauses if you click away.

| Shortcut | Does |
|---|---|
| F4 | Play or pause |
| F6 | Stop |
| F7 / F8 | Slower / faster |
| F9 / F10 | Previous / next song |

Shortcuts work while the game is in front and can be changed in Settings.

**Getting the speed right:** when you copy a sheet from virtualpiano.net, include the part that says `LENGTH: 0:32`. Pianofy reads it, sets the speed, and removes it from the notes. You can also type the length yourself, or play the real song and press **Tap along** once for every note or chord.

**Sharps coming out as plain notes?** Raise **Shift hold** in Settings. If no notes arrive at all, the game may be running as administrator; Pianofy then has to as well.

## Sheets

New sheets use **As written** spacing: `asd` is quick, `a s d` is slower, and `|` or an empty line pauses longer. **Even** gives every note the same time, like VP Autoplayer. `[asd]` is a chord, and lines starting with `#` are ignored. Each song remembers its own tempo, speed and transposition. To change tempo partway, put a line like `#BPM 90` where it happens. Tempo and notes are kept in the file's first line, in the format VP Autoplayer uses, so its sheets work here:

```
#META {"bpm": 100, "subdiv": 4, "note": "Transposed -1"}
[adg] s s u o | s d f | o f f f d x
```

Songs live in `Documents\Pianofy Songs` unless you choose another folder. Settings are in `%AppData%\Pianofy`.

## Build

Needs the .NET 10 SDK.

```
dotnet run --project src/Pianofy
dotnet test
dotnet publish src/Pianofy -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Credits

Inspired by [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer). The three included sheets come from that project; see [THIRD-PARTY.md](THIRD-PARTY.md).
