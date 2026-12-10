using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PS7ISE;

/// <summary>
/// Starts a process whose console is a Windows pseudo console (ConPTY) owned by this app,
/// with its standard output and error on ordinary pipes.
///
/// Normal output keeps flowing through the pipes. Anything the process, or a program it
/// starts, writes straight to the console (for example pscp/ssh host-key and password
/// questions) comes out of <see cref="ConsoleOutput"/> as it happens, and text written
/// to <see cref="ConsoleInput"/> arrives as keystrokes, so those questions can be answered.
/// </summary>
public sealed class PseudoConsoleProcess : IDisposable
{
    public Process Process { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }
    /// <summary>What was written to the console, as UTF-8 text with VT escape sequences.</summary>
    public Stream ConsoleOutput { get; }
    /// <summary>Keystrokes for the console (UTF-8; "\r" is Enter).</summary>
    public Stream ConsoleInput { get; }

    private IntPtr _hpc;

    private PseudoConsoleProcess(Process process, StreamReader stdout, StreamReader stderr,
        Stream conOut, Stream conIn, IntPtr hpc)
    {
        Process = process;
        StandardOutput = stdout;
        StandardError = stderr;
        ConsoleOutput = conOut;
        ConsoleInput = conIn;
        _hpc = hpc;
    }

    public static PseudoConsoleProcess Start(string exe, string arguments, string workingDirectory,
        IDictionary<string, string> extraEnvironment, short columns, short rows, Encoding pipeEncoding,
        bool consoleInput = true)
    {
        var toClose = new List<SafeFileHandle>();
        IntPtr hpc = IntPtr.Zero, attrList = IntPtr.Zero, env = IntPtr.Zero;
        bool ok = false;
        try
        {
            // Console pipes (not inheritable; ConPTY keeps its own copies).
            Check(CreatePipe(out var conInRead, out var conInWrite, IntPtr.Zero, 0));
            Check(CreatePipe(out var conOutRead, out var conOutWrite, IntPtr.Zero, 0));
            toClose.Add(conInRead); toClose.Add(conOutWrite);
            int hr = CreatePseudoConsole(new Coord { X = columns, Y = rows }, conInRead, conOutWrite, 0, out hpc);
            if (hr != 0) throw new Win32Exception(hr, "Could not create a pseudo console.");

            // Standard pipes: the child's ends are inheritable, ours are not.
            var sa = new SecurityAttributes { nLength = Marshal.SizeOf<SecurityAttributes>(), bInheritHandle = 1 };
            Check(CreatePipe(out var inRead, out var inWrite, ref sa, 0));
            Check(CreatePipe(out var outRead, out var outWrite, ref sa, 0));
            Check(CreatePipe(out var errRead, out var errWrite, ref sa, 0));
            toClose.Add(inRead); toClose.Add(outWrite); toClose.Add(errWrite);
            toClose.Add(inWrite); // closing it leaves the child an empty, finished stdin
            SetHandleInformation(outRead, HandleFlagInherit, 0);
            SetHandleInformation(errRead, HandleFlagInherit, 0);

            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrList = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attrList, 1, 0, ref size));
            Check(UpdateProcThreadAttribute(attrList, 0, (IntPtr)ProcThreadAttributePseudoConsole,
                hpc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero));

            var si = new StartupInfoEx();
            si.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            si.StartupInfo.dwFlags = StartfUseStdHandles;
            // No stdin handle: the child then reads from the console, so answers typed in the app reach it.
            si.StartupInfo.hStdInput = consoleInput ? IntPtr.Zero : inRead.DangerousGetHandle();
            si.StartupInfo.hStdOutput = outWrite.DangerousGetHandle();
            si.StartupInfo.hStdError = errWrite.DangerousGetHandle();
            si.lpAttributeList = attrList;

            env = BuildEnvironment(extraEnvironment);
            var cmdLine = new StringBuilder($"\"{exe}\" {arguments}");
            if (!CreateProcess(null, cmdLine, IntPtr.Zero, IntPtr.Zero, true,
                    ExtendedStartupInfoPresent | CreateUnicodeEnvironment, env, workingDirectory,
                    ref si, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not start {exe}.");

            Process process;
            try { process = Process.GetProcessById(pi.dwProcessId); }
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }

            var result = new PseudoConsoleProcess(process,
                new StreamReader(new FileStream(outRead, FileAccess.Read, 4096, false), pipeEncoding),
                new StreamReader(new FileStream(errRead, FileAccess.Read, 4096, false), pipeEncoding),
                new FileStream(conOutRead, FileAccess.Read, 4096, false),
                new FileStream(conInWrite, FileAccess.Write, 1, false),
                hpc);
            ok = true;
            return result;
        }
        finally
        {
            foreach (var h in toClose) h.Dispose();
            if (attrList != IntPtr.Zero) { DeleteProcThreadAttributeList(attrList); Marshal.FreeHGlobal(attrList); }
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
            if (!ok && hpc != IntPtr.Zero) ClosePseudoConsole(hpc);
        }
    }

    public void Resize(short columns, short rows)
    {
        if (_hpc != IntPtr.Zero) ResizePseudoConsole(_hpc, new Coord { X = columns, Y = rows });
    }

    /// <summary>Kills the process and everything it started, then closes the console.</summary>
    public void Dispose()
    {
        try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); } catch { }
        var hpc = Interlocked.Exchange(ref _hpc, IntPtr.Zero);
        // ClosePseudoConsole can wait for the output pipe to drain, so never block the caller on it.
        if (hpc != IntPtr.Zero)
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { ClosePseudoConsole(hpc); } catch { }
                try { ConsoleOutput.Dispose(); } catch { }
            });
        try { ConsoleInput.Dispose(); } catch { }
        try { StandardOutput.Dispose(); } catch { }
        try { StandardError.Dispose(); } catch { }
        Process.Dispose();
    }

    private static IntPtr BuildEnvironment(IDictionary<string, string> extra)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var kv in extra) vars[kv.Key] = kv.Value;
        var sb = new StringBuilder();
        foreach (var kv in vars) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // ------------------------------------------------------------------ Win32

    private const int StartfUseStdHandles = 0x100;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const int ProcThreadAttributePseudoConsole = 0x00020016;
    private const uint HandleFlagInherit = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord { public short X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr hpc);

    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr hpc, Coord size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hpc);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value,
        IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory,
        ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
