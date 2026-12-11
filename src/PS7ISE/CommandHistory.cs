using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PS7ISE;

/// <summary>
/// Command box history kept between sessions, in history.jsonl next to settings.json (one JSON string per line).
/// Commands that look like they contain a password, or that start with a space, are never written.
/// </summary>
public static partial class CommandHistory
{
    private const int Keep = 1000;
    private const int MaxLength = 10_000;

    private static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "history.jsonl");

    // Deliberately broad: forgetting a harmless command costs little, saving a password costs a lot.
    [GeneratedRegex("""
        pass(word|wd|phrase|code)|passwd|secret|token|credential|securestring|asplaintext|bearer|authorization|sshpass
        |(api|access|private|account|shared|subscription|storage)[-_ ]?key
        |\$\w*(pass|pw|cred)
        |(?<!\w)(--?|/|\$)(pw|pwd|pass(?!thru)|cred)                 # -pw as used by pscp and plink, $cred, /pass:...
        |\b(pw|pwd|pass|key|sig)\s*[=:]                      # pwd=..., connection strings, signed links
        |://[^/\s@]*:[^/\s@]*@                               # https://user:password@host
        |\s(-u|--user|/u|/user|-proxy-user)[\s=:]*\S+:\S     # curl -u user:password
        |/user:|\bnet1?\s+user?\b|\bcmdkey\b
        |\b(mysql\w*|maria\w*|sqlcmd|osql|bcp|psexec\w*|7za?|rar|winscp|docker|az|htpasswd)(\.\w+)?['"]?\s.*[-/]p  # -p<password>
        |\b(gh[pousr]_|github_pat_|xox[abp]-|AKIA|eyJ)\w{8}  # well-known access key formats
        |-----BEGIN
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex SensitivePattern();

    public static bool LooksSensitive(string command) => SensitivePattern().IsMatch(command);

    public static List<string> Load()
    {
        var items = new List<string>();
        try
        {
            if (!File.Exists(FilePath)) return items;
            var lines = File.ReadAllLines(FilePath);
            foreach (var line in lines)
            {
                try { if (JsonSerializer.Deserialize<string>(line) is { Length: > 0 } s) items.Add(s); }
                catch (JsonException) { }
            }
            if (items.Count > Keep) items.RemoveRange(0, items.Count - Keep);
            if (lines.Length > Keep * 2)
                File.WriteAllLines(FilePath, items.Select(s => JsonSerializer.Serialize(s)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return items;
    }

    public static void Add(string command)
    {
        if (command.Length > MaxLength || char.IsWhiteSpace(command[0]) || LooksSensitive(command)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, JsonSerializer.Serialize(command) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Returns false if the file couldn't be deleted.</summary>
    public static bool Clear()
    {
        try { File.Delete(FilePath); return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
