using System.Windows;
using System.Windows.Media;

namespace Pianofy;

public partial class App : Application
{
    static readonly (string Name, uint Dark, uint Light)[] Palette =
    [
        ("Back", 0x131416, 0xF1F2F3), ("Surface", 0x1B1D20, 0xFFFFFF), ("Raised", 0x282B2F, 0xE4E6E8),
        ("Hover", 0x33373C, 0xD7DADD), ("Text", 0xF1F0EC, 0x191B1E), ("Muted", 0xA2A5AB, 0x5A5F66),
        ("Accent", 0xD9363C, 0xC4262E), ("AccentText", 0xFF7F82, 0xB01E26),
    ];

    public static void UseTheme(bool dark)
    {
        foreach (var (name, d, l) in Palette)
        {
            uint c = dark ? d : l;
            var brush = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
            brush.Freeze();
            Current.Resources[name] = brush;
        }
    }
}
