using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace PS7ISE;

/// <summary>Read-only, selectable/copyable output pane with per-segment colours.</summary>
public sealed class OutputConsole
{
    private const int MaxChars = 2_000_000;
    private const int TrimChars = 500_000;

    private sealed class ColorSegment : TextSegment
    {
        public required Brush Brush { get; init; }
    }

    private sealed class Colorizer(OutputConsole owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            foreach (var seg in owner._segments.FindOverlappingSegments(line.Offset, line.Length))
            {
                int start = Math.Max(seg.StartOffset, line.Offset);
                int end = Math.Min(seg.EndOffset, line.EndOffset);
                if (end <= start) continue;
                var brush = seg.Brush;
                ChangeLinePart(start, end, el => el.TextRunProperties.SetForegroundBrush(brush));
            }
        }
    }

    private TextSegmentCollection<ColorSegment> _segments = new();
    private int _promptEnd = -1;   // document length right after the idle prompt was written
    private string _promptText = "";

    /// <summary>True while the console ends with the idle "PS ...>" prompt.</summary>
    public bool HasIdlePrompt => _promptEnd >= 0 && _promptEnd == Editor.Document.TextLength;

    public TextEditor Editor { get; }

    public static readonly Brush ErrorBrush = Freeze(Color.FromRgb(0xFF, 0x6B, 0x6B));
    public static readonly Brush WarningBrush = Freeze(Color.FromRgb(0xFF, 0xC1, 0x4D));
    public static readonly Brush VerboseBrush = Freeze(Color.FromRgb(0x61, 0xD6, 0xD6));
    public static readonly Brush EchoBrush = Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF));
    public static readonly Brush InfoBrush = Freeze(Color.FromRgb(0x9C, 0xA3, 0xAF));

    private static readonly Dictionary<string, Brush> ConsoleColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Black"] = Freeze(Color.FromRgb(0x0C, 0x0C, 0x0C)),
        ["DarkBlue"] = Freeze(Color.FromRgb(0x00, 0x37, 0xDA)),
        ["DarkGreen"] = Freeze(Color.FromRgb(0x13, 0xA1, 0x0E)),
        ["DarkCyan"] = Freeze(Color.FromRgb(0x3A, 0x96, 0xDD)),
        ["DarkRed"] = Freeze(Color.FromRgb(0xC5, 0x0F, 0x1F)),
        ["DarkMagenta"] = Freeze(Color.FromRgb(0x88, 0x17, 0x98)),
        ["DarkYellow"] = Freeze(Color.FromRgb(0xC1, 0x9C, 0x00)),
        ["DarkGray"] = Freeze(Color.FromRgb(0x76, 0x76, 0x76)),
        ["Blue"] = Freeze(Color.FromRgb(0x3B, 0x78, 0xFF)),
        ["Green"] = Freeze(Color.FromRgb(0x16, 0xC6, 0x0C)),
        ["Cyan"] = Freeze(Color.FromRgb(0x61, 0xD6, 0xD6)),
        ["Red"] = Freeze(Color.FromRgb(0xE7, 0x48, 0x56)),
        ["Magenta"] = Freeze(Color.FromRgb(0xB4, 0x00, 0x9E)),
        ["Yellow"] = Freeze(Color.FromRgb(0xF9, 0xF1, 0xA5)),
        ["White"] = Freeze(Color.FromRgb(0xF2, 0xF2, 0xF2)),
        // "Gray" is the console default, so it uses the normal foreground.
    };

    public OutputConsole(TextEditor editor)
    {
        Editor = editor;
        editor.IsReadOnly = true;
        editor.ShowLineNumbers = false;
        editor.WordWrap = true;
        editor.TextArea.SelectionForeground = null;
        editor.TextArea.SelectionBorder = null;
        editor.TextArea.TextView.LineTransformers.Add(new Colorizer(this));

        // Like a terminal: if you're looking at the newest output and the pane gets smaller
        // (window resized, splitter dragged), keep the newest output in view.
        var textView = editor.TextArea.TextView;
        bool atBottom = true;
        textView.ScrollOffsetChanged += (_, _) =>
            atBottom = textView.VerticalOffset + textView.ActualHeight >= textView.DocumentHeight - 2;
        editor.SizeChanged += (_, _) =>
        {
            if (atBottom) editor.Dispatcher.BeginInvoke(editor.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        ApplyTheme();
    }

    /// <summary>Writes the idle prompt (like "PS C:\Users\me> ") at the end, to show nothing is running.</summary>
    public void ShowIdlePrompt(string prompt)
    {
        if (HasIdlePrompt && _promptText == prompt) return;
        EnsureNewLine();
        Append(prompt, false, EchoBrush);
        _promptText = prompt;
        _promptEnd = Editor.Document.TextLength;
    }

    /// <summary>
    /// If the console ends with this idle prompt, keeps it so the next text continues on the
    /// same line (the command being run), the way the ISE shows it. Returns false otherwise.
    /// </summary>
    public bool TakeIdlePrompt(string prompt)
    {
        bool ok = HasIdlePrompt && _promptText == prompt;
        _promptEnd = -1;
        return ok;
    }

    public void ApplyTheme()
    {
        Editor.Background = Theme.ConsoleBackground;
        Editor.Foreground = Theme.ConsoleForeground;
        Editor.TextArea.Caret.CaretBrush = Theme.ConsoleForeground;
        Editor.TextArea.SelectionBrush = Theme.ConsoleSelection;
    }

    public static Brush? BrushFor(OutputKind kind, string? hostColor) => kind switch
    {
        OutputKind.Error => ErrorBrush,
        OutputKind.Warning => WarningBrush,
        OutputKind.Verbose or OutputKind.Debug => VerboseBrush,
        OutputKind.Echo => EchoBrush,
        OutputKind.Info => InfoBrush,
        OutputKind.Host when hostColor != null && ConsoleColors.TryGetValue(hostColor, out var b) => b,
        _ => null,
    };

    public void Append(string text, bool newline, Brush? brush)
    {
        var doc = Editor.Document;
        if (HasIdlePrompt)
        {
            // Output arrived while idle (e.g. from a background event): put it below the prompt.
            _promptEnd = -1;
            doc.Insert(doc.TextLength, "\n");
        }
        int start = doc.TextLength;
        doc.Insert(start, newline ? text + "\n" : text);
        if (brush != null && text.Length > 0)
            _segments.Add(new ColorSegment { StartOffset = start, Length = text.Length, Brush = brush });
    }

    /// <summary>Makes sure the next output starts on a fresh line.</summary>
    public void EnsureNewLine()
    {
        var doc = Editor.Document;
        if (doc.TextLength > 0 && doc.GetCharAt(doc.TextLength - 1) != '\n')
            doc.Insert(doc.TextLength, "\n");
    }

    public void TrimIfNeeded()
    {
        var doc = Editor.Document;
        if (doc.TextLength <= MaxChars) return;
        var line = doc.GetLineByOffset(TrimChars);
        int cut = line.EndOffset + line.DelimiterLength;
        doc.Remove(0, cut);
        if (_promptEnd >= 0) _promptEnd -= cut;
        var kept = new TextSegmentCollection<ColorSegment>();
        foreach (var s in _segments)
        {
            if (s.EndOffset <= cut) continue;
            int newStart = Math.Max(0, s.StartOffset - cut);
            int newEnd = s.EndOffset - cut;
            kept.Add(new ColorSegment { StartOffset = newStart, Length = newEnd - newStart, Brush = s.Brush });
        }
        _segments = kept;
    }

    public void Clear()
    {
        _segments = new TextSegmentCollection<ColorSegment>();
        _promptEnd = -1;
        Editor.Document.Text = "";
    }

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
