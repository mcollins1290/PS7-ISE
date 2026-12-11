using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PS7ISE;

// Unsaved tab recovery.
public partial class MainWindow
{
    private readonly RecoveryStore _recovery = new();
    private bool _recoveryPending;
    private bool _recoveryWarned;
    private string? _recoveryNotice;

    private void StartRecovery()
    {
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) =>
        {
            if (!_recoveryPending) return;
            _recoveryPending = false;
            if (await _recovery.SaveAsync(SnapshotTabs()) || _recoveryWarned) return;
            _recoveryWarned = true;
            StatusText.Text = "Warning: unsaved tabs can't be backed up (the settings folder isn't writable).";
        }, Dispatcher);
        timer.Start();

        // Windows is shutting down or restarting: keep the tabs instead of holding it up with questions.
        Application.Current.SessionEnding += (_, _) =>
        {
            if (_recovery.Save(SnapshotTabs())) _skipSaveCheck = true;
        };
    }

    private List<RecoveredTab> SnapshotTabs() => AllTabs
        .Where(t => t.FilePath != null || t.IsDirty)
        .Select(t => new RecoveredTab
        {
            FilePath = t.FilePath,
            UntitledName = t.UntitledName,
            Text = t.IsDirty ? t.Editor.Text : null,
            Caret = t.Editor.CaretOffset,
            Selected = t == CurrentTab,
            DiskTime = t.DiskTime,
        }).ToList();

    /// <summary>Reopens tabs left over from a window that didn't close normally. Returns false if there were none.</summary>
    private bool RestoreTabs()
    {
        var saved = _recovery.TakeLeftovers();
        if (saved.Count == 0) return false;

        ScriptTab? selected = null;
        int unsaved = 0;
        var changed = new List<string>();
        foreach (var r in saved)
        {
            var open = r.FilePath == null ? null
                : AllTabs.FirstOrDefault(t => string.Equals(t.FilePath, r.FilePath, StringComparison.OrdinalIgnoreCase));
            if (r.Text == null && (open != null || !File.Exists(r.FilePath))) continue;

            ScriptTab? tab = null;
            try
            {
                tab = NewTab(r.FilePath == null ? r.UntitledName : null);
                // A second unsaved version of the same file comes back as an untitled tab.
                tab.Restore(open == null ? r.FilePath : null, r.Text);
                tab.Editor.CaretOffset = Math.Clamp(r.Caret, 0, tab.Editor.Document.TextLength);
            }
            catch
            {
                if (r.Text == null && tab != null) { Tabs.Items.Remove(tab.TabItem); continue; }
            }
            if (tab == null) continue;
            if (tab.IsDirty) unsaved++;
            if (tab.IsDirty && tab.FilePath != null && r.DiskTime != tab.DiskTime) changed.Add(tab.Title);
            if (r.Selected) selected = tab;
        }
        if (selected != null) Tabs.SelectedItem = selected.TabItem;
        _recoveryPending = true;

        if (unsaved > 0)
        {
            _recoveryNotice = unsaved == 1 ? "Restored 1 unsaved tab." : $"Restored {unsaved} unsaved tabs.";
            if (changed.Count > 0)
                _recoveryNotice += $" Changed on disk since: {string.Join(", ", changed)}. Saving or running these will replace the newer file.";
        }
        return Tabs.Items.Count > 0;
    }
}
