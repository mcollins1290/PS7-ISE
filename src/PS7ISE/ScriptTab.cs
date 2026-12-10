using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;

namespace PS7ISE;

/// <summary>One open script: a tab with its own editor.</summary>
public sealed class ScriptTab
{
    private static int _untitledCounter;
    private readonly TextBlock _headerText = new() { VerticalAlignment = VerticalAlignment.Center };

    public TabItem TabItem { get; }
    public TextEditor Editor { get; }
    public SearchPanel Search { get; }
    public string? FilePath { get; private set; }
    public string UntitledName { get; }
    public bool IsDirty { get; private set; }

    public string Title => FilePath != null ? Path.GetFileName(FilePath) : UntitledName;

    public event Action<ScriptTab>? CloseRequested;
    public event Action<ScriptTab>? StateChanged;

    public ScriptTab(double fontSize, ContextMenu contextMenu)
    {
        UntitledName = $"Untitled{++_untitledCounter}.ps1";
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
        Editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFB));
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(new SolidColorBrush(Color.FromRgb(0xE3, 0xE8, 0xF0)), 1);
        Editor.LineNumbersForeground = new SolidColorBrush(Color.FromRgb(0x2B, 0x91, 0xAF));
        Search = SearchPanel.Install(Editor);
        Editor.TextChanged += (_, _) => { if (!IsDirty) { IsDirty = true; UpdateHeader(); } };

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

    public void Load(string path)
    {
        Editor.Load(path);
        FilePath = Path.GetFullPath(path);
        Editor.Document.UndoStack.ClearAll();
        IsDirty = false;
        UpdateHeader();
    }

    public void SaveTo(string path)
    {
        Editor.Save(path);
        FilePath = Path.GetFullPath(path);
        IsDirty = false;
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        _headerText.Text = Title + (IsDirty ? " *" : "");
        TabItem.ToolTip = FilePath ?? UntitledName;
        StateChanged?.Invoke(this);
    }
}
