<div align="center">

<img src="assets/icon.svg" width="88" height="88" alt="Pianofy logo">

# Pianofy

**A piano autoplayer for Windows.**<br>
Paste a Virtual Piano sheet or drop in a MIDI file. Hear it on a recorded grand piano, or let Pianofy press the keys in your game.

[![Release](https://img.shields.io/github/v/release/purevices/pianofy?style=flat-square&color=27272b&labelColor=0a0a0b)](https://github.com/purevices/pianofy/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-131416?style=flat-square)
![.NET 10](https://img.shields.io/badge/.NET-10-131416?style=flat-square)

[**Download**](https://github.com/purevices/pianofy/releases/latest) · [Quick start](#quick-start) · [Sheet format](#sheet-format) · [Build from source](#build-from-source)

<br>

<img src="assets/screenshot.png" width="900" alt="Pianofy with Moonlight Sonata loaded: playlists on the left, falling notes over a 61-key piano, and controls for sound, tempo and touch">

</div>

## Features

| | |
|---|---|
| **Seven recorded pianos** | Grand, soft, upright, electric, classic grand, living room and honky-tonk. Add your own SoundFonts too. |
| **Plays with feeling** | Brings out the melody, softens the chords and works the sustain pedal. MIDI files keep the loudness and pedal they were recorded with. |
| **Plays in your game** | Types into Roblox, virtualpiano.net or any other 61-key piano, and pauses when you click away. |
| **Finds the speed** | Reads the song's length from a pasted sheet and sets the tempo. No length? Tap along to the real song. |
| **Playlists** | Drag songs in, drag to reorder, and let them play through. |
| **Practice tools** | Loop a section, slow it down, transpose, or find the key that fits the keyboard best. |

## Install

1. Download **`Pianofy.zip`** from the [latest release](https://github.com/purevices/pianofy/releases/latest). The pianos are inside, so it is about 450 MB.
2. Unzip it and open **`Pianofy.exe`**. Keep the `Sounds` folder next to it.
3. If Windows asks for .NET, install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Quick start

1. **Add a song.** Click **Paste sheet**, or drop in a `.txt` or `.mid` file. Three classical pieces are included.
2. **Choose where it plays.** **Listen here** uses your speakers. **Press keys** plays into the window you pick under **Play into**.
3. **Press Play**, or F4 from inside your game.

| Shortcut | Action |
|:---|:---|
| <kbd>F4</kbd> | Play or pause |
| <kbd>F6</kbd> | Stop |
| <kbd>F7</kbd> <kbd>F8</kbd> | Slower, faster |
| <kbd>F9</kbd> <kbd>F10</kbd> | Previous, next song |
| <kbd>Ctrl</kbd> <kbd>F</kbd> | Search your songs (only inside Pianofy) |

You can change the F keys in Settings.

> [!TIP]
> When you copy a sheet from a website, include the part that says `LENGTH: 2:44`. Pianofy sets the speed from it and keeps it out of the notes.

## Sheet format

| Write | To play |
|:---|:---|
| `asd` | Notes one after another |
| `a s d` | The same, more slowly |
| `[asd]` | A chord |
| `{asd}` | A fast run |
| `-` | A pause as long as one note |
| `\|` or an empty line | A longer pause |
| `#BPM 90` | A new tempo from this line on |

This is **Spaced** timing, the default for new sheets. Switch to **Even** to give every note the same time.

<details>
<summary><b>File format and VP Autoplayer sheets</b></summary>
<br>

Each song is a text file. Its tempo and notes are saved in the first line, in the format VP Autoplayer uses, so sheets from there work as they are:

```
#META {"bpm": 100, "subdiv": 4, "note": "Transposed -1"}
[adg] s s u o | s d f | o f f f d x
```

Other lines starting with `#` are ignored. Songs are kept in `Documents\Pianofy Songs` unless you choose another folder, and settings in `%AppData%\Pianofy`.

</details>

## Troubleshooting

<details>
<summary><b>Sharps come out as plain notes</b></summary>
<br>

Raise **Shift hold** in Settings. Some games need Shift held a little longer to notice it.

</details>

<details>
<summary><b>No notes reach the game</b></summary>
<br>

The game may be running as administrator. Close Pianofy and run it as administrator too.

</details>

<details>
<summary><b>The song is too fast or too slow</b></summary>
<br>

Type the real song's length into **Length**. Or press **Tap along** and tap once for every note or chord while the real song plays.

</details>

<details>
<summary><b>I want a different piano sound</b></summary>
<br>

Put any SoundFont (`.sf2`) in the `Sounds` folder next to `Pianofy.exe` and restart. It appears under **Sound**.

</details>

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/purevices/pianofy.git
cd pianofy
dotnet test
dotnet run --project src/Pianofy
```

The pianos are too big for the repository, so `dotnet run` uses the sound built into Windows. To make a full build, copy the `.sf2` files from the release into `sounds`, then:

```powershell
dotnet publish src/Pianofy -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

<details>
<summary><b>Getting the pianos without the release</b></summary>
<br>

`sounds/get-sounds.ps1` downloads three of them. `tools/MakePianos` makes the other four from the recordings listed in [sounds/CREDITS.txt](sounds/CREDITS.txt), and needs ffmpeg.

</details>

## Credits

- **Grand piano:** Alexander Holm and the [Accurate-Salamander Project](https://www.ir.isas.jaxa.jp/~cyamauch/AccurateSalamander/), CC BY
- **Electric piano:** [jRhodes3d](https://github.com/sfzinstruments/jlearman.jRhodes3d) by Jeff Learman, CC BY 4.0
- **Classic grand piano:** Zenph Studios and [FreePats](https://freepats.zenvoid.org/Piano/), CC BY 3.0
- **The other pianos:** Karoryfer Samples, Versilian Studios, Ivy Audio and FreePats, CC0
- **Fonts:** [Inter](https://github.com/rsms/inter) and [Geist Mono](https://github.com/vercel/geist-font), SIL Open Font License 1.1
- **Included sheets, and the idea:** [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer), MIT

Full details are in [sounds/CREDITS.txt](sounds/CREDITS.txt) and [THIRD-PARTY.md](THIRD-PARTY.md). Pianofy is not affiliated with Roblox or Virtual Piano.
