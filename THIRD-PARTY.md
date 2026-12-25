# Third-party material

The sheets in `src/Pianofy/Sheets` are from [VP Autoplayer](https://github.com/DayLime/VP-Autoplayer), under this license:

```
MIT License

Copyright (c) 2025

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

```

## Piano sounds

See [sounds/CREDITS.txt](sounds/CREDITS.txt).

## Tempo guesses

The numbers in `src/Pianofy/Engine/tempo.bin` were learned from the notes and tempos of 111,360 piano pieces and piano parts in these collections. None of the music is in the app.

- [ADL Piano MIDI](https://github.com/lucasnfe/adl-piano-midi) by Lucas N. Ferreira, Levi H. S. Lelis and Jim Whitehead, which is based on the [Lakh MIDI Dataset](https://colinraffel.com/projects/lmd/) by Colin Raffel, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- [POP909](https://github.com/music-x-lab/POP909-Dataset) by Ziyu Wang, Ke Chen, Junyan Jiang, Yiyi Zhang, Maoran Xu, Shuqi Dai, Guxian Bin and Gus Xia, under the MIT License.
- The piano parts of the [Lakh MIDI Dataset](https://colinraffel.com/projects/lmd/) by Colin Raffel, from his thesis "Learning-Based Methods for Comparing Sequences, with Applications to Audio-to-MIDI Alignment and Matching", licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- The piano scores of [PDMX](https://zenodo.org/records/15571083), "A Large-Scale Public Domain MusicXML Dataset for Symbolic Music Processing", by Phillip Long, Zachary Novack, Julian McAuley and Taylor Berg-Kirkpatrick, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## Song lengths and BPM

The numbers in `src/Pianofy/Songs.bin` come from two collections in the public domain, under [CC0](https://creativecommons.org/publicdomain/zero/1.0/). The file has no names in it, only a number made from each one.

- [MusicBrainz](https://musicbrainz.org/) by the MetaBrainz Foundation and its contributors: how long recordings last, from the export of 16 December 2026.
- [AcousticBrainz](https://acousticbrainz.org/) by the Music Technology Group of Universitat Pompeu Fabra and the MetaBrainz Foundation: the BPM that was measured in them, from the last export of 23 June 2022.

## Fonts

[Inter](https://github.com/rsms/inter), Copyright (c) 2016 The Inter Project Authors, and [Geist Mono](https://github.com/vercel/geist-font), Copyright 2026 The Geist Project Authors, are built into the app under the SIL Open Font License 1.1: [Inter](src/Pianofy/Fonts/Inter-OFL.txt), [Geist Mono](src/Pianofy/Fonts/GeistMono-OFL.txt).

## Libraries

### [MeltySynth](https://github.com/sinshu/meltysynth)

```
MIT License

C# Synth (http://csharpsynthproject.codeplex.com):
Copyright (C) 2014 Alex Veltsistas

TinySoundFont (https://github.com/schellingb/TinySoundFont):
Copyright (C) 2017, 2018 Bernhard Schelling
Based on SFZero, Copyright (C) 2012 Steve Folta (https://github.com/stevefolta/SFZero)

MeltySynth:
Copyright (C) 2021 Nobuaki Tanaka

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### [.NET](https://github.com/dotnet/runtime) and [WPF](https://github.com/dotnet/wpf)

Made by the .NET Foundation and contributors, and included in the app. Their licences are in the `Licenses` folder next to it.

### [NAudio](https://github.com/naudio/NAudio)

```
Copyright 2008-2026 Mark Heath

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```
