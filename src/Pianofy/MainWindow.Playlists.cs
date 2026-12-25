using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Pianofy.Engine;

namespace Pianofy;

/// <summary>Playlists, the song list they fill, and dragging between the two.</summary>
public partial class MainWindow
{
    const string SongFormat = "Pianofy.Song";
    readonly Dictionary<string, SongEntry> entries = new(StringComparer.OrdinalIgnoreCase);
    List<SongEntry> shown = [];
    Source viewing = Source.All;
    /// <summary>The list the loaded song was picked from. Next and previous follow it while you browse elsewhere.</summary>
    Source playingFrom = Source.All;
    bool filling;

    SongEntry? pressed;
    Point pressedAt;
    ListBoxItem? hinted;

    SongEntry EntryFor(string path) => entries.TryGetValue(path, out var e) ? e
        : entries[path] = new(path, settings.Favorites.Contains(path));

    List<SongEntry> SongsOf(Source source) => source.Playlist is { } list
        ? [.. list.Songs.Where(File.Exists).Select(EntryFor)]
        : [.. songs.Where(s => !source.Favorites || s.Favorite)];

    void ShowSources()
    {
        List<SourceRow> rows =
        [
            new(Source.All, "All songs", "\uE8D6", songs.Count),
            new(new(Favorites: true), "Favourites", "\uE734", songs.Count(s => s.Favorite)),
            .. settings.Playlists.Select(p => new SourceRow(new(p), p.Name, "\uE90B", SongsOf(new(p)).Count)),
        ];
        SongCount.Text = songs.Count == 1 ? "1 song" : $"{songs.Count} songs";
        filling = true;
        Sources.ItemsSource = rows;
        Sources.SelectedItem = rows.Find(r => r.Source == viewing) ?? rows[0];
        filling = false;
    }

    void ShowList()
    {
        string search = Search.Text.Trim();
        shown = [.. SongsOf(viewing).Where(s => Library.MatchesSearch(s, search))];
        filling = true;
        Songs.ItemsSource = shown;
        Songs.SelectedItem = current is not null && shown.Contains(current) ? current : null;
        filling = false;
        EmptyList.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyList.Text = search.Length > 0 ? "No songs match your search."
            : viewing.Playlist is not null ? "This playlist is empty. Go to All songs and drag songs onto it."
            : viewing.Favorites ? "No favourites yet. Star a song to keep it here."
            : "No songs here yet. Drop in .txt or .mid files, or paste a sheet.";
    }

    void View(Source source)
    {
        viewing = source;
        ShowSources();
        ShowList();
    }

    void SourceSelected(object s, SelectionChangedEventArgs e)
    {
        if (filling || Sources.SelectedItem is not SourceRow row) return;
        viewing = row.Source;
        ShowList();
    }

    void SongSelected(object s, SelectionChangedEventArgs e)
    {
        if (filling || Songs.SelectedItem is not SongEntry entry || entry == current) return;
        playingFrom = viewing;
        LoadSong(entry);
    }

    void PlaylistsChanged(string? saved = null)
    {
        message = saved;
        Library.Mark(settings);
        Try(settings.Save, "Couldn't save your playlists");
        ShowSources();
        ShowList();
    }

    // ---- editing playlists ----
    void NewPlaylist(object s, RoutedEventArgs e) { if (CreatePlaylist() is { } p) { viewing = new(p); PlaylistsChanged(); } }

    Playlist? CreatePlaylist()
    {
        if (AskName("New playlist", "Create", "", null) is not { } name) return null;
        var list = new Playlist { Name = name };
        settings.Playlists.Add(list);
        return list;
    }

