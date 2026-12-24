<p align="center">
  <picture>
    <source media="(max-width: 620px)" srcset="https://raw.githubusercontent.com/purevices/pianofy/master/assets/banner-mobile.webp">
    <img src="assets/banner.webp" width="100%" alt="Pianofy — ピアノファイ — a piano autoplayer for Windows">
  </picture>
</p>

A free piano autoplayer for Roblox, Virtual Piano and other 61-key pianos on Windows. Paste a sheet or drop in a MIDI file, then hear it on a recorded grand piano or let Pianofy press the keys in your game.

[Download](https://github.com/purevices/pianofy/releases/latest) &nbsp; · &nbsp; [Website](https://purevices.github.io/pianofy/) &nbsp; · &nbsp; [All versions](https://github.com/purevices/pianofy/releases) &nbsp; · &nbsp; [Issues](https://github.com/purevices/pianofy/issues)

<br>

<img src="assets/screenshot.png" width="100%" alt="Pianofy with Moonlight Sonata loaded: playlists on the left, falling notes over a 61-key piano, and controls for sound, tempo and touch">

<h3>What it does &nbsp; <sub>機能</sub></h3>

**Seven recorded pianos.** Grand, soft, upright, electric, classic grand, living room and honky-tonk. You can add your own SoundFonts.

**Plays with feeling.** It brings out the melody, softens the chords and works the sustain pedal. MIDI files keep the loudness and pedal they were recorded with.

**Plays in your game.** It types into Roblox, virtualpiano.net or any other 61-key piano, and pauses when you click away.

**Finds the speed.** A small neural network that learned from 5,852 piano pieces reads the notes and sets the tempo as soon as you open a sheet. If the sheet comes with the song's length, it uses that.

**Playlists and practice.** Drag songs into playlists and let them play through. Loop a section, slow it down, transpose, or find the key that fits the keyboard best.

<h3>Install &nbsp; <sub>導入</sub></h3>

1. Download **`Pianofy.msi`** from the [latest release](https://github.com/purevices/pianofy/releases/latest). The pianos are inside, so it is about 370 MB.
2. Open it and follow the steps. It needs no administrator rights, and puts Pianofy on your desktop and in the Start menu.
3. If Windows asks for .NET, install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Windows may warn you first, because the installer is not signed. Click **More info**, then **Run anyway**.

**To update,** open the installer of the new version. It replaces the old one and keeps your songs, settings and any sounds you added.

**Rather not install?** Download `Pianofy.zip` instead, unzip it and open `Pianofy.exe`. Keep the `Sounds` folder next to it.

Works on 64-bit Windows 10 and 11.

<h3>First song &nbsp; <sub>使い方</sub></h3>

1. Click **Paste sheet**, or drop in a `.txt` or `.mid` file. Three classical pieces are included.
2. Choose **Listen here** for your speakers, or **Press keys** to play into the window you pick under **Play into**.
3. Press Play, or <kbd>F4</kbd> from inside your game.

When you copy a sheet from a website, include the part that says `LENGTH: 2:44`. Pianofy sets the speed from it and keeps it out of the notes.

<h3>Shortcuts &nbsp; <sub>操作</sub></h3>

| Keys | Action |
|:---|:---|
| <kbd>F4</kbd> | Play or pause |
| <kbd>F6</kbd> | Stop |
| <kbd>F7</kbd> <kbd>F8</kbd> | Slower, faster |
| <kbd>F9</kbd> <kbd>F10</kbd> | Previous, next song |
| <kbd>Ctrl</kbd> <kbd>F</kbd> | Search your songs |

The F keys work while your game is in front. You can change them in Settings.

<h3>Writing sheets &nbsp; <sub>楽譜</sub></h3>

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

<h3>Help &nbsp; <sub>困ったとき</sub></h3>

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

A sheet without a tempo gets a likely one by itself, and the button in the Tempo section says **Auto**. It is a guess: about 6 in 10 songs come out within a quarter of their real speed. Press the button to see the BPM for 12 kinds of music. To make it exact, type the real song's **BPM** or **Length**, or press **Tap along** and tap once for every note or chord while the real song plays.

</details>

<details>
<summary><b>I want a different piano sound</b></summary>
<br>

Put any SoundFont (`.sf2`) in the `Sounds` folder next to `Pianofy.exe` and restart. It appears under **Sound**. If you used the installer, the folder is `%LocalAppData%\Programs\Pianofy\Sounds`.

</details>

<h3>Build from source &nbsp; <sub>開発</sub></h3>

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/purevices/pianofy.git
cd pianofy
dotnet test
dotnet run --project src/Pianofy
```

The pianos are too big for the repository, so `dotnet run` uses the sound built into Windows. To make `Pianofy.msi` and `Pianofy.zip` like the ones in a release, copy the `.sf2` files from the release into `sounds`, then:

```powershell
powershell -ExecutionPolicy Bypass -File installer/build.ps1
```

<details>
<summary><b>Getting the pianos without the release</b></summary>
<br>

`sounds/get-sounds.ps1` downloads three of them. `tools/MakePianos` makes the other four from the recordings listed in [sounds/CREDITS.txt](sounds/CREDITS.txt), and needs ffmpeg.

</details>

<h3>Credits &nbsp; <sub>謝辞</sub></h3>

- **Grand piano:** Alexander Holm and the [Accurate-Salamander Project](https://www.ir.isas.jaxa.jp/~cyamauch/AccurateSalamander/), CC BY
- **Electric piano:** [jRhodes3d](https://github.com/sfzinstruments/jlearman.jRhodes3d) by Jeff Learman, CC BY 4.0
- **Classic grand piano:** Zenph Studios and [FreePats](https://freepats.zenvoid.org/Piano/), CC BY 3.0
- **The other pianos:** Karoryfer Samples, Versilian Studios, Ivy Audio and FreePats, CC0
- **Fonts:** [Inter](https://github.com/rsms/inter) and [Geist Mono](https://github.com/vercel/geist-font), SIL Open Font License 1.1
- **Included sheets, and the idea:** [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer), MIT

Full details are in [sounds/CREDITS.txt](sounds/CREDITS.txt) and [THIRD-PARTY.md](THIRD-PARTY.md). Pianofy is not affiliated with Roblox or Virtual Piano.
