using System.Windows;

namespace Pianofy;

public partial class NamePrompt : Window
{
    readonly Func<string, bool> taken;
    public string Value => NameBox.Text.Trim();

    public NamePrompt(string title, string button, string value, Func<string, bool> taken)
    {
        InitializeComponent();
        this.taken = taken;
        Title = title;
        OkButton.Content = button;
        NameBox.Text = value;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    void Accept(object s, RoutedEventArgs e)
    {
        if (Value.Length == 0) Info.Text = "Type a name first.";
        else if (taken(Value)) Info.Text = "You already have a playlist with this name.";
        else DialogResult = true;
    }
}
