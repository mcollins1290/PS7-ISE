using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PS7ISE;

public partial class MainWindow : Window
{
    private const string FileFilter = "PowerShell scripts (*.ps1;*.psm1;*.psd1)|*.ps1;*.psm1;*.psd1|All files (*.*)|*.*";
    private const double DefaultFontSize = 14;

    private readonly bool _settingsExisted = File.Exists(Settings.FilePath);
    private readonly Settings _settings = Settings.Load();
    private readonly OutputConsole _console;
    private readonly ConcurrentQueue<Action> _uiQueue = new();
    private readonly DispatcherTimer _drainTimer;
    private readonly DispatcherTimer _runClock;
    private readonly List<string> _history = new();
    private int _historyIndex;
    private bool _draining;
    private PowerShellSession? _session;
    private double _fontSize;

    private IEnumerable<ScriptTab> AllTabs => Tabs.Items.OfType<TabItem>().Select(t => (ScriptTab)t.Tag);
    private ScriptTab? CurrentTab => (Tabs.SelectedItem as TabItem)?.Tag as ScriptTab;

    public MainWindow(string[] args)
    {
        InitializeComponent();

        _fontSize = _settings.FontSize is >= 8 and <= 40 ? _settings.FontSize : DefaultFontSize;
        Width = _settings.Width;
        Height = _settings.Height;
        if (_settings.Left is double l && _settings.Top is double t && IsOnScreen(l, t))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_settings.Maximized) WindowState = WindowState.Maximized;

        _console = new OutputConsole(OutputEditor);
        ApplyFontSize();

