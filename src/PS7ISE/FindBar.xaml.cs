using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace PS7ISE;

/// <summary>Find and replace in the current tab, with every match highlighted.</summary>
public partial class FindBar : UserControl, IBackgroundRenderer
{
    private sealed class Hit : TextSegment { public required Match Match { get; init; } }

    private static readonly Brush HighlightBrush = MakeBrush();

    private TextEditor? _editor;
    private List<Hit>? _hits; // null = needs searching again
    private string? _problem;
    private int _origin;      // searching as you type starts from here
    private string? _message; // shown instead of the count until the next search

    /// <summary>Raised when the bar closes, so the focus can go back to the editor.</summary>
    public event Action? Closed;

    public FindBar()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The editor to search in (it changes with the selected tab).</summary>
    public void Attach(TextEditor? editor)
    {
        if (ReferenceEquals(editor, _editor)) return;
        if (_editor != null)
        {
            _editor.TextChanged -= Editor_TextChanged;
            _editor.TextArea.TextView.BackgroundRenderers.Remove(this);
            _editor.TextArea.TextView.InvalidateLayer(Layer);
        }
        _editor = editor;
        if (editor != null)
        {
            editor.TextChanged += Editor_TextChanged;
            editor.TextArea.TextView.BackgroundRenderers.Add(this);
            _origin = editor.SelectionStart;
        }
        Invalidate();
    }

    public void Open(bool replace)
    {
        if (_editor == null) return;
        Visibility = Visibility.Visible;
        ReplaceLabel.Visibility = ReplaceBox.Visibility = ReplaceButtons.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        _origin = _editor.SelectionStart;
        var selected = _editor.SelectedText;
        if (selected.Length is > 0 and < 500 && !selected.Contains('\n') && !FindBox.IsKeyboardFocusWithin && !ReplaceBox.IsKeyboardFocusWithin)
            FindBox.Text = RegexBox.IsChecked == true ? Regex.Escape(selected) : selected;
        Invalidate();
        Dispatcher.BeginInvoke(() => { FindBox.Focus(); FindBox.SelectAll(); }, DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        Invalidate();
        Closed?.Invoke();
    }

    /// <summary>Goes to the next or previous match, wrapping around.</summary>
    public void Go(bool forward)
    {
        if (_editor == null) return;
        _message = null;
        var hits = Hits();
        if (hits.Count > 0)
        {
            int start = _editor.SelectionStart, end = start + _editor.SelectionLength;
            Select(forward
                ? hits.Find(h => h.StartOffset >= end) ?? hits[0]
                : hits.FindLast(h => h.EndOffset <= start) ?? hits[^1]);
        }
        UpdateResult();
    }

    // ------------------------------------------------------------------ searching

    private List<Hit> Hits()
    {
        if (_hits != null) return _hits;
        _hits = [];
        _problem = null;
        if (_editor == null || !IsOpen || FindBox.Text.Length == 0) return _hits;

        // Search with plain \n line ends, so that $ and . in expressions behave as expected, then map back.
        var original = _editor.Text;
        var text = original;
        var removed = new List<int>(); // where, in the plain text, each \r was taken out
        if (original.Contains('\r'))
        {
            var sb = new StringBuilder(original.Length);
            for (int i = 0; i < original.Length; i++)
            {
                if (original[i] == '\r' && i + 1 < original.Length && original[i + 1] == '\n') removed.Add(sb.Length);
                else sb.Append(original[i]);
            }
            text = sb.ToString();
        }
        int ToOriginal(int at)
        {
            // Each \r sits just before the \n at its position, so only those strictly before count.
            int n = removed.BinarySearch(at);
            return at + (n < 0 ? ~n : n);
        }

        try
        {
            var pattern = RegexBox.IsChecked == true ? FindBox.Text : Regex.Escape(FindBox.Text);
            if (WordBox.IsChecked == true) pattern = $@"(?<!\w)(?:{pattern})(?!\w)";
            var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
            if (CaseBox.IsChecked != true) options |= RegexOptions.IgnoreCase;
            var regex = new Regex(pattern, options, TimeSpan.FromSeconds(1));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var m = regex.Match(text); m.Success; m = m.NextMatch())
            {
                if (clock.ElapsedMilliseconds > 2000) throw new RegexMatchTimeoutException();
                if (m.Length == 0) continue;
                int start = ToOriginal(m.Index);
                _hits.Add(new Hit { StartOffset = start, Length = ToOriginal(m.Index + m.Length) - start, Match = m });
            }
        }
        catch (RegexMatchTimeoutException) { _hits = []; _problem = "That search takes too long"; }
        catch (ArgumentException) { _problem = "Not a valid regular expression"; }
        return _hits;
    }

