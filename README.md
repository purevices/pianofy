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

**Seven recorded pianos.** Grand, soft, upright, electric, classic grand, living room and honky-tonk. The grand comes with the app, and the others are downloaded when you choose them. You can add your own SoundFonts.

**Plays with feeling.** It brings out the melody, plays a chorus louder than a verse, breathes between phrases and works the sustain pedal. MIDI files keep the loudness and pedal they were recorded with.

**Plays in your game.** It types into Roblox, virtualpiano.net or any other 61-key piano, and pauses when you click away. It never presses keys faster than the game can see them, so sharps and fast chords come out right. Games with 88 keys, a pedal on the space bar or real loudness work too.

**Finds the speed.** Pianofy reads the notes of a sheet, and knows the length and BPM of a million songs without going online. For the exact tempo and rhythm, drop in a recording or MIDI file of the song, or let Pianofy listen while the song plays on your PC.

**Playlists and practice.** Drag songs into playlists and let them play through. Loop a section, slow it down, transpose, or find the key that fits the keyboard best.

<h3>Install &nbsp; <sub>導入</sub></h3>

1. Download **`Pianofy.msi`** from the [latest release](https://github.com/purevices/pianofy/releases/latest). It is about 96 MB.
2. Open it and follow the steps. It needs no administrator rights, and puts Pianofy on your desktop and in the Start menu. Nothing else has to be installed.

Windows may warn you first, because the installer is not signed. Click **More info**, then **Run anyway**.

**To update,** open the installer of the new version. It replaces the old one and keeps your songs, settings and any sounds you added.

**Rather not install?** Download `Pianofy.zip` instead, unzip it and open `Pianofy.exe`. Keep the other files next to it.

Works on 64-bit Windows 10 and 11.

<h3>First song &nbsp; <sub>使い方</sub></h3>

1. Click **Paste sheet**, or drop in a `.txt` or `.mid` file. Three classical pieces are included.
2. Choose **Listen here** for your speakers, or **Press keys** to play into the window you pick under **Play into**.
3. Press Play, or <kbd>F4</kbd> from inside your game.

When you copy a sheet from a website, include the part that says `LENGTH: 2:44`. Pianofy sets the speed from it and keeps it out of the notes. Words such as `Verse 1`, `Chorus x2` or `Artist: ...` are not played either.

<h3>Shortcuts &nbsp; <sub>操作</sub></h3>

| Keys | Action |
|:---|:---|
| <kbd>F4</kbd> | Play or pause |
| <kbd>F6</kbd> | Stop |
| <kbd>F7</kbd> <kbd>F8</kbd> | Slower, faster |
| <kbd>F9</kbd> <kbd>F10</kbd> | Previous, next song |
| <kbd>Ctrl</kbd> <kbd>F</kbd> | Search your songs |

The F keys work in your game, and everywhere while a song plays on your speakers. The rest of the time they belong to your other programs. You can change them in Settings.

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

This is **Spaced** timing, the default for new sheets. Switch to **Even** to give every note the same time. **Recorded** appears once you have matched the sheet with a recording, and has its rhythm and speed.

<details>
<summary><b>File format and VP Autoplayer sheets</b></summary>
<br>

Each song is a text file. Its tempo and notes are saved in the first line, in the format VP Autoplayer uses, so sheets from there work as they are:

```
#META {"bpm": 100, "subdiv": 4, "note": "Transposed -1"}
[adg] s s u o | s d f | o f f f d x
```

Other lines starting with `#` are ignored. The rhythm of a recording is saved in the first line too. Songs are kept in `Documents\Pianofy Songs` unless you choose another folder, and settings in `%AppData%\Pianofy`.

</details>

<h3>Help &nbsp; <sub>困ったとき</sub></h3>

<details>
<summary><b>Sharps or fast notes come out wrong</b></summary>
<br>

A game only looks at the keyboard once per frame. Open Settings and choose the **Frames a second** your game really reaches. If you are not sure, press **Play a test tune into the game**. It is Ode to Joy, and sounds wrong when the number is too high.

In Roblox, also turn off **Shift Lock Switch** (<kbd>Esc</kbd>, Settings). Sharps are played with Shift.

</details>

<details>
<summary><b>Notes ring too long or stop too soon in the game</b></summary>
<br>

Tell Pianofy under **Sustain pedal** in Settings what your game does:

- **Hold the keys** works everywhere. Keys stay down for as long as a pedal would keep the notes ringing.
- **Space holds it** is for games where notes ring while the space bar is down.
- **Space lifts it** is for games where notes ring by themselves and the space bar stops them, like Visual Pianos.
- **None** lets go of every note when it ends.

</details>

<details>
<summary><b>The game plays every note equally loud</b></summary>
<br>

Most games can't do anything else. Visual Pianos can: turn on **Soft and loud, for Visual Pianos** in Settings, and it is told how loud each note is with <kbd>Alt</kbd> and a key. Leave this off in other games and in a browser, or you get wrong notes. The test tune ends with a run that gets louder, so you can hear whether it works.

</details>

<details>
<summary><b>No notes reach the game</b></summary>
<br>

The game may be running as administrator. Close Pianofy and run it as administrator too.

</details>

<details>
<summary><b>The song is too fast or too slow</b></summary>
<br>

A sheet without a tempo gets a likely one by itself. The button in the Tempo section then says **Auto**, and the percentage next to it is how likely the speed is to be within a quarter of the real one. Press the button for ways to make it exact:

- **Match a recording or MIDI file** finds the sheet in it, and copies the tempo and the rhythm. Dropping the file on Pianofy does the same.
- **Listen to the song** does that with whatever your PC is playing, like a video in your browser. A minute is usually enough. The sound is never saved.
- **Same length as the recording** is there for songs Pianofy knows.

You can also type the real song's **Length**, or press **Tap along** and tap once for every note or chord while the real song plays. Its **BPM** alone settles the speed only if the spaces in the sheet are exact, and most people type them by feel.

</details>

<details>
<summary><b>Is it allowed in Roblox?</b></summary>
<br>

[Roblox's rules](https://en.help.roblox.com/hc/en-us/articles/56300668614548-Third-Party-Programs-and-Your-Roblox-Account) speak against programs that play for you, so using Pianofy there is at your own risk. Pianofy only presses keys on your keyboard. It does not change Roblox or its files.

</details>

<details>
<summary><b>I want a different piano sound</b></summary>
<br>

Choose one under **Sound**. A piano with a size next to it is downloaded once, 4 to 31 MB, and kept in `%LocalAppData%\Pianofy\Pianos`. This is the only thing Pianofy itself fetches from the internet.

For your own sounds, put any SoundFont (`.sf2`) in the `Sounds` folder next to `Pianofy.exe` and restart. It appears under **Sound**. If you used the installer, the folder is `%LocalAppData%\Programs\Pianofy\Sounds`.

</details>

<h3>Build from source &nbsp; <sub>開発</sub></h3>

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/purevices/pianofy.git
cd pianofy
dotnet test
dotnet run --project src/Pianofy
```

The pianos are too big for the repository, so `dotnet run` starts with the sound built into Windows and offers to download the others. This makes `Pianofy.msi` and `Pianofy.zip` like the ones in a release, and downloads the grand piano first:

```powershell
powershell -ExecutionPolicy Bypass -File installer/build.ps1
```

<details>
<summary><b>Making the pianos yourself</b></summary>
<br>

`sounds/get-sounds.ps1` downloads three of them. `tools/MakePianos` makes the other four from the recordings listed in [sounds/CREDITS.txt](sounds/CREDITS.txt), and needs ffmpeg. `tools/MakePianos pack` then turns each `.sf2` into the small `.piano` file that Pianofy uses, without losing anything.

</details>

<h3>Credits &nbsp; <sub>謝辞</sub></h3>

- **Grand piano:** Alexander Holm and the [Accurate-Salamander Project](https://www.ir.isas.jaxa.jp/~cyamauch/AccurateSalamander/), CC BY
- **Electric piano:** [jRhodes3d](https://github.com/sfzinstruments/jlearman.jRhodes3d) by Jeff Learman, CC BY 4.0
- **Classic grand piano:** Zenph Studios and [FreePats](https://freepats.zenvoid.org/Piano/), CC BY 3.0
- **The other pianos:** Karoryfer Samples, Versilian Studios, Ivy Audio and FreePats, CC0
- **Fonts:** [Inter](https://github.com/rsms/inter) and [Geist Mono](https://github.com/vercel/geist-font), SIL Open Font License 1.1
- **Song lengths and BPM:** [MusicBrainz](https://musicbrainz.org/) and [AcousticBrainz](https://acousticbrainz.org/), CC0
- **Included sheets, and the idea:** [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer), MIT

Full details are in [sounds/CREDITS.txt](sounds/CREDITS.txt) and [THIRD-PARTY.md](THIRD-PARTY.md). Pianofy is not affiliated with Roblox or Virtual Piano.
