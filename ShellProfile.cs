using System.IO;
using Microsoft.Win32;

namespace KinakoShell;

internal sealed record ShellProfile(string Id, string Name, string Exe, string Arguments,
    string? Source = null, string? WorkingDirectory = null)
{
    public static string? Resolve(string input, string? path, Func<string,bool> exists)
    {
        var value = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if (!value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            value.Contains('"') || value.Any(char.IsControl)) return null;
        if (Path.IsPathFullyQualified(value)) return exists(value) ? Path.GetFullPath(value) : null;
        if (value.IndexOfAny(['/', '\\', ':', '%']) >= 0 || value.Length <= 4) return null;
        foreach (var entry in (path ?? "").Split(';'))
        {
            var root = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(root) || root.Contains('"') || root.Any(char.IsControl)) continue;
            var candidate = Path.Combine(root, value);
            if (exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    public static string? Resolve(string input) =>
        Resolve(input, Environment.GetEnvironmentVariable("PATH"), File.Exists);

    public static string? DirectoryFor(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var folder = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) return null;
        return Path.GetFullPath(folder);
    }

    public ShellProfile? ResolveLaunch()
    {
        var exe = Resolve(Source ?? Exe);
        var folder = DirectoryFor(WorkingDirectory);
        if (exe == null || (!string.IsNullOrWhiteSpace(WorkingDirectory) && folder == null)) return null;
        return this with { Exe = exe, WorkingDirectory = folder };
    }

    public bool ValidManual() =>
        Id != null && Id.StartsWith("manual:", StringComparison.Ordinal) && Guid.TryParseExact(Id[7..], "N", out _) &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 64 && !Name.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Exe) && Path.IsPathFullyQualified(Exe) &&
        !Exe.Contains('"') && !Exe.Any(char.IsControl) && Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        Arguments != null && Arguments.Length <= 4096 && !Arguments.Any(char.IsControl) && Command.Length < 32767;

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => Id.StartsWith("manual:", StringComparison.Ordinal) ? Ui.Get("Custom") + Name : Name;

    [System.Text.Json.Serialization.JsonIgnore]
    public string Command => $"\"{Exe}\" {Arguments}";

    internal static List<ShellProfile> Discover(string system, string programs, string userPrograms,
        IEnumerable<string> distributions, Func<string,bool> exists, string? aliases = null, string? path = null)
    {
        var result = new List<ShellProfile>();
        void Add(string id, string name, string path, string args)
        {
            if (Path.IsPathFullyQualified(path) && exists(path))
                result.Add(new(id, name, path, args));
        }
        Add("cmd", Ui.Get("CommandPrompt"), Path.Combine(system,"cmd.exe"), "/d");
        Add("powershell", "Windows PowerShell 5.1",
            Path.Combine(system,"WindowsPowerShell","v1.0","powershell.exe"), "-NoLogo");
        Add("pwsh", "PowerShell 7", Path.Combine(programs,"PowerShell","7","pwsh.exe"), "-NoLogo");
        if (!result.Any(p => p.Id == "pwsh") && aliases != null)
            Add("pwsh", "PowerShell 7 (Store)", Path.Combine(aliases, "pwsh.exe"), "-NoLogo");
        if (!result.Any(p => p.Id == "pwsh") && Resolve("pwsh.exe", path, exists) is string pwsh)
            result.Add(new("pwsh", "PowerShell 7 (PATH)", pwsh, "-NoLogo", "pwsh.exe"));
        foreach (var root in new[] { programs, userPrograms })
        {
            Add("git", "Git Bash", Path.Combine(root,"Git","bin","bash.exe"), "--login -i");
            if (result.Any(p => p.Id == "git")) break;
        }
        foreach (string name in distributions.Distinct(StringComparer.OrdinalIgnoreCase).Order())
        {
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-') || name.Length > 256 ||
                name.Any(c => char.IsControl(c) || c is '"' or '\\' ||
                    char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) continue;
            Add("wsl:" + name, "WSL • " + name, Path.Combine(system,"wsl.exe"), $"-d \"{name}\"");
        }
        return result;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static List<ShellProfile> Installed()
    {
        var names = new List<string>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            foreach (var key in root?.GetSubKeyNames() ?? [])
            {
                using var distro = root!.OpenSubKey(key);
                if (distro?.GetValue("DistributionName") is string name) names.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return Discover(Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs"), names, File.Exists,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps"),
            Environment.GetEnvironmentVariable("PATH"));
    }

    public static ShellProfile? Preferred(List<ShellProfile> profiles, string id) =>
        profiles.Find(p => p.Id == id) ?? profiles.Find(p => p.Id == "cmd") ?? profiles.FirstOrDefault();
}
