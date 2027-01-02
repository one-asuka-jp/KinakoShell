using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace KinakoShell;

// One palette per share. Persist only explicit choices for HOST and registered peers.
internal sealed class ChatColors
{
    const string Path = @"Software\KinakoShell\ChatColors";
    static readonly string[] Hex = ["#83D8FF","#D7ABFF","#FFB580","#B5EA85","#FF9CC9","#81E5DA","#FFE186","#ABBFFF"];
    static readonly Brush[] Palette = Hex.Select(value =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();
    // Preserve saved colors on dark controls, deepen the same hues on white paper.
    static readonly Brush[] Paper = Palette.Cast<SolidColorBrush>().Select(b =>
    {
        var c = b.Color;
        var brush = new SolidColorBrush(Color.FromRgb((byte)(c.R * 0.52), (byte)(c.G * 0.52), (byte)(c.B * 0.52)));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();

    public Brush OnWhite(string key) => Paper[Array.IndexOf(Palette,Get(key))];

    readonly Dictionary<string,int> assigned = new();
    public int Version { get; private set; }
    public Brush Get(string key)
    {
        if (assigned.TryGetValue(key,out var index)) return Palette[index];
        if (key != "HOST") Get("HOST");
        index = -1;
        if (key == "HOST" || (key.Length == 64 && key.All(Uri.IsHexDigit)))
        {
            try
            {
                using var prefs = Registry.CurrentUser.OpenSubKey(Path);
                index = Array.IndexOf(Hex,prefs?.GetValue(key) as string);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) {}
        }
        if (index < 0)
            index = Enumerable.Range(0,Palette.Length).MinBy(i => assigned.Values.Count(x => x == i));
        assigned[key] = index;
        return Palette[index];
    }

    public MenuItem Menu(string label, Func<(string Key,bool Save)?> target)
    {
        var menu = new MenuItem { Header = label };
        for (int i=0;i<Palette.Length;i++)
        {
            int choice = i;
            var item = new MenuItem { Header = $"{i+1}  {Hex[i]}",
                Icon = new Rectangle { Width = 15, Height = 15, RadiusX = 3, RadiusY = 3, Fill = Palette[i] } };
            item.Click += (_,_) =>
            {
                if (target() is not { } entry) return;
                assigned[entry.Key] = choice;
                Version++;
                if (!entry.Save || (entry.Key != "HOST" && (entry.Key.Length != 64 || !entry.Key.All(Uri.IsHexDigit)))) return;
                try
                {
                    using var prefs = Registry.CurrentUser.CreateSubKey(Path);
                    prefs.SetValue(entry.Key,Hex[choice]);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
                {
                    MessageBox.Show(Ui.Get("ChatColorSaveFailed"));
                }
            };
            menu.Items.Add(item);
        }
        return menu;
    }
}
