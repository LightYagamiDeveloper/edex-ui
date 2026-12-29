// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Edex.Core.Pty;

internal sealed partial class UnixPty : IPtyConnection
{
    private readonly int _pid;
    private readonly int _master;
    private readonly FileStream _output;
    private readonly FileStream _input;
    private int _disposed;

    public int ProcessId => _pid;
    public Stream Output => _output;
    public Stream Input => _input;
    public int? ExitCode { get; private set; }
    public event EventHandler<int>? Exited;

    private UnixPty(int pid, int master)
    {
        _pid = pid;
        _master = master;
        _output = new FileStream(new SafeFileHandle((IntPtr)master, ownsHandle: true), FileAccess.Read, 1, false);
        _input = new FileStream(new SafeFileHandle((IntPtr)Dup(master), ownsHandle: true), FileAccess.Write, 1, false);

        var waiter = new Thread(() =>
        {
            int status;
            bool interrupted;
            do
            {
                interrupted = WaitPid(_pid, out status, 0) == -1 && Marshal.GetLastPInvokeError() == EINTR;
            }
            while (interrupted);
            int code = (status & 0x7f) == 0 ? (status >> 8) & 0xff : 128 + (status & 0x7f);
            ExitCode = code;
            Exited?.Invoke(this, code);
        })
        { IsBackground = true, Name = "pty-exit-watcher" };
        waiter.Start();
    }

    internal static UnixPty Spawn(PtyOptions options)
    {
        string executable = ResolveExecutable(options.Shell);
        string cwd = ResolveWorkingDirectory(options.WorkingDirectory);
        var allocations = new List<IntPtr>();
        IntPtr path = AllocString(allocations, executable);
        IntPtr argv = AllocStringArray(allocations, new[] { executable }.Concat(options.Args));
        IntPtr envp = AllocStringArray(allocations, PtyFactory.BuildEnvironment(options.Environment).Select(e => $"{e.Key}={e.Value}"));
        IntPtr dir = AllocString(allocations, cwd);
        var size = new WinSize { Rows = (ushort)Math.Max(2, options.Rows), Columns = (ushort)Math.Max(2, options.Columns) };

        Marshal.PrelinkAll(typeof(UnixPty));
        int pid = ForkPty(out int master, IntPtr.Zero, IntPtr.Zero, ref size);
        if (pid == 0)
        {
            Exit(ChDir(dir) == 0 && ExecVe(path, argv, envp) == 0 ? 0 : ChildFailed);
        }

        int error = Marshal.GetLastPInvokeError();
        FreeAllocations(allocations);

        if (pid < 0)
        {
            throw new IOException($"forkpty failed (errno {error})");
        }

        return new UnixPty(pid, master);
    }

    private static string ResolveWorkingDirectory(string? workingDirectory)
    {
        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
        {
            return workingDirectory;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static IntPtr AllocString(List<IntPtr> allocations, string value)
    {
        var p = Marshal.StringToHGlobalAnsi(value);
        allocations.Add(p);
        return p;
    }

    private static IntPtr AllocStringArray(List<IntPtr> allocations, IEnumerable<string> items)
    {
        var pointers = items.Select(item => AllocString(allocations, item)).Append(IntPtr.Zero).ToArray();
        var block = Marshal.AllocHGlobal(IntPtr.Size * pointers.Length);
        for (int i = 0; i < pointers.Length; i++)
        {
            Marshal.WriteIntPtr(block, i * IntPtr.Size, pointers[i]);
        }

        allocations.Add(block);
        return block;
    }

    private static void FreeAllocations(List<IntPtr> allocations)
    {
        foreach (var p in allocations)
        {
            Marshal.FreeHGlobal(p);
        }
    }

    internal static string ResolveExecutable(string shell) =>
        ResolveExecutable(shell, Environment.GetEnvironmentVariable("PATH"));

    internal static string ResolveExecutable(string shell, string? searchPath)
    {
        if (shell.Contains('/'))
        {
            return shell;
        }

        foreach (var dir in (searchPath ?? "/usr/bin:/bin").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, shell);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return shell;
    }

    public void Resize(int columns, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var size = new WinSize { Rows = (ushort)Math.Max(2, rows), Columns = (ushort)Math.Max(2, columns) };
        _ = Ioctl(_master, OperatingSystem.IsMacOS() ? TiocswinszMac : TiocswinszLinux, ref size);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ = Kill(_pid, SIGHUP);
        DisposeQuietly(_input);
        DisposeQuietly(_output);
    }

    private static void DisposeQuietly(Stream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (IOException e)
        {
            Trace.TraceWarning($"UnixPty: chiusura dello stream fallita: {e.Message}");
        }
    }

    private const int SIGHUP = 1;
    private const int EINTR = 4;
    private const int ChildFailed = 127;
    private const nuint TiocswinszLinux = 0x5414;
    private const nuint TiocswinszMac = 0x80087467;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize : IEquatable<WinSize>
    {
        public ushort Rows, Columns, XPixels, YPixels;

        public readonly bool Equals(WinSize other) =>
            Rows == other.Rows && Columns == other.Columns && XPixels == other.XPixels && YPixels == other.YPixels;

        public override readonly bool Equals(object? obj) => obj is WinSize other && Equals(other);

        public override readonly int GetHashCode() => HashCode.Combine(Rows, Columns, XPixels, YPixels);
    }

    [LibraryImport("libc", EntryPoint = "forkpty", SetLastError = true)]
    private static partial int ForkPty(out int master, IntPtr name, IntPtr termios, ref WinSize size);

    [LibraryImport("libc", EntryPoint = "chdir")]
    private static partial int ChDir(IntPtr path);

    [LibraryImport("libc", EntryPoint = "execve")]
    private static partial int ExecVe(IntPtr path, IntPtr argv, IntPtr envp);

    [LibraryImport("libc", EntryPoint = "_exit")]
    private static partial void Exit(int status);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(int fd, UIntPtr request, ref WinSize size);

    [LibraryImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    private static partial int WaitPid(int pid, out int status, int options);

    [LibraryImport("libc", EntryPoint = "dup", SetLastError = true)]
    private static partial int Dup(int fd);

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int signal);
}
