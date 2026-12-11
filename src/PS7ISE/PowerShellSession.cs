using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace PS7ISE;

public enum OutputKind { Output, Error, Warning, Verbose, Debug, Host, Echo, Info }

/// <summary>
/// Runs a long-lived pwsh.exe process and talks to it using the protocol defined in
/// Bootstrap.ps1: messages go in over a private named pipe and results come back on stdout.
/// pwsh's console is a pseudo console owned by this app, so questions that programs write
/// straight to the console (ssh/pscp host keys, passwords, "Press any key") show up through
/// <see cref="ConsoleText"/> and can be answered with <see cref="SendConsoleInput"/>.
/// Events are raised on background threads.
/// </summary>
public sealed class PowerShellSession : IDisposable
{
    private const char Marker = '\u001F';
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private PseudoConsoleProcess? _process;
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _pipeWriter;
    private Task? _pipeConnected;
    private int _generation;
    private readonly object _sync = new();
    private System.Threading.Timer? _stopTimer;

    public string PwshPath { get; }
    public string? Version { get; private set; }
    public string Location { get; private set; } = "";
    public bool IsBusy { get; private set; }
    public bool IsReady { get; private set; }

    /// <summary>kind, text, newline, Write-Host colour name (or null)</summary>
    public event Action<OutputKind, string, bool, string?>? Output;
    public event Action? ClearRequested;
    /// <summary>Text written straight to the console (already converted to plain text; may end mid-line).</summary>
    public event Action<string>? ConsoleText;
    /// <summary>prompt, mask input</summary>
    public event Action<string, bool>? InputRequested;
    public event Action? StateChanged;
    /// <summary>A run (or the startup profile run) finished; raised after all of its output.</summary>
    public event Action? RunFinished;
    /// <summary>The answer to <see cref="CheckSyntax"/>: its id, and the errors found.</summary>
    public event Action<int, List<SyntaxError>>? SyntaxChecked;

    private TaskCompletionSource<CompletionResult?>? _completion;
    private int _completionId;

    public PowerShellSession(string pwshPath) => PwshPath = pwshPath;

    public void Start()
    {
        string bootstrap;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PS7ISE.Bootstrap.ps1")!)
        using (var r = new StreamReader(s))
            bootstrap = r.ReadToEnd();
        // The bootstrap is too long for the command line (32,767 characters), so it goes in an environment
        // variable and the command line only has a short loader for it.
        const string loader = "$__iseBoot = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:PS7ISE_BOOTSTRAP)); " +
                              "Remove-Item Env:\\PS7ISE_BOOTSTRAP; . ([scriptblock]::Create($__iseBoot))";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(loader));

        // Private pipe for window -> pwsh messages. CurrentUserOnly limits it to this Windows user.
        var pipeName = $"PS7ISE-{Environment.ProcessId}-{Guid.NewGuid():N}";
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var env = new Dictionary<string, string> 
        {
            ["PS7ISE_PIPE"] = pipeName,
            ["PS7ISE_BOOTSTRAP"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(bootstrap)),
        };

