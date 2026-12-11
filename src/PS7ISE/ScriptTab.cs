using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;

namespace PS7ISE;

/// <summary>One open script: a tab with its own editor.</summary>
public sealed class ScriptTab
{
    private static int _untitledCounter;
    private readonly TextBlock _headerText = new() { VerticalAlignment = VerticalAlignment.Center };

    public TabItem TabItem { get; }
    public TextEditor Editor { get; }
    public SyntaxMarkers Markers { get; }
    /// <summary>When the text last changed, and which change the last syntax check was sent for / covers.</summary>
    public DateTime LastEdit { get; set; } = DateTime.UtcNow;
    public DateTime CheckSentEdit { get; set; }
    public DateTime CheckedEdit { get; set; }
    public string? FilePath { get; private set; }
    public string UntitledName { get; }
    public bool IsDirty { get; private set; }
    /// <summary>The file's timestamp when it was opened or last saved.</summary>
    public DateTime? DiskTime { get; private set; }

    public string Title => FilePath != null ? Path.GetFileName(FilePath) : UntitledName;

    public event Action<ScriptTab>? CloseRequested;
    public event Action<ScriptTab>? StateChanged;
    public event Action<ScriptTab>? TextChanged;

    public ScriptTab(double fontSize, ContextMenu contextMenu, string? untitledName = null)
    {
        UntitledName = untitledName ?? $"Untitled{++_untitledCounter}.ps1";
        // Don't hand out a restored tab's number again.
        var m = System.Text.RegularExpressions.Regex.Match(UntitledName, @"^Untitled(\d{1,6})\.ps1$");
        if (m.Success) _untitledCounter = Math.Max(_untitledCounter, int.Parse(m.Groups[1].Value));
        Editor = new TextEditor
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = fontSize,
            ShowLineNumbers = true,
            SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("PowerShell"),
            Encoding = new UTF8Encoding(true),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 2, 0, 0),
            ContextMenu = contextMenu,
        };
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        ApplyTheme();
        Markers = new SyntaxMarkers(Editor);
        Editor.TextChanged += (_, _) => { if (!IsDirty) { IsDirty = true; UpdateHeader(); } TextChanged?.Invoke(this); };

        var close = new Button
        {
            Content = "✕",
            FontSize = 10,
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(8, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Close (Ctrl+W)",
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        close.Click += (_, _) => CloseRequested?.Invoke(this);

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(_headerText);
        header.Children.Add(close);
        header.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { CloseRequested?.Invoke(this); e.Handled = true; }
        };

        TabItem = new TabItem { Header = header, Content = Editor, Tag = this };
        UpdateHeader();
    }

    public void ApplyTheme()
    {
        Editor.Background = Theme.EditorBackground;
        Editor.Foreground = Theme.EditorForeground;
        Editor.LineNumbersForeground = Theme.LineNumbers;
        Editor.TextArea.Caret.CaretBrush = Theme.EditorForeground;
        Editor.TextArea.SelectionBrush = Theme.Selection;
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.TextView.CurrentLineBackground = Theme.CurrentLineBackground;
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Theme.CurrentLineBorder, 1);
        // Re-read the (possibly re-coloured) syntax definition.
        var def = Editor.SyntaxHighlighting;
        Editor.SyntaxHighlighting = null;
        Editor.SyntaxHighlighting = def;
    }

    public void Load(string path)
    {
        Editor.Load(path);
        FilePath = Path.GetFullPath(path);
        DiskTime = ReadDiskTime();
        Editor.Document.UndoStack.ClearAll();
        IsDirty = false;
        UpdateHeader();
    }

    public void SaveTo(string path)
    {
        Editor.Save(path);
        FilePath = Path.GetFullPath(path);
        DiskTime = ReadDiskTime();
        IsDirty = false;
        UpdateHeader();
    }

    /// <summary>Brings back a tab from the recovery copy. Text is null when the file had no unsaved changes.</summary>
    public void Restore(string? path, string? text)
    {
        // Load the file first to pick up its encoding; undo then goes back to the saved version.
        if (path != null)
        {
            try { Load(path); }
            catch when (text != null) { FilePath = path; }
        }
        if (text != null && Editor.Text != text) Editor.Document.Text = text;
        UpdateHeader();
    }

    private DateTime? ReadDiskTime()
    {
        try { return FilePath != null && File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : null; }
        catch { return null; }
    }

    private void UpdateHeader()
    {
        _headerText.Text = Title + (IsDirty ? " *" : "");
        TabItem.ToolTip = FilePath ?? UntitledName;
        StateChanged?.Invoke(this);
    }
}