    private void Invalidate()
    {
        _hits = null;
        _message = null;
        _editor?.TextArea.TextView.InvalidateLayer(Layer);
        if (IsOpen) Dispatcher.BeginInvoke(UpdateResult, DispatcherPriority.Background);
    }

    private void UpdateResult()
    {
        if (!IsOpen) return;
        var hits = Hits();
        int current = _editor == null ? -1 : hits.FindIndex(IsSelected);
        ResultText.Text = _message ?? _problem ?? (FindBox.Text.Length == 0 ? ""
            : hits.Count == 0 ? "No matches"
            : current >= 0 ? $"{current + 1} of {hits.Count}"
            : hits.Count == 1 ? "1 match" : $"{hits.Count} matches");
    }

    private bool IsSelected(Hit h) => _editor!.SelectionStart == h.StartOffset && _editor.SelectionLength == h.Length;

    private void Select(Hit h)
    {
        _editor!.Select(h.StartOffset, h.Length);
        _editor.ScrollTo(_editor.Document.GetLineByOffset(h.StartOffset).LineNumber, 1);
        _editor.TextArea.Caret.BringCaretToView();
    }

    private void Editor_TextChanged(object? sender, EventArgs e)
    {
        if (IsOpen) Invalidate();
        else _hits = null;
    }

    private void Pattern_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _editor == null || !IsOpen) return;
        Invalidate();
        var hits = Hits();
        if (hits.Count > 0) Select(hits.Find(h => h.StartOffset >= _origin) ?? hits[0]);
        UpdateResult();
    }

    // ------------------------------------------------------------------ replacing

    private string Replacement(Hit h)
    {
        if (RegexBox.IsChecked != true) return ReplaceBox.Text;
        var text = h.Match.Result(ReplaceBox.Text); // $1, $2...
        return _editor!.Text.Contains('\r') ? text.Replace("\n", "\r\n") : text;
    }

    private void ReplaceCurrent()
    {
        if (_editor == null) return;
        if (Hits().Find(IsSelected) is { } hit)
        {
            var text = Replacement(hit);
            _editor.Document.Replace(hit.StartOffset, hit.Length, text);
            _editor.Select(hit.StartOffset + text.Length, 0);
        }
        Go(forward: true);
    }

    private void ReplaceAll()
    {
        if (_editor == null) return;
        var hits = Hits();
        if (hits.Count == 0) { UpdateResult(); return; }
        var edits = hits.Select(h => (h.StartOffset, h.Length, Text: Replacement(h))).ToList();
        using (_editor.Document.RunUpdate()) // one undo step
            foreach (var (start, length, text) in Enumerable.Reverse(edits))
                _editor.Document.Replace(start, length, text);
        Invalidate();
        _message = $"Replaced {edits.Count}";
    }

    // ------------------------------------------------------------------ buttons and keys

    private void Next_Click(object sender, RoutedEventArgs e) => Go(true);
    private void Previous_Click(object sender, RoutedEventArgs e) => Go(false);
    private void Replace_Click(object sender, RoutedEventArgs e) => ReplaceCurrent();
    private void ReplaceAll_Click(object sender, RoutedEventArgs e) => ReplaceAll();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Bar_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter && e.OriginalSource is TextBox box)
        {
            if (box == ReplaceBox) ReplaceCurrent();
            else Go(forward: Keyboard.Modifiers != ModifierKeys.Shift);
        }
        else return;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ highlighting

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!IsOpen || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
        int from = textView.VisualLines[0].FirstDocumentLine.Offset;
        int to = textView.VisualLines[^1].LastDocumentLine.EndOffset;
        foreach (var h in Hits())
        {
            if (h.EndOffset < from) continue;
            if (h.StartOffset > to) break;
            var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2 };
            builder.AddSegment(textView, h);
            if (builder.CreateGeometry() is { } g) drawingContext.DrawGeometry(HighlightBrush, null, g);
        }
    }

    private static Brush MakeBrush()
    {
        var b = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xA5, 0x00));
        b.Freeze();
        return b;
    }
}
