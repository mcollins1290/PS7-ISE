using System.IO;
using System.Text.Json;

namespace PS7ISE;

/// <summary>One open tab as remembered for recovery. Text is null when there was nothing unsaved.</summary>
public sealed class RecoveredTab
{
    public string? FilePath { get; set; }
    public string? UntitledName { get; set; }
    public string? Text { get; set; }
    public int Caret { get; set; }
    public bool Selected { get; set; }
    /// <summary>The file's timestamp when it was opened or last saved, to notice changes made elsewhere.</summary>
    public DateTime? DiskTime { get; set; }
}

/// <summary>
/// Keeps a copy of this window's open tabs on disk, so unsaved work survives a crash, a Windows
/// restart or an update. Each running window has its own file plus a lock file that Windows
/// releases when the process ends; a file nobody has locked was left behind and can be restored.
/// </summary>
public sealed class RecoveryStore
{
    private static string Folder => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "recovery");

    private readonly object _sync = new();
    private readonly string _file = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".json");
    private readonly List<(string File, FileStream Lock)> _adopted = new();
    private FileStream? _lock;
    private bool _closed;
    private int _nextSequence, _written;

    private static string LockFor(string file) => Path.ChangeExtension(file, ".lock");

    private static FileStream OpenLock(string file) =>
        new(LockFor(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    /// <summary>Returns tabs left behind by windows that didn't close normally.</summary>
    public List<RecoveredTab> TakeLeftovers()
    {
        var tabs = new List<RecoveredTab>();
        string[] files;
        try { files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.json") : []; }
        catch { return tabs; }

        foreach (var file in files)
        {
            FileStream fileLock;
            try { fileLock = OpenLock(file); }
            catch { continue; } // in use by another running window
            try
            {
                tabs.AddRange(JsonSerializer.Deserialize<List<RecoveredTab>>(File.ReadAllText(file)) ?? new());
                // Deleted only once this window has saved its own copy of these tabs.
                _adopted.Add((file, fileLock));
            }
            catch
            {
                fileLock.Dispose(); // unreadable: set it aside rather than deleting it
                try { File.Move(file, file + ".bad", true); } catch { }
            }
        }
        return tabs;
    }

    /// <summary>Saves in the background; returns false if it couldn't be written.</summary>
    public Task<bool> SaveAsync(List<RecoveredTab> tabs)
    {
        int sequence = ++_nextSequence;
        return Task.Run(() => Write(tabs, sequence));
    }

    public bool Save(List<RecoveredTab> tabs) => Write(tabs, ++_nextSequence);

    private bool Write(List<RecoveredTab> tabs, int sequence)
    {
        lock (_sync)
        {
            if (_closed || sequence < _written) return true; // a newer copy is already saved
            try
            {
                Directory.CreateDirectory(Folder);
                _lock ??= OpenLock(_file);
                var temp = _file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(tabs));
                File.Move(temp, _file, true);
                _written = sequence;
            }
            catch { return false; }

            foreach (var (file, fileLock) in _adopted)
            {
                try { File.Delete(file); } catch { }
                fileLock.Dispose();
            }
            _adopted.Clear();
            return true;
        }
    }

    /// <summary>Call when the window closes. Keep the copy for next time, or delete it after a normal close.</summary>
    public void Close(bool keep)
    {
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
            if (!keep) try { File.Delete(_file); } catch { }
            _lock?.Dispose();
            foreach (var (_, fileLock) in _adopted) fileLock.Dispose();
        }
    }
}
