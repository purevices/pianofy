using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>Falling notes above a 61-key keyboard. Ivory notes are plain keys, red notes need Shift.</summary>
public sealed class PianoView : FrameworkElement
{
    const double SecondsVisible = 3;
    static readonly Brush Lacquer = Solid(0x0D, 0x0E, 0x10), Lane = Solid(0x15, 0x17, 0x1A), Rule = Solid(0x26, 0x29, 0x2D);
    static readonly Brush Ivory = Solid(0xEC, 0xE9, 0xE1), Ebony = Solid(0x1A, 0x1B, 0x1E), Felt = Solid(0xE0, 0x3A, 0x40);
    static readonly Brush Ink = Solid(0x4A, 0x4B, 0x4F), White = Solid(0xFF, 0xFF, 0xFF), Pressed = Solid(0xF2, 0x8B, 0x8B);
    static readonly Pen Edge = Frozen(new Pen(Solid(0x9A, 0x97, 0x90), 1)), Beat = Frozen(new Pen(Rule, 1));
    static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    readonly Dictionary<(char, double, Brush), FormattedText> glyphs = [];
    public Player? Player { get; set; }

    static SolidColorBrush Solid(byte r, byte g, byte b) => Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)));
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static readonly int[] WhiteIndex = BuildWhiteIndex();
    static int[] BuildWhiteIndex()
    {
        var map = new int[PianoLayout.High - PianoLayout.Low + 1];
        for (int i = 0, n = 0; i < map.Length; i++) map[i] = PianoLayout.IsSharp(PianoLayout.Low + i) ? n : n++;
        return map;
    }

    static Rect KeyRect(int pitch, double width, double top, double height)
    {
        double w = width / 36;
        int i = WhiteIndex[pitch - PianoLayout.Low];
        return PianoLayout.IsSharp(pitch)
            ? new(i * w - w * 0.31, top, w * 0.62, height * 0.6)
            : new(i * w, top, w, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 100 || height < 60) return;
        double keys = Math.Clamp(width / 36 * 4, 56, 112), roll = Math.Max(0, height - keys);
        dc.PushClip(new RectangleGeometry(new(0, 0, width, height)));
        dc.DrawRectangle(Lacquer, null, new(0, 0, width, height));

        // Faint lanes under the sharps carry the keyboard's pattern up the roll.
        for (int p = PianoLayout.Low; p <= PianoLayout.High; p++)
            if (PianoLayout.IsSharp(p)) { var r = KeyRect(p, width, 0, 1); dc.DrawRectangle(Lane, null, new(r.X, 0, r.Width, roll)); }

        var down = new HashSet<int>();
        if (Player is { Song: { } song } player)
        {
            var schedule = player.Schedule;
            double now = player.Position, span = SecondsVisible * player.Settings.UnitsPerSecond;
            double scale = roll / span;

            dc.PushClip(new RectangleGeometry(new(0, 0, width, roll)));
            if (!song.IsMidi && !song.ChangesTempo)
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
                dc.DrawRoundedRectangle(sharp ? Felt : Ivory, null, r, 3, 3);
                double size = Math.Min(12, key.Width * 0.62);
                if (noteHeight > size + 5 && size >= 8)
                    Glyph(dc, PianoLayout.KeyFor(h.Pitch), size, sharp ? White : Ink, r.X + r.Width / 2, r.Bottom - size * 0.75 - 2);
            }
            dc.Pop();
        }

        for (int p = PianoLayout.Low; p <= PianoLayout.High; p++)
            if (!PianoLayout.IsSharp(p)) DrawKey(dc, p, down.Contains(p), width, roll, keys);
        for (int p = PianoLayout.Low; p <= PianoLayout.High; p++)
            if (PianoLayout.IsSharp(p)) DrawKey(dc, p, down.Contains(p), width, roll, keys);
        // The strip of red felt that sits behind a real piano's keys.
        dc.DrawRectangle(Felt, null, new(0, roll - 1, width, 3));
        dc.Pop();
    }

    void DrawKey(DrawingContext dc, int pitch, bool down, double width, double top, double height)
    {
        var r = KeyRect(pitch, width, top, height);
        bool sharp = PianoLayout.IsSharp(pitch);
        double size = Math.Min(13, r.Width * (sharp ? 0.7 : 0.55));
        if (sharp)
        {
            dc.DrawRoundedRectangle(down ? Felt : Ebony, null, r, 2, 2);
            if (size >= 8) Glyph(dc, PianoLayout.KeyFor(pitch), size, White, r.X + r.Width / 2, r.Bottom - size);
        }
        else
        {
            dc.DrawRectangle(down ? Pressed : Ivory, Edge, r);
            if (size >= 8) Glyph(dc, PianoLayout.KeyFor(pitch), size, Ink, r.X + r.Width / 2, r.Bottom - size);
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
