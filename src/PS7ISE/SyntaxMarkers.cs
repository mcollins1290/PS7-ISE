using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace PS7ISE;

public sealed record SyntaxError(int Start, int End, string Message);

/// <summary>Red squiggles under syntax errors in an editor, with the message shown on hover.</summary>
public sealed class SyntaxMarkers : IBackgroundRenderer
{
    private sealed class Marker : TextSegment { public required string Message { get; init; } }

    private readonly TextEditor _editor;
    private readonly TextSegmentCollection<Marker> _markers;
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Mouse };

    public SyntaxMarkers(TextEditor editor)
    {
        _editor = editor;
        _markers = new TextSegmentCollection<Marker>(editor.Document); // follows edits
        var view = editor.TextArea.TextView;
        view.BackgroundRenderers.Add(this);
        view.MouseHover += OnHover;
        view.MouseHoverStopped += (_, _) => _tip.IsOpen = false;
        view.VisualLinesChanged += (_, _) => _tip.IsOpen = false;
        view.Unloaded += (_, _) => _tip.IsOpen = false;
    }

    public int Count => _markers.Count;
    /// <summary>Where the first error is now, or -1.</summary>
    public int FirstOffset => _markers.FirstSegment?.StartOffset ?? -1;
    public string? FirstMessage => _markers.FirstSegment?.Message;

    public KnownLayer Layer => KnownLayer.Selection;

    public void Set(IEnumerable<SyntaxError> errors)
    {
        _markers.Clear();
        var doc = _editor.Document;
        foreach (var e in errors)
        {
            if (doc.TextLength == 0) break;
            int start = Math.Clamp(e.Start, 0, doc.TextLength);
            var line = doc.GetLineByOffset(start);
            // An error at the very end of a line (a missing bracket, say) marks the last character.
            if (start >= line.EndOffset && line.Length > 0) start = line.EndOffset - 1;
            // Unclosed strings run to the end of the script; underline their first line only.
            int end = Math.Clamp(e.End, start, Math.Max(start, line.EndOffset));
            if (end == start) end = Math.Min(start + 1, doc.TextLength);
            if (end > start)
                _markers.Add(new Marker { StartOffset = start, Length = end - start, Message = e.Message });
        }
        _editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_markers.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
        int from = textView.VisualLines[0].FirstDocumentLine.Offset;
        int to = textView.VisualLines[^1].LastDocumentLine.EndOffset;
        var pen = new Pen(Theme.IsDark ? Brushes.Tomato : Brushes.Red, 1);
        pen.Freeze();
        foreach (var m in _markers.FindOverlappingSegments(from, to - from))
        {
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, m))
            {
                double width = Math.Max(r.Width, 6), y = r.Bottom - 1;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(r.Left, y), false, false);
                    bool up = true;
                    for (double x = 2; x <= width; x += 2, up = !up) c.LineTo(new Point(r.Left + x, up ? y - 2 : y), true, false);
                }
                g.Freeze();
                drawingContext.DrawGeometry(null, pen, g);
            }
        }
    }

    private void OnHover(object sender, MouseEventArgs e)
    {
        var view = _editor.TextArea.TextView;
        if (view.GetPosition(e.GetPosition(view) + view.ScrollOffset) is not { } pos) return;
        int offset = _editor.Document.GetOffset(pos.Location);
        var messages = _markers.FindSegmentsContaining(offset).Select(m => m.Message).Distinct().ToList();
        if (messages.Count == 0) return;
        _tip.PlacementTarget = view;
        _tip.Content = new TextBlock { Text = string.Join("\n", messages), TextWrapping = TextWrapping.Wrap, MaxWidth = 500 };
        _tip.IsOpen = true;
        e.Handled = true;
    }
}
