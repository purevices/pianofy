using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Pianofy.Engine;

namespace Pianofy;

public partial class App : Application
{
    static readonly (string Name, uint Dark, uint Light)[] Palette =
    [
        ("Back", 0xFF0A0A0B, 0xFFF3F3F5), ("Surface", 0xFF111113, 0xFFFFFFFF), ("Inset", 0xFF0A0A0B, 0xFFF8F8F9),
        ("Raised", 0xFF18181B, 0xFFEFEFF2), ("Float", 0xFF1A1A1D, 0xFFFFFFFF), ("Hover", 0xFF36363B, 0xFFC6C6CE),
        ("Text", 0xFFEDEDEF, 0xFF141416), ("Muted", 0xFFA1A1AA, 0xFF5E5E66),
        ("Accent", 0xFFFAFAFA, 0xFF151517), ("OnAccent", 0xFF0A0A0B, 0xFFFFFFFF),
        // See-through, so they sit on any of the surfaces above.
        ("Wash", 0x14FFFFFF, 0x120C0C0F), ("Track", 0x26FFFFFF, 0x2E0C0C0F),
        ("Line", 0x1FFFFFFF, 0x290C0C0F), ("Hairline", 0x12FFFFFF, 0x1A0C0C0F),
    ];

    /// <summary>Starts the slow parts of opening the window beside each other. This saves about 0.15 seconds.</summary>
    static App()
    {
        // Making the first control waits for WPF's drawing thread, so another thread has it started by then.
        var drawing = new Thread(() => { new DrawingVisual().RenderOpen().Close(); Dispatcher.Run(); }) { IsBackground = true };
        drawing.SetApartmentState(ApartmentState.STA);
        drawing.Start();
        // Code is compiled when it first runs, so run what the first song needs.
        Task.Run(() => Schedule.Build(SheetParser.Parse("", "", "[as] d f", true), new()));
    }

    static Mutex? only;

    /// <summary>False when another Pianofy is open with the same settings. It would overwrite them, and want the same shortcut keys.</summary>
    internal static bool IsOnly()
    {
        try { only = new(false, AppSettings.Id, out bool first); return first; }
        catch (UnauthorizedAccessException) { return false; } // That one runs as administrator.
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!IsOnly()) { Native.AskToShow(AppSettings.Id); Environment.Exit(0); }
        bool telling = false;
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (telling) return; // An error that comes back with every frame would open a message each time.
            telling = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AppSettings.CrashLogPath)!);
                File.AppendAllText(AppSettings.CrashLogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            MessageBox.Show($"Pianofy ran into an unexpected error:\n\n{args.Exception.Message}\n\nDetails were saved to:\n{AppSettings.CrashLogPath}",
                "Pianofy", MessageBoxButton.OK, MessageBoxImage.Error);
            telling = false;
        };
        base.OnStartup(e);
    }

    public static void UseTheme(bool dark)
    {
        foreach (var (name, d, l) in Palette)
        {
            uint c = dark ? d : l;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c));
            brush.Freeze();
            Current.Resources[name] = brush;
        }
    }
}
