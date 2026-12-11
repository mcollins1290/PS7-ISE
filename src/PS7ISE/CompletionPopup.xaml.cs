using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace PS7ISE;

public sealed record CompletionMatch(string Text, string Label, string Kind, string Description);

/// <summary>Matches, and the part of the text they replace.</summary>
public sealed record CompletionResult(int Start, int Length, IReadOnlyList<CompletionMatch> Matches);

/// <summary>A text box that completions can be inserted into: a script editor or the command box.</summary>
public abstract class CompletionTarget
{
    /// <summary>The element that has the keyboard focus while typing.</summary>
    public abstract UIElement Element { get; }
    public abstract string Text { get; }
    public abstract int Caret { get; }
    public abstract bool HasSelection { get; }
    public abstract void Replace(int start, int length, string text);
    public abstract (UIElement Over, Rect Area) Locate(int offset);

    public sealed class ForEditor(TextEditor editor) : CompletionTarget
    {
        public override UIElement Element => editor.TextArea;
        public override string Text => editor.Text;
        public override int Caret => editor.CaretOffset;
        public override bool HasSelection => editor.SelectionLength > 0;

        public override void Replace(int start, int length, string text)
        {
            editor.Document.Replace(start, length, text);
            editor.CaretOffset = start + text.Length;
        }

        public override (UIElement, Rect) Locate(int offset)
        {
            var view = editor.TextArea.TextView;
            var top = view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), VisualYPosition.LineTop) - view.ScrollOffset;
            return (view, new Rect(top.X, top.Y, 1, view.DefaultLineHeight));
        }
    }

    public sealed class ForTextBox(TextBox box) : CompletionTarget
    {
        public override UIElement Element => box;
        public override string Text => box.Text;
        public override int Caret => box.CaretIndex;
        public override bool HasSelection => box.SelectionLength > 0;

        public override void Replace(int start, int length, string text)
        {
            box.Select(start, length);
            box.SelectedText = text; // keeps undo working
            box.Select(start + text.Length, 0);
        }

        public override (UIElement, Rect) Locate(int offset)
        {
            var r = box.GetRectFromCharacterIndex(offset);
            return (box, r.IsEmpty ? new Rect(0, 0, 1, box.ActualHeight) : new Rect(r.X, r.Y, 1, r.Height));
        }
    }
}

/// <summary>The list of completions. The keyboard focus stays in the editor, which passes its keys to HandleKey.</summary>
public partial class CompletionPopup : Popup
{
    private CompletionTarget? _target;
    private IReadOnlyList<CompletionMatch> _all = [];
    private int _start;
    private int _tail; // characters after the caret that are replaced too

    public CompletionPopup()
    {
        InitializeComponent();
        // Left edge at the text, below it or else above. The built-in "Bottom" placement lines up the
        // right edge instead on PCs where Windows is set for right-handed pen or touch use.
        CustomPopupPlacementCallback = (popup, target, _) =>
        [
            new CustomPopupPlacement(new Point(0, target.Height), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(0, -popup.Height), PopupPrimaryAxis.Horizontal),
        ];
    }

    public bool IsOpenFor(CompletionTarget target) => IsOpen && ReferenceEquals(_target, target);

    public void Show(CompletionTarget target, CompletionResult result)
    {
        Close();
        _target = target;
        _all = result.Matches;
        _start = result.Start;
        _tail = Math.Max(0, result.Start + result.Length - target.Caret);

        Frame.Background = Theme.IsDark ? new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26)) : Brushes.White;
        Frame.BorderBrush = Theme.IsDark ? new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x45)) : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
        List.Foreground = Details.Foreground = Theme.EditorForeground;
        List.Tag = Theme.Selection;

        SetItems(_all);
        var (over, area) = target.Locate(_start);
        PlacementTarget = over;
        PlacementRectangle = area;
        IsOpen = true;
        target.Element.LostKeyboardFocus += Element_LostFocus;
    }

    public void Close()
    {
        if (_target != null) _target.Element.LostKeyboardFocus -= Element_LostFocus;
        _target = null;
        IsOpen = false;
    }

    /// <summary>Handles a key pressed in the target. Returns true if the list used it.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (!IsOpen) return false;
        if (Keyboard.Modifiers is ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.Down: Move(1); return true;
                case Key.Up: Move(-1); return true;
                case Key.PageDown: Move(8); return true;
                case Key.PageUp: Move(-8); return true;
                case Key.Tab or Key.Enter: Accept(); return true;
                case Key.Escape: Close(); return true;
            }
        }
        // Narrow the list down once the key has changed the text.
        Dispatcher.BeginInvoke(Refilter, DispatcherPriority.Background);
        return false;
    }

    private void Move(int by)
    {
        if (List.Items.Count == 0) return;
        List.SelectedIndex = Math.Clamp(List.SelectedIndex + by, 0, List.Items.Count - 1);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void Accept()
    {
        var target = _target;
        var match = List.SelectedItem as CompletionMatch;
        int start = _start, tail = _tail;
        Close();
        if (target == null || match == null) return;
        int end = Math.Min(target.Caret + tail, target.Text.Length);
        if (end >= start) target.Replace(start, end - start, match.Text);
    }

    private void Refilter()
    {
        if (!IsOpen || _target == null) return;
        int caret = _target.Caret;
        var text = _target.Text;
        if (caret < _start || caret > text.Length) { Close(); return; }
        var typed = text[_start..caret];
        if (typed.IndexOfAny([' ', '\t', '\r', '\n', ';', '|', '(', ')', '{', '}', ',']) >= 0) { Close(); return; }
        var left = _all
            .Where(m => m.Text.Contains(typed, StringComparison.OrdinalIgnoreCase) || m.Label.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (left.Count == 0) { Close(); return; }
        if (left.Count != List.Items.Count) SetItems(left);
    }

    private void SetItems(IReadOnlyList<CompletionMatch> items)
    {
        List.ItemsSource = items;
        List.SelectedIndex = 0;
        if (items.Count > 0) List.ScrollIntoView(items[0]);
    }

    private void Element_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => Close();

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var m = List.SelectedItem as CompletionMatch;
        Details.Text = m == null ? "" : m.Description.Length > 0 && m.Description != m.Label ? $"{m.Kind}: {m.Description}" : m.Kind;
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem) Accept();
    }
}
