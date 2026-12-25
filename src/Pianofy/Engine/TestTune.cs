namespace Pianofy.Engine;

/// <summary>
/// Ode to Joy, for finding out how fast a game reads the keyboard. Most of its chords mix plain and shifted keys, many
/// notes repeat, and it ends with a run through every key, so a game that can't keep up plays it audibly wrong. The run
/// also goes from soft to loud, for games that are told the loudness.
/// </summary>
public static class TestTune
{
    /// <summary>Seconds per slot.</summary>
    public const double Slot = 0.13;

    public static Song Song { get; } = Louder(SheetParser.Parse("Test tune", "", """
        [9IpG] - [IpG] - [oph] - [pj] - [6pj] - [oph] - [IpG] - [upf] -
        [9ypd] - [ypd] - [upf] - [IpG] - [6IpG] - - [upf] [6Tuf] - - -
        [9IpG] - [IpG] - [oph] - [pj] - [6pj] - [oph] - [IpG] - [upf] -
        [9ypd] - [ypd] - [upf] - [IpG] - [6Tuf] - - [ypd] [9yId] - - -
        {tTyYuiIoOpPasSd} [9yIpd]
        """, false));

    static Song Louder(Song song)
    {
        double run = song.Notes[^20].Start, end = song.Notes[^1].Start;
        return song with { Notes = [.. song.Notes.Select(n => n with { Velocity = n.Start < run ? Expression.Even : (int)(30 + 95 * (n.Start - run) / (end - run)) })] };
    }

    public static PlaySettings Settings(int fps, GamePedal pedal = GamePedal.Keys, bool loudness = false) =>
        new(Slot, Strength: loudness ? 1 : 0, Sustain: false, Fps: fps, Pedal: pedal, Loudness: loudness);
}