        int gen;
        PseudoConsoleProcess p;
        lock (_sync)
        {
            gen = ++_generation;
            _completion?.TrySetResult(null);
            IsReady = false;
            IsBusy = true; // busy until the profile run finishes
            _pipe = pipe;
            _pipeWriter = null; // created once pwsh has connected (see Send)
            _pipeConnected = pipe.WaitForConnectionAsync();
            try
            {
                p = PseudoConsoleProcess.Start(PwshPath, $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), env,
                    ConsoleColumns, ConsoleRows, Utf8NoBom);
            }
            catch
            {
                pipe.Dispose();
                _pipe = null;
                _pipeConnected = null;
                IsBusy = false;
                throw;
            }
            _process = p;
        }
        p.Process.EnableRaisingEvents = true;
        p.Process.Exited += (_, _) => OnExited(gen); // also fires at once if it has already exited
        StateChanged?.Invoke();

        new Thread(() => ReadStdout(p, gen)) { IsBackground = true, Name = "pwsh-stdout" }.Start();
        new Thread(() => ReadStderr(p, gen)) { IsBackground = true, Name = "pwsh-stderr" }.Start();
        new Thread(() => ReadConsole(p, gen)) { IsBackground = true, Name = "pwsh-console" }.Start();
    }

    public bool Run(string code, int width)
    {
        lock (_sync)
        {
            if (_process == null || IsBusy) return false;
            IsBusy = true;
            Send($"R {Math.Max(40, width)} {Convert.ToBase64String(Encoding.UTF8.GetBytes(code))}");
        }
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>Asks PowerShell for completions at the caret. Null if it's busy or the request was superseded.</summary>
    public Task<CompletionResult?> CompleteAsync(string text, int caret)
    {
        lock (_sync)
        {
            if (_process == null || !IsReady || IsBusy) return Task.FromResult<CompletionResult?>(null);
            _completion?.TrySetResult(null);
            _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Send($"T {++_completionId} {caret} {Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}");
            return _completion.Task;
        }
    }

    /// <summary>Checks a script for syntax errors without running it. Works while a script is running.</summary>
    public void CheckSyntax(int id, string text)
    {
        lock (_sync)
            if (IsReady) Send($"E {id} {Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}");
    }

    // Replies are "<id>|<base64>"; the decoded text has records split by char 0x1E and fields by 0x1F.
    private static (int Id, string[][] Records) ParseReply(string payload)
    {
        int bar = payload.IndexOf('|');
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(payload[(bar + 1)..]));
        return (int.Parse(payload[..bar]),
            text.Split('\u001E', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('\u001F')).ToArray());
    }

    private void OnCompletionReply(string payload)
    {
        CompletionResult? result = null;
        int id;
        try
        {
            (id, var records) = ParseReply(payload);
            if (records.Length > 0)
                result = new CompletionResult(int.Parse(records[0][0]), int.Parse(records[0][1]),
                    records.Skip(1).Where(r => r.Length == 4).Select(r => new CompletionMatch(r[0], r[1], r[2], r[3])).ToList());
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException) { return; }
        lock (_sync)
            if (id == _completionId) _completion?.TrySetResult(result);
    }

    private void OnSyntaxReply(string payload)
    {
        try
        {
            var (id, records) = ParseReply(payload);
            SyntaxChecked?.Invoke(id, records.Where(r => r.Length == 3)
                .Select(r => new SyntaxError(int.Parse(r[0]), int.Parse(r[1]), r[2])).ToList());
        }
        catch (Exception e) when (e is FormatException or ArgumentException) { }
    }

    /// <summary>Types text into the console, for a program that is waiting for an answer ("\r" is Enter).</summary>
    public void SendConsoleInput(string text)
    {
        PseudoConsoleProcess? p;
        lock (_sync) p = _process;
        if (p == null) return;
        try
        {
            var bytes = Utf8NoBom.GetBytes(text);
            p.ConsoleInput.Write(bytes, 0, bytes.Length);
            p.ConsoleInput.Flush();
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
    }

    public void SendInput(string? text)
    {
        lock (_sync)
            Send(text == null ? "X" : "I " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Asks the script to stop; if it does not stop within a few seconds the session is restarted.</summary>
    public void Stop()
    {
        int gen;
        lock (_sync)
        {
            if (!IsBusy || _process == null) return;
            gen = _generation;
            Send("S");
        }
        _stopTimer?.Dispose();
        _stopTimer = new System.Threading.Timer(_ =>
        {
            bool stuck;
            lock (_sync) stuck = gen == _generation && IsBusy;
            if (stuck)
            {
                Output?.Invoke(OutputKind.Warning, "The script did not respond to Stop. Restarting PowerShell (variables were cleared).", true, null);
                Restart();
            }
        }, null, 3000, Timeout.Infinite);
    }

    public void Restart()
    {
        Kill();
        Start();
    }

    private void Send(string line)
    {
        try
        {
            if (_process == null || _pipe == null || _pipeConnected == null) return;
            // pwsh connects to the pipe as soon as it starts; normally this doesn't wait at all.
            if (!_pipeConnected.Wait(TimeSpan.FromSeconds(15))) return;
            _pipeWriter ??= new StreamWriter(_pipe, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
            _pipeWriter.WriteLine(line);
        }
        catch (IOException) { }
        catch (InvalidOperationException) { } // includes ObjectDisposedException
        catch (AggregateException) { }
    }

    // Programs that format to the console width see this many columns.
    private const short ConsoleColumns = 160;
    private const short ConsoleRows = 50;

    private void ReadConsole(PseudoConsoleProcess p, int gen)
    {
        var filter = new ConsoleTextFilter();
        var buffer = new byte[4096];
        try
        {
            int n;
            while ((n = p.ConsoleOutput.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (gen != _generation) return;
                var text = filter.Feed(buffer, n);
                if (text.Length > 0) ConsoleText?.Invoke(text);
            }
        }
        catch (Exception) { /* process went away */ }
    }

    private void ReadStdout(PseudoConsoleProcess p, int gen)
    {
        try
        {
            string? line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                if (gen != _generation) return;
                HandleLine(line);
            }
        }
        catch (Exception) { /* process went away */ }
    }

    private void ReadStderr(PseudoConsoleProcess p, int gen)
    {
        try
        {
            string? line;
            while ((line = p.StandardError.ReadLine()) != null)
            {
                if (gen != _generation) return;
                Output?.Invoke(OutputKind.Error, line, true, null);
            }
        }
        catch (Exception) { }
    }

    private void HandleLine(string line)
    {
        if (line.Length < 2 || line[0] != Marker)
        {
            Output?.Invoke(OutputKind.Output, line, true, null);
            return;
        }
        string payload = line.Substring(2);
        switch (line[1])
        {
            case 'O': Output?.Invoke(OutputKind.Output, payload, true, null); break;
            case 'E': Output?.Invoke(OutputKind.Error, payload, true, null); break;
            case 'W': Output?.Invoke(OutputKind.Warning, payload, true, null); break;
            case 'V': Output?.Invoke(OutputKind.Verbose, payload, true, null); break;
            case 'G': Output?.Invoke(OutputKind.Debug, payload, true, null); break;
            case 'H':
                {
                    var m = Regex.Match(payload, @"^([^|]*)\|([01])\|(.*)$", RegexOptions.Singleline);
                    if (m.Success)
                        Output?.Invoke(OutputKind.Host, m.Groups[3].Value, m.Groups[2].Value == "0",
                            m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null);
                    else
                        Output?.Invoke(OutputKind.Output, payload, true, null);
                    break;
                }
            case 'P':
                {
                    bool mask = payload.StartsWith('1');
                    string prompt = Encoding.UTF8.GetString(Convert.FromBase64String(payload.Substring(1)));
                    InputRequested?.Invoke(prompt, mask);
                    break;
                }
            case 'T': OnCompletionReply(payload); break;
            case 'X': OnSyntaxReply(payload); break;
            case 'C': ClearRequested?.Invoke(); break;
            case 'Y':
                {
                    int bar = payload.IndexOf('|');
                    Version = bar >= 0 ? payload[..bar] : payload;
                    if (bar >= 0) Location = payload[(bar + 1)..];
                    StateChanged?.Invoke();
                    break;
                }
            case 'D':
                lock (_sync)
                {
                    Location = payload;
                    IsBusy = false;
                    IsReady = true;
                }
                _stopTimer?.Dispose();
                StateChanged?.Invoke();
                RunFinished?.Invoke();
                break;
            default:
                Output?.Invoke(OutputKind.Output, line, true, null);
                break;
        }
    }

    private void OnExited(int gen)
    {
        lock (_sync)
            if (gen != _generation) return; // we killed it on purpose
        Output?.Invoke(OutputKind.Warning, "The PowerShell process exited. Starting a new session.", true, null);
        try { Start(); } catch (Exception ex) { Output?.Invoke(OutputKind.Error, ex.Message, true, null); }
    }

    private void Kill()
    {
        PseudoConsoleProcess? p;
        NamedPipeServerStream? pipe;
        lock (_sync)
        {
            _generation++;
            _completion?.TrySetResult(null);
            p = _process;
            _process = null;
            pipe = _pipe;
            _pipe = null;
            _pipeWriter = null;
            _pipeConnected = null;
            IsBusy = false;
            IsReady = false;
        }
        _stopTimer?.Dispose();
        try { pipe?.Dispose(); } catch { }
        p?.Dispose(); // kills pwsh and everything it started
    }

    public void Dispose() => Kill();

    // ---------------------------------------------------------------- pwsh discovery

    /// <summary>Finds the newest installed PowerShell 7+ (stable releases preferred over previews).</summary>
    public static string? FindLatestPwsh()
    {
        var candidates = new List<string>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            var dir = Path.Combine(root, "PowerShell");
            if (!Directory.Exists(dir)) continue;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var exe = Path.Combine(sub, "pwsh.exe");
                if (File.Exists(exe)) candidates.Add(exe);
            }
        }

        // A copy placed next to this app (handy for the portable build): .\PowerShell\pwsh.exe or .\pwsh\pwsh.exe
        foreach (var sub in new[] { "PowerShell", "pwsh" })
        {
            var exe = Path.Combine(AppContext.BaseDirectory, sub, "pwsh.exe");
            if (File.Exists(exe)) candidates.Add(exe);
        }

        // dotnet global tool
        var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "pwsh.exe");
        if (File.Exists(tool)) candidates.Add(tool);

        // Microsoft Store install (app execution alias)
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "pwsh.exe");
        if (File.Exists(alias)) candidates.Add(alias);

        // Anything else on PATH (dotnet global tool, scoop, etc.)
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var exe = Path.Combine(dir.Trim(), "pwsh.exe");
                if (File.Exists(exe)) candidates.Add(exe);
            }
            catch { }
        }

        var distinct = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var probed = distinct
            .AsParallel()
            .Select(path => (path, ver: ProbeVersion(path)))
            .Where(x => x.ver != null)
            .ToList();

        var best = probed
            .OrderBy(x => x.ver!.Value.preview ? 1 : 0)
            .ThenByDescending(x => x.ver!.Value.version)
            .FirstOrDefault();
        return best.path ?? distinct.FirstOrDefault();
    }

    /// <summary>Runs "pwsh -Version" and returns the version, or null if it isn't PowerShell 7+.</summary>
    public static (Version version, bool preview)? ProbeVersion(string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "-Version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            if (p == null) return null;
            var text = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } }
            var m = Regex.Match(text, @"(\d+)\.(\d+)\.(\d+)(-\S+)?");
            if (!m.Success) return null;
            var v = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
            if (v.Major < 7) return null;
            return (v, m.Groups[4].Success);
        }
        catch { return null; }
    }
}