    string? AskName(string title, string button, string value, Playlist? renaming)
    {
        var prompt = new NamePrompt(title, button, value, n => settings.Playlists.Any(p => p != renaming && p.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)))
            { Owner = this, Topmost = Topmost };
        StyleTitleBar(prompt);
        return prompt.ShowDialog() == true ? prompt.Value : null;
    }

    void DeletePlaylist(Playlist list)
    {
        if (MessageBox.Show(this, $"Delete the playlist \"{list.Name}\"? Its songs stay in your library.", "Delete playlist",
                MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        settings.Playlists.Remove(list);
        if (viewing.Playlist == list) viewing = Source.All;
        if (playingFrom.Playlist == list) playingFrom = Source.All;
        PlaylistsChanged();
    }

    void AddTo(Source source, SongEntry entry)
    {
        if (source.Playlist is { } list)
            PlaylistsChanged(list.Add(entry.Path) ? $"Added {entry.Name} to {list.Name}" : $"{entry.Name} is already in {list.Name}");
        else if (source.Favorites) SetFavorite(entry, true);
    }

    void SetFavorite(SongEntry entry, bool on)
    {
        entry.Favorite = on;
        if (on) settings.Favorites.Add(entry.Path); else settings.Favorites.Remove(entry.Path);
        FavButton.Content = current?.Favorite == true ? "\uE735" : "\uE734";
        PlaylistsChanged();
    }

    // ---- menus ----
    static object? RowUnder(object source) => (source as FrameworkElement)?.DataContext;

    static MenuItem Item(string text, Action run)
    {
        var item = new MenuItem { Header = text };
        AutomationProperties.SetName(item, text);
        item.Click += (_, _) => run();
        return item;
    }

    // Right-clicking opens the menu without also loading the song.
    void SongRightDown(object s, MouseButtonEventArgs e) { if (RowUnder(e.OriginalSource) is SongEntry) e.Handled = true; }

    void SongMenu(object s, ContextMenuEventArgs e)
    {
        if (RowUnder(e.OriginalSource) is not SongEntry entry) { e.Handled = true; return; }
        var add = new MenuItem { Header = "Add to playlist" };
        foreach (var p in settings.Playlists) add.Items.Add(Item(p.Name.Replace("_", "__"), () => AddTo(new(p), entry)));
        add.Items.Add(Item("New playlist...", () => { if (CreatePlaylist() is { } p) AddTo(new(p), entry); }));

        var menu = Songs.ContextMenu!.Items;
        menu.Clear();
        menu.Add(add);
        menu.Add(Item(entry.Favorite ? "Remove from favourites" : "Add to favourites", () => SetFavorite(entry, !entry.Favorite)));
        menu.Add(Item("Rename...", () => RenameSong(entry)));
        menu.Add(Item("Show in folder", () => Library.ShowInFolder(entry.Path)));
        menu.Add(Item("Delete...", () => DeleteSong(entry)));
        if (viewing.Playlist is not { } list) return;
        int at = shown.IndexOf(entry);
        if (at > 0) menu.Add(Item("Move up", () => { list.Move(entry.Path, shown[at - 1].Path, false); PlaylistsChanged(); }));
        if (at < shown.Count - 1) menu.Add(Item("Move down", () => { list.Move(entry.Path, shown[at + 1].Path, true); PlaylistsChanged(); }));
        menu.Add(Item("Remove from this playlist", () => { list.Remove(entry.Path); PlaylistsChanged(); }));
    }

    void RenameSong(SongEntry entry)
    {
        string ext = Path.GetExtension(entry.Path);
        string oldName = Path.GetFileNameWithoutExtension(entry.Path);
        var prompt = new NamePrompt("Rename song", "Rename", oldName, n =>
            n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || (!n.Equals(oldName, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(Path.GetDirectoryName(entry.Path)!, n + ext))))
            { Owner = this, Topmost = Topmost };
        StyleTitleBar(prompt);
        if (prompt.ShowDialog() != true) return;
        string newPath = Path.Combine(Path.GetDirectoryName(entry.Path)!, prompt.Value + ext);
        bool wasCurrent = current == entry;
        if (wasCurrent) { CommitFocusedField(); SaveSpeed(); }
        try { File.Move(entry.Path, newPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { message = "Couldn't rename: " + e.Message; return; }
        if (wasCurrent) current = null; // Nothing should be saved under the old name any more.

        settings.Renamed(entry.Path, newPath);
        entries.Remove(entry.Path);
        PlaylistsChanged();
        RefreshSongs();
        if (wasCurrent) LoadSong(EntryFor(newPath));
        ShowList();
    }

    void DeleteSong(SongEntry entry)
    {
        if (MessageBox.Show(this, $"Move \"{entry.Name}\" to the Recycle Bin?", "Delete song",
                MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        bool wasCurrent = current == entry;
        if (wasCurrent) LoadSong(null);
        try { Library.DeleteToRecycleBin(entry.Path); }
        // Where there is no Recycle Bin, Windows asks again, and they may have changed their mind.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (wasCurrent) LoadSong(entry);
            message = "Couldn't delete: " + e.Message;
            return;
        }
        settings.Favorites.Remove(entry.Path);
        foreach (var pl in settings.Playlists) pl.Remove(entry.Path);
        settings.Midi.Remove(entry.Path);
        entries.Remove(entry.Path);
        PlaylistsChanged($"Moved {entry.Name} to the Recycle Bin");
        RefreshSongs();
    }

    void SourceMenu(object s, ContextMenuEventArgs e)
    {
        if (RowUnder(e.OriginalSource) is not SourceRow { Source.Playlist: { } list }) { e.Handled = true; return; }
        var menu = Sources.ContextMenu!.Items;
        menu.Clear();
        menu.Add(Item("Rename", () => { if (AskName("Rename playlist", "Rename", list.Name, list) is { } name) { list.Name = name; PlaylistsChanged(); } }));
        menu.Add(Item("Delete playlist", () => DeletePlaylist(list)));
    }

    // ---- dragging ----
    // A song loads on release, not on press, so dragging one does not interrupt what is playing.
    void SongDown(object s, MouseButtonEventArgs e)
    {
        pressed = RowUnder(e.OriginalSource) as SongEntry;
        if (pressed is null) return;
        pressedAt = e.GetPosition(Songs);
        e.Handled = true;
        if (e.ClickCount == 2 && player.State == PlayState.Stopped) Play();
    }

    void SongUp(object s, MouseButtonEventArgs e)
    {
        if (pressed is not null && RowUnder(e.OriginalSource) == pressed)
        {
            Songs.SelectedItem = pressed;
            (Songs.ItemContainerGenerator.ContainerFromItem(pressed) as UIElement)?.Focus();
        }
        pressed = null;
    }

    void SongMove(object s, MouseEventArgs e)
    {
        if (pressed is null || e.LeftButton != MouseButtonState.Pressed) return;
        var moved = e.GetPosition(Songs) - pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var entry = pressed;
        pressed = null;
        DragDrop.DoDragDrop(Songs, new DataObject(SongFormat, entry), DragDropEffects.Copy | DragDropEffects.Move);
        Hint(null, null);
    }

    void Hint(ListBoxItem? row, string? where)
    {
        if (hinted != row && hinted is not null) hinted.Tag = null;
        hinted = row;
        if (row is not null) row.Tag = where;
    }

    void ClearHint(object s, DragEventArgs e) => Hint(null, null);

    static ListBoxItem? Container(ListBox list, object? row) =>
        row is null ? null : list.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;

    void SourceDragOver(object s, DragEventArgs e)
    {
        var row = RowUnder(e.OriginalSource) as SourceRow;
        bool ok = row is not null && (e.Data.GetDataPresent(SongFormat) ? row.Source != Source.All
            : e.Data.GetDataPresent(DataFormats.FileDrop) && row.Source.Playlist is not null);
        Hint(ok ? Container(Sources, row) : null, "on");
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void SourceDrop(object s, DragEventArgs e)
    {
        Hint(null, null);
        e.Handled = true;
        if (RowUnder(e.OriginalSource) is not SourceRow row) return;
        if (e.Data.GetData(SongFormat) is SongEntry entry) AddTo(row.Source, entry);
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files && row.Source.Playlist is not null) { View(row.Source); Import(files); }
    }

    static bool LowerHalf(ListBoxItem? row, DragEventArgs e) => row is not null && e.GetPosition(row).Y > row.ActualHeight / 2;

    void SongsDragOver(object s, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(SongFormat)) return; // Files are handled by the window.
        e.Handled = true;
        e.Effects = viewing.Playlist is null ? DragDropEffects.None : DragDropEffects.Move;
        var row = viewing.Playlist is null ? null : Container(Songs, RowUnder(e.OriginalSource) as SongEntry);
        Hint(row, LowerHalf(row, e) ? "below" : "above");
    }

    void SongsDrop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(SongFormat) is not SongEntry entry) return;
        e.Handled = true;
        Hint(null, null);
        if (viewing.Playlist is not { } list) return;
        var beside = RowUnder(e.OriginalSource) as SongEntry;
        list.Move(entry.Path, beside?.Path, LowerHalf(Container(Songs, beside), e));
        PlaylistsChanged();
    }

    // ---- finding songs ----
    void FindSongs(object s, RoutedEventArgs e)
    {
        CommitFocusedField();
        var finder = new SongFinder { Owner = this, Topmost = Topmost };
        StyleTitleBar(finder);
        if (finder.ShowDialog() != true) return;
        string url = "https://www.google.com/search?q=" + Uri.EscapeDataString(finder.Song + " virtual piano sheet");
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { message = "Couldn't open your browser."; return; }
        EditFile(null, finder.Song);
    }
}