        _drainTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => Drain(), Dispatcher);
        _drainTimer.Start();
        _runClock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RunClock_Tick(), Dispatcher);
        _runClock.Start();

        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewDragOver += Window_PreviewDragOver;
        PreviewDrop += Window_PreviewDrop;
        Closing += Window_Closing;
        OutputEditor.PreviewMouseWheel += Zoom_MouseWheel;

        if (!RestoreTabs())
            foreach (var f in _settings.OpenFiles.Where(File.Exists)) OpenFile(f, quiet: true, recent: false);
        foreach (var f in args.Where(File.Exists)) OpenFile(f, quiet: true);
        if (Tabs.Items.Count == 0) NewTab();
        StartRecovery();
        StartEditingHelp();

        if (_settings.RememberHistory) _history.AddRange(CommandHistory.Load());
        _historyIndex = _history.Count;
        FindReplace.Attach(CurrentTab?.Editor);
        FindReplace.Closed += FocusEditor;

        AutoUpdateMenuItem.IsChecked = _settings.CheckForUpdatesOnStartup;
        RememberHistoryItem.IsChecked = _settings.RememberHistory;
        NotifyItem.IsChecked = _settings.NotifyWhenFinished;
        UpdateThemeMenu();
        Theme.Changed += OnThemeChanged;
        Closed += (_, _) => Theme.Changed -= OnThemeChanged;
        UpdateTitle();

        // v1.0.0 didn't record its version, so existing settings without one mean an upgrade from 1.0.0.
        bool justUpdated = _settings.LastRunVersion == null
            ? _settingsExisted
            : Version.TryParse(_settings.LastRunVersion, out var lastRun) && lastRun < AppInfo.Version;
        if (_settings.LastRunVersion != AppInfo.Version.ToString())
        {
            _settings.LastRunVersion = AppInfo.Version.ToString();
            _settings.Save();
        }

        Loaded += (_, _) =>
        {
            StartSession();
            if (_recoveryNotice != null) _console.Append(_recoveryNotice, true, OutputConsole.InfoBrush);
            if (justUpdated)
            {
                _console.Append($"{AppInfo.Name} was updated to {AppInfo.VersionText}.", true, OutputConsole.InfoBrush);
                _ = ShowUpdatedNoticeAsync();
            }
            if (_settings.CheckForUpdatesOnStartup)
                _ = CheckForUpdatesAsync(interactive: false);
        };
    }

    // ------------------------------------------------------------------ updates

    private UpdateInfo? _pendingUpdate;
    private bool _updating;

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        try
        {
            if (interactive) StatusText.Text = "Checking for updates...";
            var info = await Updater.CheckAsync();
            if (info == null)
            {
                if (interactive)
                {
                    StatusText.Text = "Ready";
                    MessageBox.Show(this, $"You have the latest version ({AppInfo.VersionText}).", "Check for Updates",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }
            _pendingUpdate = info;
            UpdateLinkText.Text = $"Update available: v{info.Version}";
            UpdateLink.Visibility = Visibility.Visible;
            if (interactive)
            {
                StatusText.Text = "Ready";
                await OfferUpdateAsync(info);
            }
        }
        catch (Exception ex)
        {
            if (interactive)
            {
                StatusText.Text = "Ready";
                MessageBox.Show(this, $"Could not check for updates:\n{ex.Message}", "Check for Updates",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async Task OfferUpdateAsync(UpdateInfo info)
    {
        if (_updating) return;
        var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\nWhat's new:\n" + Truncate(info.Notes.Trim(), 900);
        var answer = MessageBox.Show(this,
            $"Version {info.Version} is available. You have {AppInfo.Version}.{notes}\n\n" +
            "Install it now? PowerShell 7 ISE will close, update, and reopen. Unsaved tabs are kept.",
            // (the portable build replaces its own exe; the installed build runs the setup program)
            "Update Available", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes) return;

        // Unsaved tabs come back after the update. If they can't be backed up, ask about saving them.
        if (!_recovery.Save(SnapshotTabs()))
            foreach (var tab in AllTabs.ToList())
                if (!ConfirmDiscard(tab)) return;

        _updating = true;
        try
        {
            var progress = new Progress<double>(p => StatusText.Text = $"Downloading update... {p:P0}");
            var download = await Updater.DownloadAsync(info, progress);
            StatusText.Text = "Installing update...";
            if (AppInfo.IsPortable)
            {
                // Swap the exe in place, then start the new one once settings are saved (see Window_Closing).
                _relaunchAfterClose = Updater.ApplyPortableUpdate(download);
            }
            else
            {
                Updater.LaunchInstaller(download);
            }
            _skipSaveCheck = true;
            Close();
        }
        catch (Exception ex)
        {
            _updating = false;
            StatusText.Text = "Ready";
            if (MessageBox.Show(this, $"The update could not be installed:\n{ex.Message}\n\nOpen the download page instead?",
                    "Update", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                OpenUrl(info.PageUrl);
        }
    }

    private bool _skipSaveCheck;
    private string? _relaunchAfterClose;

    private async Task ShowUpdatedNoticeAsync()
    {
        // Wait until PowerShell has started, so the startup status text doesn't overwrite it.
        for (int i = 0; i < 100 && _session is not { IsReady: true }; i++) await Task.Delay(100);
        StatusText.Text = $"Updated to {AppInfo.VersionText}";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(interactive: true);

    private async void UpdateLink_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate != null) await OfferUpdateAsync(_pendingUpdate);
    }

    private void AutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        _settings.CheckForUpdatesOnStartup = AutoUpdateMenuItem.IsChecked;
        _settings.Save();
    }

    private void GitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.RepoUrl);

    // ------------------------------------------------------------------ PowerShell session

    private void StartSession()
    {
        StatusText.Text = "Looking for PowerShell 7...";
        var overridePath = _settings.PwshPath;
        Task.Run(() =>
        {
            string? path = !string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)
                ? overridePath
                : PowerShellSession.FindLatestPwsh();
            Dispatcher.BeginInvoke(() =>
            {
                if (path == null)
                {
                    StatusText.Text = "PowerShell 7 not found";
                    _console.Append("PowerShell 7 (pwsh.exe) was not found on this computer.", true, OutputConsole.ErrorBrush);
                    _console.Append("Install it from the Microsoft Store (\"PowerShell\", no admin rights needed) or from https://aka.ms/powershell.", true, OutputConsole.InfoBrush);
                    _console.Append("If you already have pwsh.exe somewhere (for example an unzipped copy), choose it with Run > Choose PowerShell.", true, OutputConsole.InfoBrush);
                    return;
                }
                var s = new PowerShellSession(path);
                s.Output += (kind, text, newline, color) => _uiQueue.Enqueue(() =>
                {
                    _lastOutput = DateTime.UtcNow;
                    if (_consoleLineOpen) { _console.EnsureNewLine(); _consoleLineOpen = false; }
                    _console.Append(text, newline, OutputConsole.BrushFor(kind, color));
                });
                // Questions that programs write straight to the console (often without a line end).
                s.ConsoleText += text => _uiQueue.Enqueue(() =>
                {
                    _lastOutput = DateTime.UtcNow;
                    _console.Append(text, false, null);
                    _consoleLineOpen = !text.EndsWith('\n');
                    UpdateState();
                });
                s.ClearRequested += () => _uiQueue.Enqueue(_console.Clear);
                s.InputRequested += (prompt, mask) => _uiQueue.Enqueue(() => AnswerReadHost(prompt, mask));
                s.SyntaxChecked += (id, errors) => _uiQueue.Enqueue(() => OnSyntaxChecked(id, errors));
                s.StateChanged += () => _uiQueue.Enqueue(UpdateState);
                // Queued after the run's output, so the prompt always comes last.
                s.RunFinished += () => _uiQueue.Enqueue(ShowIdlePrompt);
                _session = s;
                try { s.Start(); }
                catch (Exception ex)
                {
                    _console.Append($"Could not start {path}: {ex.Message}", true, OutputConsole.ErrorBrush);
                }
            });
        });
    }

    private void Drain()
    {
        if (_draining || _uiQueue.IsEmpty) return;
        _draining = true;
        try
        {
            var doc = OutputEditor.Document;
            doc.BeginUpdate();
            try
            {
                int n = 0;
                while (n++ < 5000 && _uiQueue.TryDequeue(out var action))
                {
                    action();
                }
            }
            finally { doc.EndUpdate(); }
            _console.TrimIfNeeded();
            ScrollConsoleToEnd();
        }
        finally { _draining = false; }
    }

    private void AnswerReadHost(string prompt, bool mask)
    {
        // Show everything printed before the prompt first.
        OutputEditor.Document.EndUpdate();
        try
        {
            ScrollConsoleToEnd();
            var answer = InputDialog.Show(this, "Read-Host", prompt, mask);
            _console.EnsureNewLine();
            if (answer == null)
                _console.Append((prompt.Length > 0 ? prompt + ": " : "") + "(cancelled)", true, OutputConsole.InfoBrush);
            else
                _console.Append((prompt.Length > 0 ? prompt + ": " : "") + (mask ? new string('*', answer.Length) : answer), true, null);
            _session?.SendInput(answer);
            _lastOutput = DateTime.UtcNow; // time spent in the dialog doesn't count as "quiet"
        }
        finally { OutputEditor.Document.BeginUpdate(); }
    }

    private void UpdateState()
    {
        var s = _session;
        bool busy = s == null || s.IsBusy;
        RunButton.IsEnabled = !busy;
        RunSelectionButton.IsEnabled = !busy;
        StopButton.IsEnabled = s is { IsBusy: true, IsReady: true };
        if (s == null) return;
        VersionText.Text = s.Version != null ? $"PowerShell {s.Version}" : "";
        VersionText.ToolTip = s.PwshPath;
        bool answering = s is { IsBusy: true, IsReady: true };
        PromptText.Text = answering ? "Answer>" : $"PS {s.Location}>";
        CommandBox.ToolTip = answering
            ? "A script is running. Type an answer for a program that is waiting and press Enter (Ctrl+D sends end of input)"
            : "Type a command and press Enter to run it (Shift+Enter for a new line, Up/Down for history)";
        if (!s.IsBusy) { NotifyIfAway(); _runStart = null; _consoleLineOpen = false; }

        StatusText.Text = !s.IsReady ? "Starting PowerShell..." : s.IsBusy ? RunningText() : "Ready";
    }

    // ------------------------------------------------------------------ running timer

    private const int QuietHintSeconds = 20;
    private DateTime? _runStart;
    private bool _consoleLineOpen; // a program wrote a question to the console and is probably waiting
    private DateTime _lastOutput;
    private bool _quietHintShown;

    private string RunningText()
    {
        if (_runStart is not { } start) return "Running...  (Ctrl+Break to stop)";
        var elapsed = DateTime.UtcNow - start;
        var quiet = (int)(DateTime.UtcNow - _lastOutput).TotalSeconds;
        var text = $"Running {(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}  (Ctrl+Break to stop)";
        if (_consoleLineOpen && quiet >= 1) text += "  -  waiting for an answer? Type it in the box below and press Enter";
        else if (quiet >= QuietHintSeconds) text += $"  -  no output for {quiet}s";
        return text;
    }

    /// <summary>Called every second: updates the running time and warns once if a run goes quiet.</summary>
    private void RunClock_Tick()
    {
        if (_session is not { IsBusy: true, IsReady: true } || _runStart == null) return;
        StatusText.Text = RunningText();
        if (!_quietHintShown && !_consoleLineOpen && (DateTime.UtcNow - _lastOutput).TotalSeconds >= QuietHintSeconds)
        {
            _quietHintShown = true;
            Drain();
            _console.EnsureNewLine();
            _console.Append($"(Still running, no output for {QuietHintSeconds} seconds. That's normal for slow commands. " +
                            "If a program is waiting for an answer, type it in the box below and press Enter; " +
                            "press Stop (Ctrl+Break) to cancel the script.)",
                true, OutputConsole.InfoBrush);
            ScrollConsoleToEnd();
        }
    }

    private bool Execute(string code, string echo)
    {
        _completion.Close();
        var s = _session;
        if (s == null || !s.IsReady)
        {
            StatusText.Text = "PowerShell is still starting, try again in a moment.";
            return false;
        }
        if (s.IsBusy)
        {
            StatusText.Text = "A script is already running. Stop it first (Ctrl+Break).";
            return false;
        }

        Drain();
        // Like the ISE: the command goes on the waiting prompt line.
        var prompt = PromptFor(s);
        bool onPrompt = _console.TakeIdlePrompt(prompt);
        if (!onPrompt) _console.EnsureNewLine();
        var lines = echo.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
            _console.Append((i > 0 ? ">> " : onPrompt ? "" : prompt) + lines[i], true, OutputConsole.EchoBrush);
        ScrollConsoleToEnd();

        if (string.IsNullOrWhiteSpace(code)) { ShowIdlePrompt(); return true; }
        _runStart = DateTime.UtcNow;
        _runLabel = RunLabelFor(echo);
        _lastOutput = DateTime.UtcNow;
        _quietHintShown = false;
        return s.Run(code, OutputWidthInChars());
    }

    private void ScrollConsoleToEnd() => OutputEditor.ScrollToEnd();

    private static string PromptFor(PowerShellSession s) => $"PS {s.Location}> ";

    /// <summary>When nothing is running, ends the console with the prompt, like the ISE.</summary>
    private void ShowIdlePrompt()
    {
        if (_session is not { IsReady: true, IsBusy: false } s) return;
        _console.ShowIdlePrompt(PromptFor(s));
        ScrollConsoleToEnd();
    }

    private int OutputWidthInChars()
    {
        var typeface = new Typeface(OutputEditor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(new string('M', 20), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, OutputEditor.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double charWidth = ft.WidthIncludingTrailingWhitespace / 20;
        double available = OutputEditor.ActualWidth - SystemParameters.VerticalScrollBarWidth - 16;
        return Math.Clamp((int)(available / charWidth), 40, 1000);
    }

    private static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";

    // ------------------------------------------------------------------ run commands

    private void RunScript()
    {
        var tab = CurrentTab;
        if (tab == null) return;
        if (tab.FilePath != null)
        {
            if (tab.IsDirty && !Save(tab)) return;
            Execute(". " + PsQuote(tab.FilePath), tab.FilePath);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(tab.Editor.Text)) return;
            Execute(tab.Editor.Text, tab.Title);
        }
    }

    private void RunSelection()
    {
        var tab = CurrentTab;
        if (tab == null) return;
        string code = tab.Editor.SelectedText;
        if (string.IsNullOrEmpty(code))
        {
            // Like the ISE: with nothing selected, run the current line.
            var line = tab.Editor.Document.GetLineByNumber(tab.Editor.TextArea.Caret.Line);
            code = tab.Editor.Document.GetText(line);
        }
        if (string.IsNullOrWhiteSpace(code)) return;
        Execute(code, code);
    }

    private void StopScript()
    {
        if (_session is { IsBusy: true })
        {
            StatusText.Text = "Stopping...";
            _session.Stop();
        }
    }

    private void ClearConsole()
    {
        Drain();
        _console.Clear();
        ShowIdlePrompt();
    }

    // ------------------------------------------------------------------ tabs and files

    private ScriptTab NewTab(string? untitledName = null)
    {
        var tab = new ScriptTab(_fontSize, BuildEditorContextMenu(), untitledName);
        tab.CloseRequested += t => CloseTab(t);
        tab.StateChanged += _ => { UpdateTitle(); _recoveryPending = true; };
        tab.TextChanged += _ => _recoveryPending = true;
        tab.Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaret();
        tab.Editor.PreviewMouseWheel += Zoom_MouseWheel;
        AttachEditingHelp(tab);
        Tabs.Items.Add(tab.TabItem);
        Tabs.SelectedItem = tab.TabItem;
        FocusEditor();
        return tab;
    }

    private ContextMenu BuildEditorContextMenu()
    {
        var menu = new ContextMenu();
        void Add(string header, ICommand? cmd, string gesture, RoutedEventHandler? click = null)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            if (cmd != null) item.Command = cmd;
            if (click != null) item.Click += click;
            menu.Items.Add(item);
        }
        Add("Run _Selection", null, "F8", RunSelection_Click);
        Add("Co_mment / Uncomment", null, "Ctrl+/", ToggleComment_Click);
        menu.Items.Add(new Separator());
        Add("Cu_t", ApplicationCommands.Cut, "Ctrl+X");
        Add("_Copy", ApplicationCommands.Copy, "Ctrl+C");
        Add("_Paste", ApplicationCommands.Paste, "Ctrl+V");
        menu.Items.Add(new Separator());
        Add("Select _All", ApplicationCommands.SelectAll, "Ctrl+A");
        Add("_Undo", ApplicationCommands.Undo, "Ctrl+Z");
        Add("_Redo", ApplicationCommands.Redo, "Ctrl+Y");
        return menu;
    }

    private void OpenFile(string path, bool quiet = false, bool recent = true)
    {
        var full = Path.GetFullPath(path);
        var existing = AllTabs.FirstOrDefault(t => string.Equals(t.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            Tabs.SelectedItem = existing.TabItem;
            if (recent) AddRecentFile(full);
            return;
        }
        try
        {
            // Reuse an empty, untouched Untitled tab.
            var cur = CurrentTab;
            var tab = cur != null && cur.FilePath == null && !cur.IsDirty && cur.Editor.Document.TextLength == 0 ? cur : NewTab();
            tab.Load(full);
            if (recent) AddRecentFile(full);
            Tabs.SelectedItem = tab.TabItem;
            UpdateTitle();
        }
        catch (Exception ex)
        {
            if (!quiet) MessageBox.Show(this, $"Could not open {full}:\n{ex.Message}", "Open", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool Save(ScriptTab tab)
    {
        if (tab.FilePath == null) return SaveAs(tab);
        try
        {
            tab.SaveTo(tab.FilePath);
            StatusText.Text = $"Saved {tab.FilePath}";
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save {tab.FilePath}:\n{ex.Message}", "Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private bool SaveAs(ScriptTab tab)
    {
        var dlg = new SaveFileDialog
        {
            Filter = FileFilter,
            FileName = tab.Title,
            DefaultExt = ".ps1",
            AddExtension = true,
        };
        if (tab.FilePath != null) dlg.InitialDirectory = Path.GetDirectoryName(tab.FilePath);
        if (dlg.ShowDialog(this) != true) return false;
        try
        {
            tab.SaveTo(dlg.FileName);
            AddRecentFile(tab.FilePath!);
            StatusText.Text = $"Saved {tab.FilePath}";
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save {dlg.FileName}:\n{ex.Message}", "Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>Asks about unsaved changes. Returns false if the user cancelled.</summary>
    private bool ConfirmDiscard(ScriptTab tab)
    {
        if (!tab.IsDirty) return true;
        Tabs.SelectedItem = tab.TabItem;
        var r = MessageBox.Show(this, $"Save changes to {tab.Title}?", "PowerShell 7 ISE",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => Save(tab),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void CloseTab(ScriptTab tab)
    {
        if (!ConfirmDiscard(tab)) return;
        Tabs.Items.Remove(tab.TabItem);
        _recoveryPending = true;
        if (Tabs.Items.Count == 0) NewTab();
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        var tab = CurrentTab;
        var app = AppInfo.DisplayName;
        Title = tab == null ? app : $"{tab.Title}{(tab.IsDirty ? " *" : "")} - {app}";
        UpdateCaret();
    }

    private void UpdateCaret()
    {
        var tab = CurrentTab;
        if (tab == null) return;
        var c = tab.Editor.TextArea.Caret;
        CaretText.Text = $"Ln {c.Line}, Col {c.Column}";
    }

    private void FocusEditor()
    {
        var tab = CurrentTab;
        if (tab != null)
            Dispatcher.BeginInvoke(() => tab.Editor.TextArea.Focus(), DispatcherPriority.Input);
    }

    // ------------------------------------------------------------------ zoom

    private void SetFontSize(double size)
    {
        _fontSize = Math.Clamp(size, 8, 40);
        ApplyFontSize();
    }

    private void ApplyFontSize()
    {
        foreach (var t in AllTabs) t.Editor.FontSize = _fontSize;
        OutputEditor.FontSize = _fontSize;
        CommandBox.FontSize = _fontSize;
        PromptText.FontSize = _fontSize;
    }

    private void Zoom_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetFontSize(_fontSize + (e.Delta > 0 ? 1 : -1));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keyboard

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = mods == ModifierKeys.Control;
        bool ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);

        if (key == Key.F5 && mods == ModifierKeys.None) RunScript();
        else if (key == Key.F8 && mods == ModifierKeys.None) RunSelection();
        else if (key == Key.Cancel || (key == Key.Pause && ctrl)) StopScript();
        else if (ctrl && key == Key.N) NewTab();
        else if (ctrl && key == Key.O) Open_Click(this, e);
        else if (ctrl && key == Key.S) { if (CurrentTab is { } t) Save(t); }
        else if (ctrlShift && key == Key.S) { if (CurrentTab is { } t) SaveAs(t); }
        else if (ctrl && (key == Key.W || key == Key.F4)) { if (CurrentTab is { } t) CloseTab(t); }
        else if (ctrl && key == Key.L) ClearConsole();
        else if (ctrl && key == Key.F) FindReplace.Open(replace: false);
        else if (ctrl && key == Key.H) FindReplace.Open(replace: true);
        else if (key == Key.F3 && (mods is ModifierKeys.None or ModifierKeys.Shift)) FindAgain(forward: mods == ModifierKeys.None);
        else if (ctrl && (key is Key.OemQuestion or Key.Divide) && CurrentTab?.Editor.IsKeyboardFocusWithin == true) ToggleComment();
        else if (key == Key.Escape && mods == ModifierKeys.None && FindReplace.IsOpen && !_completion.IsOpen &&
                 CurrentTab?.Editor.IsKeyboardFocusWithin == true) FindReplace.Close();
        else if (ctrl && key == Key.G) GoToLine_Click(this, e);
        else if (ctrl && (key == Key.OemPlus || key == Key.Add)) SetFontSize(_fontSize + 1);
        else if (ctrl && (key == Key.OemMinus || key == Key.Subtract)) SetFontSize(_fontSize - 1);
        else if (ctrl && (key == Key.D0 || key == Key.NumPad0)) SetFontSize(DefaultFontSize);
        else return;
        e.Handled = true;
    }

    private void CommandBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_commandTarget != null && HandleCompletionKey(_commandTarget, e))
        {
            e.Handled = true;
            return;
        }

        // While a script runs, the box sends answers to whatever program is waiting for input.
        if (_session is { IsBusy: true, IsReady: true } s)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                s.SendConsoleInput(CommandBox.Text.Replace("\r\n", "\r").Replace('\n', '\r') + "\r");
                CommandBox.Clear();
                _consoleLineOpen = false;
                _lastOutput = DateTime.UtcNow;
                return;
            }
            if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                s.SendConsoleInput("\u001A\r"); // Ctrl+Z, Enter: end of input for console programs
                return;
            }
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            var text = CommandBox.Text;
            if (_session is not { IsReady: true, IsBusy: false })
            {
                Execute(text, text); // shows the reason in the status bar
                return;
            }
            if (!string.IsNullOrWhiteSpace(text)) RememberCommand(text);
            _historyIndex = _history.Count;
            CommandBox.Clear();
            if (text.Trim() is "cls" or "clear" or "Clear-Host")
            {
                ClearConsole();
                return;
            }
            Execute(text, text);
        }
        else if (e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.None &&
                 CommandBox.GetLineIndexFromCharacterIndex(CommandBox.CaretIndex) == 0 && _history.Count > 0)
        {
            e.Handled = true;
            _historyIndex = Math.Max(0, _historyIndex - 1);
            CommandBox.Text = _history[_historyIndex];
            CommandBox.CaretIndex = CommandBox.Text.Length;
        }
        else if (e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None &&
                 CommandBox.GetLineIndexFromCharacterIndex(CommandBox.CaretIndex) >= CommandBox.LineCount - 1)
        {
            e.Handled = true;
            _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
            CommandBox.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
            CommandBox.CaretIndex = CommandBox.Text.Length;
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CommandBox.Clear();
            _historyIndex = _history.Count;
        }
    }

    // ------------------------------------------------------------------ drag & drop

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files.Where(File.Exists)) OpenFile(f);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ window lifetime

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_skipSaveCheck)
        {
            foreach (var tab in AllTabs.ToList())
            {
                if (!ConfirmDiscard(tab))
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        _settings.RecentFiles = Settings.Load().RecentFiles; // other windows may have added some
        _settings.FontSize = _fontSize;
        _settings.OpenFiles = AllTabs.Where(t => t.FilePath != null).Select(t => t.FilePath!).ToList();
        _settings.Maximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.Left = bounds.Left;
        _settings.Top = bounds.Top;
        _settings.Width = bounds.Width;
        _settings.Height = bounds.Height;
        _settings.Save();

        // After a normal close everything has been saved or discarded. Otherwise (an update, or Windows
        // shutting down) keep the tabs for next time. Must come before the relaunch below.
        if (_skipSaveCheck) _recovery.Save(SnapshotTabs());
        _recovery.Close(keep: _skipSaveCheck);

        _drainTimer.Stop();
        _runClock.Stop();
        _notifier?.Dispose();
        _session?.Dispose();

        if (_relaunchAfterClose != null)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_relaunchAfterClose) { UseShellExecute = false }); }
            catch (Exception ex)
            {
                MessageBox.Show($"The update was installed, but PowerShell 7 ISE could not be restarted:\n{ex.Message}\n\nPlease start it again.",
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 20 &&
        top >= SystemParameters.VirtualScreenTop - 20 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    // ------------------------------------------------------------------ menu / toolbar handlers

    private void New_Click(object sender, RoutedEventArgs e) => NewTab();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = FileFilter, Multiselect = true };
        if (CurrentTab?.FilePath is { } p) dlg.InitialDirectory = Path.GetDirectoryName(p);
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) OpenFile(f);
        FocusEditor();
    }

    private void Save_Click(object sender, RoutedEventArgs e) { if (CurrentTab is { } t) Save(t); }
    private void SaveAs_Click(object sender, RoutedEventArgs e) { if (CurrentTab is { } t) SaveAs(t); }

    private void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in AllTabs.Where(t => t.IsDirty).ToList())
            if (!Save(t)) break;
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e) { if (CurrentTab is { } t) CloseTab(t); }
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void GoToLine_Click(object sender, RoutedEventArgs e)
    {
        var tab = CurrentTab;
        if (tab == null) return;
        int max = tab.Editor.Document.LineCount;
        var answer = InputDialog.Show(this, "Go to Line", $"Line number (1 - {max}):", false, tab.Editor.TextArea.Caret.Line.ToString());
        if (answer != null && int.TryParse(answer.Trim(), out int line))
        {
            line = Math.Clamp(line, 1, max);
            tab.Editor.TextArea.Caret.Line = line;
            tab.Editor.TextArea.Caret.Column = 1;
            tab.Editor.ScrollToLine(line);
            FocusEditor();
        }
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<AppTheme>(tag, out var theme))
        {
            _settings.Theme = theme;
            _settings.Save();
            Theme.Apply(theme);
        }
        UpdateThemeMenu();
    }

    private void OnThemeChanged()
    {
        foreach (var t in AllTabs) t.ApplyTheme();
        _console.ApplyTheme();
        UpdateThemeMenu();
    }

    private void UpdateThemeMenu()
    {
        ThemeLightItem.IsChecked = Theme.Selected == AppTheme.Light;
        ThemeDarkItem.IsChecked = Theme.Selected == AppTheme.Dark;
        ThemeSystemItem.IsChecked = Theme.Selected == AppTheme.System;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetFontSize(_fontSize + 1);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetFontSize(_fontSize - 1);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetFontSize(DefaultFontSize);

    private void Run_Click(object sender, RoutedEventArgs e) => RunScript();
    private void RunSelection_Click(object sender, RoutedEventArgs e) => RunSelection();
    private void Stop_Click(object sender, RoutedEventArgs e) => StopScript();
    private void ClearConsole_Click(object sender, RoutedEventArgs e) => ClearConsole();

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) { StartSession(); return; }
        Drain();
        _console.EnsureNewLine();
        _console.Append("Restarting PowerShell (variables and functions are cleared)...", true, OutputConsole.InfoBrush);
        _session.Restart();
    }

    private void ChoosePwsh_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the PowerShell 7 program (pwsh.exe)",
            Filter = "PowerShell (pwsh.exe)|pwsh.exe|Programs (*.exe)|*.exe",
        };
        if (_session?.PwshPath is { } cur && File.Exists(cur)) dlg.InitialDirectory = Path.GetDirectoryName(cur);
        if (dlg.ShowDialog(this) != true) return;

        var ver = PowerShellSession.ProbeVersion(dlg.FileName);
        if (ver == null)
        {
            MessageBox.Show(this, $"{dlg.FileName} doesn't look like PowerShell 7 or later.", "Choose PowerShell",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _settings.PwshPath = dlg.FileName;
        _settings.Save();
        SwitchPowerShell($"Switching to PowerShell {ver.Value.version} ({dlg.FileName})...");
    }

    private void UseNewestPwsh_Click(object sender, RoutedEventArgs e)
    {
        _settings.PwshPath = null;
        _settings.Save();
        SwitchPowerShell("Switching to the newest installed PowerShell...");
    }

    private void SwitchPowerShell(string message)
    {
        Drain();
        _console.EnsureNewLine();
        _console.Append(message + " (variables and functions are cleared)", true, OutputConsole.InfoBrush);
        _session?.Dispose();
        _session = null;
        UpdateState();
        StartSession();
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var s = _session;
        MessageBox.Show(this,
            $"{AppInfo.DisplayName}\n\nA lightweight script editor for PowerShell 7.\n{AppInfo.RepoUrl}\n\n" +
            $"PowerShell: {s?.Version ?? "not running"}\n{s?.PwshPath}\n\n" +
            $"Settings: {Settings.FilePath}",
            "About", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs) return;
        _recoveryPending = true;
        _completion.Close();
        UpdateErrorCount();
        FindReplace.Attach(CurrentTab?.Editor);
        UpdateTitle();
        FocusEditor();
    }
}
