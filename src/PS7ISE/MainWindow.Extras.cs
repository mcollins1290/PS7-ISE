using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace PS7ISE;

// Commenting lines, recent files, command history and finished notifications.
public partial class MainWindow
{
    // ------------------------------------------------------------------ comment / uncomment

    // #region and #requires mean something to PowerShell, so they count as code.
    private static readonly Regex CommentStart = new(@"^\s*#(?!region\b|endregion\b|requires\b)", RegexOptions.IgnoreCase);

    /// <summary>Comments out the selected lines (or the current one), or uncomments them if they all are already.</summary>
    private void ToggleComment()
    {
        if (CurrentTab?.Editor is not { } editor) return;
        var doc = editor.Document;
        int selStart = editor.SelectionStart, selLength = editor.SelectionLength;
        int first = doc.GetLineByOffset(selStart).LineNumber;
        var lastLine = doc.GetLineByOffset(selStart + selLength);
        // A selection that ends at the very start of a line doesn't include that line.
        int last = selLength > 0 && lastLine.Offset == selStart + selLength && lastLine.LineNumber > first
            ? lastLine.LineNumber - 1 : lastLine.LineNumber;

        var lines = Enumerable.Range(first, last - first + 1)
            .Select(n => (Number: n, Text: doc.GetText(doc.GetLineByNumber(n))))
            .Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
        if (lines.Count == 0) return;

        static int Indent(string s) => s.Length - s.TrimStart().Length;
        bool uncomment = lines.All(l => CommentStart.IsMatch(l.Text));
        int column = lines.Min(l => Indent(l.Text));
        using (doc.RunUpdate()) // one undo step
        {
            foreach (var (number, text) in lines)
            {
                int at = doc.GetLineByNumber(number).Offset;
                if (!uncomment) doc.Insert(at + column, "# ");
                else
                {
                    int hash = Indent(text);
                    doc.Remove(at + hash, hash + 1 < text.Length && text[hash + 1] == ' ' ? 2 : 1);
                }
            }
        }
        if (selLength > 0) // keep the lines selected, so pressing it again undoes it
        {
            int start = doc.GetLineByNumber(first).Offset;
            editor.Select(start, doc.GetLineByNumber(last).EndOffset - start);
        }
    }

    private void ToggleComment_Click(object sender, RoutedEventArgs e) => ToggleComment();

    // ------------------------------------------------------------------ find and replace

    private void Find_Click(object sender, RoutedEventArgs e) => FindReplace.Open(replace: false);
    private void Replace_Click(object sender, RoutedEventArgs e) => FindReplace.Open(replace: true);

    private void FindAgain(bool forward)
    {
        if (FindReplace.IsOpen) FindReplace.Go(forward);
        else FindReplace.Open(replace: false);
    }

    // ------------------------------------------------------------------ recent files

    private const int MaxRecentFiles = 10;

    /// <summary>Changes the list, starting from the saved one since other windows add to it too.</summary>
    private void ChangeRecentFiles(Action<List<string>> change)
    {
        _settings.RecentFiles = Settings.Load().RecentFiles;
        change(_settings.RecentFiles);
        _settings.Save();
    }

    private void AddRecentFile(string path) => ChangeRecentFiles(list =>
    {
        list.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > MaxRecentFiles) list.RemoveRange(MaxRecentFiles, list.Count - MaxRecentFiles);
    });

    private void RecentFiles_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != RecentFilesMenu) return;
        RecentFilesMenu.Items.Clear();
        var files = Settings.Load().RecentFiles;
        if (files.Count == 0)
        {
            RecentFilesMenu.Items.Add(new MenuItem { Header = "(none yet)", IsEnabled = false });
            return;
        }
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            // Underscores mark shortcut letters in menus unless doubled.
            var number = i < 9 ? $"_{i + 1}" : "1_0";
            var item = new MenuItem { Header = $"{number}  {ShortPath(file).Replace("_", "__")}", ToolTip = file };
            item.Click += (_, _) => OpenRecentFile(file);
            RecentFilesMenu.Items.Add(item);
        }
        RecentFilesMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "_Clear List" };
        clear.Click += (_, _) => ChangeRecentFiles(list => list.Clear());
        RecentFilesMenu.Items.Add(clear);
    }

    /// <summary>Shortens a long path in the middle: the drive and the file name matter most.</summary>
    private static string ShortPath(string path)
    {
        const int max = 70;
        if (path.Length <= max) return path;
        var name = Path.GetFileName(path);
        int tail = Math.Max(name.Length + 1, max - 18);
        return tail >= path.Length - 15 ? path : path[..15] + "..." + path[^tail..];
    }

    private void OpenRecentFile(string file)
    {
        if (!File.Exists(file))
        {
            if (MessageBox.Show(this, $"{file} can't be found. Remove it from the list?", "Recent Files",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                ChangeRecentFiles(list => list.Remove(file));
            return;
        }
        OpenFile(file);
        FocusEditor();
    }

    // ------------------------------------------------------------------ command history

    private void RememberCommand(string text)
    {
        if (_history.Count > 0 && _history[^1] == text) return;
        _history.Add(text);
        if (_settings.RememberHistory) CommandHistory.Add(text);
    }

    private void RememberHistory_Click(object sender, RoutedEventArgs e)
    {
        _settings.RememberHistory = RememberHistoryItem.IsChecked;
        _settings.Save();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Forget all the commands you've typed? This can't be undone.", "Clear Command History",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _history.Clear();
        _historyIndex = 0;
        if (!CommandHistory.Clear())
            MessageBox.Show(this, "The saved history file is in use and couldn't be deleted. Try again in a moment.",
                "Clear Command History", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ------------------------------------------------------------------ finished notification

    private static readonly TimeSpan LongRun = TimeSpan.FromSeconds(10);
    private Notifier? _notifier;
    private string _runLabel = "";

    /// <summary>What to call the run in a notification, which can show on the lock screen: never a password.</summary>
    private static string RunLabelFor(string echo)
    {
        if (CommandHistory.LooksSensitive(echo)) return "Your command";
        var line = echo.Trim().Split('\n')[0].Trim();
        if (Path.IsPathFullyQualified(line) && File.Exists(line)) return Path.GetFileName(line);
        return line.Length <= 60 ? line : line[..57] + "...";
    }

    /// <summary>Called when a run ends.</summary>
    private void NotifyIfAway()
    {
        if (_runStart is not { } start) return;
        var took = DateTime.UtcNow - start;
        if (!_settings.NotifyWhenFinished || took < LongRun || !Notifier.UserIsElsewhere) return;
        var time = took.TotalHours >= 1 ? $"{(int)took.TotalHours}h {took.Minutes}m"
            : took.TotalMinutes >= 1 ? $"{took.Minutes}m {took.Seconds}s" : $"{took.Seconds} seconds";
        (_notifier ??= new Notifier(this)).Show("Finished", $"{_runLabel}\nTook {time}");
    }

    private void Notify_Click(object sender, RoutedEventArgs e)
    {
        _settings.NotifyWhenFinished = NotifyItem.IsChecked;
        _settings.Save();
    }
}
