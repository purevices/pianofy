using System.Windows;

namespace Pianofy;

/// <summary>Asks which song to search the web for.</summary>
public partial class SongFinder : Window
{
    public string Song => SongBox.Text.Trim();

    public SongFinder()
    {
        InitializeComponent();
        Loaded += (_, _) => SongBox.Focus();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    void Search(object s, RoutedEventArgs e)
    {
        if (Song.Length == 0) SongBox.Focus();
        else DialogResult = true;
    }
}
