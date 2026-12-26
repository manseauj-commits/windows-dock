using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindowsDock.Interop;

namespace WindowsDock;

public sealed class PinnedApp
{
    /// <summary>Label shown above the icon.</summary>
    public string Name { get; set; } = "";

    /// <summary>What gets launched: an .exe, a .lnk, a folder, a document or a URI.</summary>
    public string Path { get; set; } = "";

    /// <summary>Executable used to detect running windows (resolved from .lnk files). Optional.</summary>
    public string? Exe { get; set; }

    /// <summary>What to open right now: Path, or the program itself if a pinned shortcut was deleted.</summary>
    [JsonIgnore]
    public string LaunchTarget =>
        System.IO.Path.IsPathFullyQualified(Path) && !System.IO.Path.Exists(Path) && File.Exists(Exe) ? Exe! : Path;

    private static string ShortcutDirectory => System.IO.Path.Combine(DockConfig.Directory, "Shortcuts");

    /// <summary>Keep our own copy of a dropped shortcut, so deleting the original doesn't break the pin.</summary>
    private static string KeepShortcut(string lnk)
    {
        try
        {
            System.IO.Directory.CreateDirectory(ShortcutDirectory);
            string name = System.IO.Path.GetFileNameWithoutExtension(lnk);
            string copy = System.IO.Path.Combine(ShortcutDirectory, name + ".lnk");
            for (int i = 2; File.Exists(copy); i++)
                copy = System.IO.Path.Combine(ShortcutDirectory, $"{name} ({i}).lnk");
            File.Copy(lnk, copy);
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return lnk; // still usable for as long as the original exists
        }
    }

    /// <summary>Delete the private shortcut copy of an unpinned app, never the user's own files.</summary>
    public void DeleteKeptShortcut()
    {
        if (!string.Equals(System.IO.Path.GetDirectoryName(Path), ShortcutDirectory, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* harmless leftover */ }
    }

    public static PinnedApp FromFile(string file)
    {
        string ext = System.IO.Path.GetExtension(file);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = ShellLink.TryGetTarget(file);
            return new PinnedApp
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(file),
                Path = KeepShortcut(file),
                Exe = target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null,
            };
        }
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return new PinnedApp { Name = DescribeExe(file), Path = file };

        var name = System.IO.Path.GetFileName(file.TrimEnd('\\'));
        return new PinnedApp { Name = string.IsNullOrEmpty(name) ? file : name, Path = file };
    }

    public static string DescribeExe(string exe)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        catch { /* unreadable version info */ }
        return System.IO.Path.GetFileNameWithoutExtension(exe);
    }
}

public enum DockEdge { Bottom, Left, Right, Top }

public sealed class DockConfig
{
    /// <summary>Device name of the display (e.g. \\.\DISPLAY2); null means the main display.</summary>
    public string? Display { get; set; }
    public DockEdge Position { get; set; } = DockEdge.Bottom;
    public bool AutoHide { get; set; }
    public double IconSize { get; set; } = 52;
    public bool MagnificationEnabled { get; set; } = true;
    public double Magnification { get; set; } = 1.9;

    [JsonIgnore] public double EffectiveMagnification => MagnificationEnabled ? Magnification : 1;
    [JsonIgnore] public bool IsHorizontal => Position is DockEdge.Bottom or DockEdge.Top;

    public bool ShowRunningApps { get; set; } = true;
    public bool ShowRecycleBin { get; set; } = true;
    public List<PinnedApp> Pinned { get; set; } = new();

    public static string Directory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsDock");

    public static string FilePath => System.IO.Path.Combine(Directory, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static DockConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var config = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(FilePath), JsonOptions);
                if (config is not null)
                {
                    config.IconSize = Math.Clamp(config.IconSize, 24, 128);
                    config.Magnification = Math.Clamp(config.Magnification, 1, 3);
                    return config;
                }
            }
        }
        catch { /* corrupt file: fall back to defaults without overwriting it */ return CreateDefault(); }

        var defaults = CreateDefault();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    private static DockConfig CreateDefault()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sys = Environment.SystemDirectory;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        var candidates = new (string Name, string Path)[]
        {
            ("File Explorer", System.IO.Path.Combine(win, "explorer.exe")),
            ("Microsoft Edge", System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe")),
            ("Google Chrome", System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe")),
            ("Notepad", System.IO.Path.Combine(sys, "notepad.exe")),
            ("Task Manager", System.IO.Path.Combine(sys, "Taskmgr.exe")),
        };

        var config = new DockConfig();
        foreach (var (name, path) in candidates)
            if (File.Exists(path)) config.Pinned.Add(new PinnedApp { Name = name, Path = path });
        return config;
    }
}
