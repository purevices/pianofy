using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>Falling notes above a keyboard of 61 keys, or of 88 for songs that use them. White notes are plain keys, grey notes need Shift.</summary>
public sealed class PianoView : FrameworkElement
{
    const double SecondsVisible = 3;
    static readonly Brush Roll = Solid(0x0A, 0x0A, 0x0B), Lane = Solid(0x10, 0x10, 0x12);
    static readonly Brush WhiteKey = Solid(0x27, 0x27, 0x2B), BlackKey = Solid(0x0A, 0x0A, 0x0B), Letter = Solid(0xA1, 0xA1, 0xAA);
    static readonly Brush Plain = Solid(0xFA, 0xFA, 0xFA), Shifted = Solid(0x8E, 0x8E, 0x98), Ink = Solid(0x0A, 0x0A, 0x0B);
    static readonly Pen Edge = Frozen(new Pen(Roll, 1)), Rim = Frozen(new Pen(Solid(0x3A, 0x3A, 0x40), 1)), Beat = Frozen(new Pen(Solid(0x1C, 0x1C, 0x1F), 1));
    static readonly Typeface Face = new(new FontFamily(new Uri("pack://application:,,,/Pianofy;component/"), "./Fonts/#Geist Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    readonly Dictionary<(char, double, Brush), FormattedText> glyphs = [];
    public Player? Player { get; set; }

    static SolidColorBrush Solid(byte r, byte g, byte b) => Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)));
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    /// <summary>How many white keys there are below each pitch.</summary>
    static readonly int[] WhitesBelow = [.. Enumerable.Range(0, 129).Select(p => Enumerable.Range(0, p).Count(q => !PianoLayout.IsSharp(q)))];

    Schedule? measured;
    int lowest = PianoLayout.Low, highest = PianoLayout.High;
    int Whites => WhitesBelow[highest + 1] - WhitesBelow[lowest];

    /// <summary>Shows the ends of the piano only for songs that reach them, because it makes every key narrower.</summary>
    void Measure(Schedule schedule)
    {
        if (measured == schedule) return;
        measured = schedule;
        bool wide = schedule.Hits.Any(h => h.Pitch is < PianoLayout.Low or > PianoLayout.High);
        (lowest, highest) = wide ? (PianoLayout.Lowest, PianoLayout.Highest) : (PianoLayout.Low, PianoLayout.High);
    }

    Rect KeyRect(int pitch, double width, double top, double height)
    {
        double w = width / Whites;
        int i = WhitesBelow[pitch] - WhitesBelow[lowest];
        return PianoLayout.IsSharp(pitch)
            ? new(i * w - w * 0.31, top, w * 0.62, height * 0.6)
            : new(i * w, top, w, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 100 || height < 60) return;
        Measure(Player?.Schedule ?? Schedule.Empty);
        // In a low window the keys leave at least half of it to the notes.
        double keys = Math.Min(Math.Clamp(width / Whites * 4, 56, 112), Math.Max(40, height * 0.45)), roll = height - keys;
        dc.PushClip(new RectangleGeometry(new(0, 0, width, height)));
        dc.DrawRectangle(Roll, null, new(0, 0, width, height));

        // Faint lanes under the sharps carry the keyboard's pattern up the roll.
        for (int p = lowest; p <= highest; p++)
            if (PianoLayout.IsSharp(p)) { var r = KeyRect(p, width, 0, 1); dc.DrawRectangle(Lane, null, new(r.X, 0, r.Width, roll)); }

        var down = new HashSet<int>();
        if (Player is { Song: { } song } player)
        {
            var schedule = player.Schedule;
            double now = player.Position, span = SecondsVisible * player.Settings.UnitsPerSecond;
            double scale = roll / span;

            dc.PushClip(new RectangleGeometry(new(0, 0, width, roll)));
            if (song is { IsMidi: false, ChangesTempo: false, IsRecorded: false })
                for (double t = Math.Ceiling(now / 4) * 4; t < now + span; t += 4)
                {
                    double y = Math.Round(roll - (t - now) * scale) + 0.5;
                    dc.DrawLine(Beat, new(0, y), new(width, y));
                }

            for (int i = schedule.IndexAt(now - schedule.LongestHit); i < schedule.Hits.Count; i++)
            {
                var h = schedule.Hits[i];
                if (h.Time > now + span) break;
                if (h.Release <= now) continue;
                bool sounding = h.Time <= now && player.State != PlayState.Stopped;
                if (sounding) down.Add(h.Pitch);

                bool sharp = PianoLayout.IsSharp(h.Pitch);
                var key = KeyRect(h.Pitch, width, 0, 1);
                double bottom = roll - (h.Time - now) * scale, noteHeight = Math.Max(5, (h.Release - h.Time) * scale - 2);
                var r = new Rect(key.X + 1.5, bottom - noteHeight, key.Width - 3, noteHeight);
                dc.DrawRoundedRectangle(sharp ? Shifted : Plain, null, r, 4, 4);
                double size = Math.Min(12, key.Width * 0.62);
                if (noteHeight > size + 2 && size >= 8)
                    Glyph(dc, PianoLayout.KeyFor(h.Pitch), size, Ink, r.X + r.Width / 2, noteHeight < size * 2 ? r.Y + noteHeight / 2 : r.Bottom - size * 0.75 - 2);
            }
            dc.Pop();
        }

        for (int p = lowest; p <= highest; p++)
            if (!PianoLayout.IsSharp(p)) DrawKey(dc, p, down.Contains(p), width, roll, keys);
        for (int p = lowest; p <= highest; p++)
            if (PianoLayout.IsSharp(p)) DrawKey(dc, p, down.Contains(p), width, roll, keys);
        dc.DrawRectangle(Plain, null, new(0, roll - 1, width, 1));
        dc.Pop();
    }

    void DrawKey(DrawingContext dc, int pitch, bool down, double width, double top, double height)
    {
        var r = KeyRect(pitch, width, top, height);
        bool sharp = PianoLayout.IsSharp(pitch);
        double size = Math.Min(13, r.Width * (sharp ? 0.7 : 0.55));
        if (sharp)
        {
            dc.DrawRoundedRectangle(down ? Plain : BlackKey, down ? null : Rim, r, 3, 3);
            if (size >= 8) Glyph(dc, PianoLayout.KeyFor(pitch), size, down ? Ink : Letter, r.X + r.Width / 2, r.Bottom - size);
        }
        else
        {
            dc.DrawRoundedRectangle(down ? Plain : WhiteKey, Edge, r, 4, 4);
            if (size >= 8) Glyph(dc, PianoLayout.KeyFor(pitch), size, down ? Ink : Letter, r.X + r.Width / 2, r.Bottom - size);
        }
    }

    void Glyph(DrawingContext dc, char c, double size, Brush brush, double x, double y)
    {
        size = Math.Round(size);
        if (!glyphs.TryGetValue((c, size, brush), out var text))
            glyphs[(c, size, brush)] = text = new(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new(x - text.Width / 2, y - text.Height / 2));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { glyphs.Clear(); base.OnDpiChanged(oldDpi, newDpi); }
}
