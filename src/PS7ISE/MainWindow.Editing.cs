using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace PS7ISE;

// Completion and syntax checking.
public partial class MainWindow
{
    private readonly CompletionPopup _completion = new();
    private CompletionTarget? _commandTarget;

    private void StartEditingHelp()
    {
        _commandTarget = new CompletionTarget.ForTextBox(CommandBox);
        LocationChanged += (_, _) => _completion.Close();
        SizeChanged += (_, _) => _completion.Close();
        Deactivated += (_, _) => _completion.Close();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => CheckSyntaxIfIdle(), Dispatcher);
        timer.Start();
    }

    private void AttachEditingHelp(ScriptTab tab)
    {
        var target = new CompletionTarget.ForEditor(tab.Editor);
        tab.Editor.TextArea.PreviewKeyDown += (_, e) =>
        {
            if (HandleCompletionKey(target, e)) e.Handled = true;
        };
        tab.Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => { if (_completion.IsOpenFor(target)) _completion.Close(); };
        tab.TextChanged += _ => tab.LastEdit = DateTime.UtcNow;
    }

    // ------------------------------------------------------------------ completion

    private bool HandleCompletionKey(CompletionTarget target, KeyEventArgs e)
    {
        if (_completion.IsOpenFor(target) && _completion.HandleKey(e)) return true;

        bool ctrlSpace = e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control;
        if (!ctrlSpace)
        {
            // Tab completes after text. At the start of a line, after a space, or with text selected, it indents.
            if (e.Key != Key.Tab || Keyboard.Modifiers != ModifierKeys.None || target.HasSelection) return false;
            int caret = target.Caret;
            var text = target.Text;
            if (caret == 0 || caret > text.Length) return false;
            if (ReferenceEquals(target, _commandTarget) ? string.IsNullOrWhiteSpace(text[..caret]) : char.IsWhiteSpace(text[caret - 1])) return false;
        }
        if (_session is not { IsReady: true, IsBusy: false })
        {
            if (!ctrlSpace) return false;
            StatusText.Text = "Suggestions are available when nothing is running.";
            return true;
        }
        _ = CompleteAsync(target, indentIfNone: !ctrlSpace && !ReferenceEquals(target, _commandTarget));
        return true;
    }

    private async Task CompleteAsync(CompletionTarget target, bool indentIfNone)
    {
        if (_session is not { } session) return;
        var text = target.Text;
        int caret = target.Caret;
        _completion.Close();
        var result = await session.CompleteAsync(text, caret);

        // Ignore the answer if the user has moved on.
        if (result == null || !target.Element.IsKeyboardFocusWithin || target.Caret != caret || target.Text != text) return;
        if (result.Matches.Count == 0)
        {
            if (indentIfNone) EditingCommands.TabForward.Execute(null, target.Element);
            else StatusText.Text = "No suggestions";
            return;
        }
        if (result.Start < 0 || result.Length < 0 || result.Start > caret || result.Start + result.Length > text.Length) return;
        if (result.Matches.Count == 1) target.Replace(result.Start, result.Length, result.Matches[0].Text);
        else _completion.Show(target, result);
    }

    // ------------------------------------------------------------------ syntax checking

    private int _checkId;
    private ScriptTab? _checkTab;
    private DateTime _checkSent;

    private static bool IsPowerShellFile(ScriptTab tab) =>
        tab.FilePath == null || Path.GetExtension(tab.FilePath).ToLowerInvariant() is ".ps1" or ".psm1" or ".psd1";

    /// <summary>Has PowerShell check the current tab for syntax errors once typing pauses.</summary>
    private void CheckSyntaxIfIdle()
    {
        var tab = CurrentTab;
        if (tab == null || _session is not { IsReady: true } session) return;
        if (tab.CheckedEdit == tab.LastEdit) return;
        if (DateTime.UtcNow - tab.LastEdit < TimeSpan.FromMilliseconds(700)) return;
        // One check at a time, unless the last one never came back (PowerShell was restarted).
        if (_checkTab != null && DateTime.UtcNow - _checkSent < TimeSpan.FromSeconds(5)) return;

        if (!IsPowerShellFile(tab) || tab.Editor.Document.TextLength > 1_000_000)
        {
            tab.CheckedEdit = tab.LastEdit;
            tab.Markers.Set([]);
            UpdateErrorCount();
            return;
        }
        _checkTab = tab;
        _checkSent = DateTime.UtcNow;
        tab.CheckSentEdit = tab.LastEdit;
        session.CheckSyntax(++_checkId, tab.Editor.Text);
    }

    private void OnSyntaxChecked(int id, List<SyntaxError> errors)
    {
        if (id != _checkId || _checkTab is not { } tab) return;
        _checkTab = null;
        if (tab.CheckSentEdit != tab.LastEdit) return; // edited meanwhile; a new check follows
        tab.CheckedEdit = tab.LastEdit;
        tab.Markers.Set(errors);
        UpdateErrorCount();
    }

    private void UpdateErrorCount()
    {
        var markers = CurrentTab?.Markers;
        int n = markers?.Count ?? 0;
        ErrorLink.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorLinkText.Text = n == 1 ? "1 syntax error" : $"{n} syntax errors";
        ErrorLink.ToolTip = markers?.FirstMessage;
    }

    private void ErrorLink_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentTab is not { } tab || tab.Markers.FirstOffset < 0) return;
        tab.Editor.CaretOffset = Math.Min(tab.Markers.FirstOffset, tab.Editor.Document.TextLength);
        tab.Editor.TextArea.Caret.BringCaretToView();
        FocusEditor();
    }
}
