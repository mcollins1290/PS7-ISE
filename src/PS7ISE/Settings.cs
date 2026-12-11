using System.IO;
using System.Text.Json;

namespace PS7ISE;

/// <summary>User settings, stored in settings.json (see <see cref="FilePath"/>).</summary>
public sealed class Settings
{
    public double FontSize { get; set; } = 14;
    public List<string> OpenFiles { get; set; } = new();
    /// <summary>Most recent first.</summary>
    public List<string> RecentFiles { get; set; } = new();
    /// <summary>Keep the command box's history between sessions.</summary>
    public bool RememberHistory { get; set; } = true;
    /// <summary>Show a Windows notification when a long script ends while another window is in front.</summary>
    public bool NotifyWhenFinished { get; set; } = true;
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 820;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Maximized { get; set; }
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public AppTheme Theme { get; set; } = AppTheme.Light;
    /// <summary>The version that last ran, used to show "Updated to vX" once after an update.</summary>
    public string? LastRunVersion { get; set; }
    /// <summary>Optional full path to a specific pwsh.exe. Leave empty to use the newest installed version.</summary>
    public string? PwshPath { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Portable: next to the exe. Installed: %APPDATA%\PS7ISE.</summary>
    public static string FilePath => AppInfo.IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS7ISE", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { }
    }
}
