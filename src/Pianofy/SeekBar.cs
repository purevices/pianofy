using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>The whole song at a glance: taller bars are busier passages. Click or drag to jump.</summary>
public sealed class SeekBar : FrameworkElement
{
    public static readonly DependencyProperty TrackProperty = Brush(nameof(Track));
    public static readonly DependencyProperty FillProperty = Brush(nameof(Fill));
    static DependencyProperty Brush(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(SeekBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public Player? Player { get; set; }
    public event Action? Seeked;

    Song? measured;
    double[] bars = [];
    double drawn;

    double Place(Song song) => Math.Min(Player!.Position / song.Length, 1) * ActualWidth;

    /// <summary>Follows the song. It takes a while to move by a pixel, so mostly there is nothing to draw.</summary>
    public void Follow()
    {
        if (Player?.Song is { Length: > 0 } song && Math.Abs(Place(song) - drawn) >= 0.5) InvalidateVisual();
    }

    public SeekBar() { Focusable = true; Cursor = Cursors.Hand; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, w, h));
        if (Player?.Song is not { Length: > 0 } song) { dc.DrawRectangle(Track, null, new(0, h - 3, w, 3)); return; }

        int count = Math.Max(1, (int)(w / 5));
        if (measured != song || bars.Length != count)
        {
            bars = new double[count];
            foreach (var n in song.Notes) bars[Math.Min(count - 1, (int)(n.Start / song.Length * count))]++;
            double max = Math.Max(1, bars.Max());
            for (int i = 0; i < count; i++) bars[i] /= max;
            measured = song;
        }

        if (Player.LoopStart is double a)
        {
            double x1 = a / song.Length * w, x2 = (Player.LoopEnd ?? a) / song.Length * w;
            dc.PushOpacity(0.18);
            dc.DrawRectangle(Fill, null, new(x1, 0, Math.Max(0, x2 - x1), h));
            dc.Pop();
            dc.DrawRectangle(Fill, null, new(x1, 0, 2, h));
            if (Player.LoopEnd is not null) dc.DrawRectangle(Fill, null, new(x2 - 2, 0, 2, h));
        }

        double at = drawn = Place(song), step = w / count;
        for (int i = 0; i < count; i++)
        {
            double bar = 3 + bars[i] * (h - 5);
            dc.DrawRoundedRectangle((i + 0.5) * step <= at ? Fill : Track, null, new(i * step, h - bar, step - 2, bar), 1.5, 1.5);
        }
        dc.DrawRectangle(Fill, null, new(Math.Clamp(at - 1, 0, w - 2), 0, 2, h));
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Fill, 1), new(0.5, 0.5, w - 1, h - 1));
    }

    void SeekTo(MouseEventArgs e)
    {
        if (Player?.Song is not { } song || ActualWidth <= 0) return;
        Player.Seek(e.GetPosition(this).X / ActualWidth * song.Length);
        Seeked?.Invoke();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); SeekTo(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) SeekTo(e); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Player is null || e.Key is not (Key.Left or Key.Right)) return;
        Player.Seek(Player.Position + (e.Key == Key.Left ? -5 : 5) * Player.Settings.UnitsPerSecond);
        Seeked?.Invoke();
        e.Handled = true;
    }
}
