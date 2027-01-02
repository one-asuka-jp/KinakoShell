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
    // Shared indices for the roster (dark) and transcript (light). Legacy preferences
    // are mapped by hue, without rewriting the user's saved settings on startup.
    static readonly string[] Legacy = ["#83D8FF","#FFB580","#B5EA85","#D7ABFF","#FF9CC9","#81E5DA","#ABBFFF","#FFE186"];
    static readonly string[] Hex = ["#60B9FF","#FF9958","#68DF87","#D998FF","#FF7896","#43E1E3","#BBC3CE","#FBE154"];
    static readonly string[] LightHex = ["#0059BD","#AC4300","#00643B","#80008C","#B5003C","#007482","#303439","#806200"];
    static SolidColorBrush Swatch(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
    static readonly SolidColorBrush[] Palette = Hex.Select(Swatch).ToArray();
    static readonly SolidColorBrush[] Paper = LightHex.Select(Swatch).ToArray();

    // Squared distance in OKLab. Prefer the least similar unused color across both backgrounds.
    static (double L,double A,double B) Lab(Color c)
    {
        double r = c.ScR, g = c.ScG, b = c.ScB;
        double l = Math.Cbrt(.41222*r+.53633*g+.05145*b);
        double m = Math.Cbrt(.2119*r+.6807*g+.1074*b);
        double s = Math.Cbrt(.0883*r+.2817*g+.63*b);
        return (.21045*l+.79362*m-.00407*s,1.978*l-2.429*m+.451*s,.026*l+.783*m-.809*s);
    }

    static double Distance(SolidColorBrush[] palette,int i,int j)
    {
        var x = Lab(palette[i].Color);
        var y = Lab(palette[j].Color);
        return Math.Pow(x.L-y.L,2)+Math.Pow(x.A-y.A,2)+Math.Pow(x.B-y.B,2);
    }

    int Pick()
    {
        if (assigned.Count == 0) return 0;
        var counts = assigned.Values.GroupBy(i => i).ToDictionary(g => g.Key,g => g.Count());
        return Enumerable.Range(0,Palette.Length).OrderBy(i => counts.GetValueOrDefault(i))
            .ThenByDescending(i => counts.Keys.Min(j => Math.Min(Distance(Paper,i,j),Distance(Palette,i,j)))).First();
    }

    public Brush OnWhite(string key) => Paper[Index(key)];
    public Brush Get(string key) => Palette[Index(key)];

    readonly Dictionary<string,int> assigned = new();
    public int Version { get; private set; }
    int Index(string key)
    {
        if (assigned.TryGetValue(key,out var index)) return index;
        if (key != "HOST") Get("HOST");
        index = -1;
        if (key == "HOST" || (key.Length == 64 && key.All(Uri.IsHexDigit)))
        {
            try
            {
                using var prefs = Registry.CurrentUser.OpenSubKey(Path);
                var saved = prefs?.GetValue(key) as string;
                index = Array.IndexOf(Hex,saved);
                if (index < 0) index = Array.IndexOf(Legacy,saved);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) {}
        }
        if (index < 0 || assigned.ContainsValue(index)) index = Pick();
        assigned[key] = index;
        return index;
    }

    bool Available(string key,int choice)
    {
        int current = Index(key);
        return choice == current || !assigned.ContainsValue(choice) ||
            (assigned.Values.Count(i => i == current) > 1 && assigned.Values.Distinct().Count() == Palette.Length);
    }

    public MenuItem Menu(string label, Func<(string Key,bool Save)?> target)
    {
        var menu = new MenuItem { Header = label };
        for (int i=0;i<Palette.Length;i++)
        {
            int choice = i;
            var item = new MenuItem { Header = $"{i+1}  {Hex[i]}",
                Icon = new Rectangle { Width = 15, Height = 15, RadiusX = 3, RadiusY = 3, Fill = Palette[i] } };
            menu.SubmenuOpened += (_,_) =>
            {
                var entry = target();
                item.IsEnabled = entry.HasValue && Available(entry.Value.Key,choice);
            };
            item.Click += (_,_) =>
            {
                if (target() is not { } entry || !Available(entry.Key,choice)) return;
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
