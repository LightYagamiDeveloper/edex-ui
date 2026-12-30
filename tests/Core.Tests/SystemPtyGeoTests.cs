// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Text;
using Edex.Core.Files;
using Edex.Core.Geo;
using Edex.Core.Input;
using Edex.Core.Monitoring;
using Edex.Core.Pty;
using Edex.Core.Settings;
using Edex.Core.Terminal;
using Edex.Core.Themes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Edex.Core.Tests;


[TestClass]
public class GeoLocatorTests
{
    private sealed class Routes(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request.RequestUri!.Host));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private const string Good =
        """{"latitude":45.4,"longitude":9.2,"city":"Milano","country":"Italy","country_name":"Italy","ip":"1.2.3.4"}""";

    [TestMethod]
    public async Task FirstServiceWins()
    {
        using var http = new HttpClient(new Routes(_ => Json(Good)));
        var location = await GeoLocator.LocateAsync(http, CancellationToken.None);
        Assert.AreEqual("ipwho.is", location?.Source);
    }

    [TestMethod]
    public async Task FallsBackToSecondService()
    {
        using var http = new HttpClient(
            new Routes(host => host == "ipwho.is" ? Json("""{"success":false}""") : Json(Good)));
        Assert.AreEqual("ipapi.co", (await GeoLocator.LocateAsync(http, CancellationToken.None))?.Source);

        using var broken = new HttpClient(new Routes(host =>
            host == "ipwho.is" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Json(Good)));
        Assert.AreEqual("ipapi.co", (await GeoLocator.LocateAsync(broken, CancellationToken.None))?.Source);
    }

    [TestMethod]
    public async Task ReturnsNullWhenNothingWorks()
    {
        using var http = new HttpClient(new Routes(_ => Json("{")));
        Assert.IsNull(await GeoLocator.LocateAsync(http, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.IsNull(await GeoLocator.LocateAsync(http, cancelled.Token));
    }

    [TestMethod]
    public void ParsersRejectBadData()
    {
        static System.Text.Json.JsonElement P(string json) => System.Text.Json.JsonElement.Parse(json);
        Assert.IsNull(GeoLocator.ParseIpApiCo(P("""{"error":true}""")));
        Assert.IsNull(GeoLocator.ParseIpWhoIs(P("{}")));
        Assert.IsNull(GeoLocator.ParseIpWhoIs(P("""{"latitude":"x","longitude":1}""")));
        Assert.IsNull(GeoLocator.ParseIpWhoIs(P("""{"latitude":95,"longitude":1}""")));
        Assert.IsNull(GeoLocator.ParseIpWhoIs(P("""{"latitude":1,"longitude":181}""")));
        Assert.IsNotNull(GeoLocator.ParseIpWhoIs(P("""{"latitude":1,"longitude":1}""")));
    }
}

[TestClass]
public class PtyExtraTests
{
    public TestContext TestContext { get; set; }

    private sealed class Pipe : Stream
    {
        private readonly System.Collections.Concurrent.BlockingCollection<byte[]> _chunks = [];
        public bool FailReads { get; set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public List<byte> Written { get; } = [];
        public bool FailWrites { get; set; }
        public bool DisposedFailure { get; set; }

        public void Push(string text) => _chunks.Add(Encoding.UTF8.GetBytes(text));
        public void Complete() => _chunks.CompleteAdding();
        public override void Flush()
        {
            // Nessun buffer interno da svuotare: i dati sono già nel buffer bloccante.
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (FailReads)
            {
                throw new IOException("eio");
            }

            ObjectDisposedException.ThrowIf(DisposedFailure, this);
            if (!_chunks.TryTake(out var chunk, Timeout.Infinite))
            {
                return 0;
            }

            chunk.CopyTo(buffer, offset);
            return chunk.Length;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _ = offset;
            _ = origin;
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            _ = value;
            throw new NotSupportedException();
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (FailWrites)
            {
                throw new IOException("closed");
            }

            Written.AddRange(buffer.AsSpan(offset, count).ToArray());
        }
    }

    private sealed class FakePty(int? exitCode = null) : IPtyConnection
    {
        public Pipe Out { get; } = new();
        public Pipe In { get; } = new();
        public int ResizedTo { get; private set; }
        public bool Disposed { get; private set; }
        public int ProcessId => 42;
        public Stream Output => Out;
        public Stream Input => In;
        public int? ExitCode { get; } = exitCode;
        public event EventHandler<int>? Exited;
        public void Resize(int columns, int rows) => ResizedTo = columns * 1000 + rows;
        public void Dispose() => Disposed = true;
        public void RaiseExit(int code) => Exited?.Invoke(this, code);
    }

    private static void WaitFor(Func<bool> condition, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
        }

        Assert.IsTrue(condition());
    }

    [TestMethod]
    public void SessionPumpsOutputAndInput()
    {
        var pty = new FakePty();
        var updates = 0;
        using var session = TerminalSession.Attach(pty, "sh", new TerminalBuffer(20, 4));
        session.Updated += (_, _) => Interlocked.Increment(ref updates);
        Assert.AreEqual(42, session.ProcessId);
        Assert.AreEqual("sh", session.Shell);

        pty.Out.Push("hello");
        WaitFor(() => session.Buffer.Snapshot().LineText(0) == "hello");
        WaitFor(() => Volatile.Read(ref updates) > 0);

        session.Send("");
        session.Send("ls\r");
        Assert.AreEqual("ls\r", Encoding.UTF8.GetString(pty.In.Written.ToArray()));
        session.Paste("a\r\nb\nc");
        Assert.IsTrue(Encoding.UTF8.GetString(pty.In.Written.ToArray()).EndsWith("a\rb\rc", StringComparison.Ordinal));
        session.Buffer.Feed("\x1b[?2004h");
        session.Paste("x");
        Assert.IsTrue(
            Encoding.UTF8.GetString(pty.In.Written.ToArray())
                .EndsWith("\x1b[200~x\x1b[201~", StringComparison.Ordinal));

        session.Resize(20, 4);
        Assert.AreEqual(0, pty.ResizedTo);
        session.Resize(30, 5);
        Assert.AreEqual(30005, pty.ResizedTo);
        Assert.AreEqual(30, session.Buffer.Columns);

        pty.In.FailWrites = true;
        session.Send("ignored");
        pty.In.FailWrites = false;

        int? exitCode = null;
        session.Exited += (_, code) => exitCode = code;
        pty.RaiseExit(3);
        pty.RaiseExit(4);
        Assert.AreEqual(3, exitCode);
        Assert.AreEqual(3, session.ExitCode);
        Assert.IsTrue(session.HasExited);
        var before = pty.In.Written.Count;
        session.Send("after exit");
        Assert.HasCount(before, pty.In.Written);

        pty.Out.Complete();
        session.Dispose();
        session.Dispose();
        Assert.IsTrue(pty.Disposed);
        session.Send("after dispose");
    }

    [TestMethod]
    public async Task SessionSurvivesBrokenReadsAndEarlyExit()
    {
        var failing = new FakePty(exitCode: 9);
        failing.Out.FailReads = true;
        using (var session = TerminalSession.Attach(failing, "sh", new TerminalBuffer(10, 2)))
        {
            Assert.AreEqual(9, session.ExitCode);
            await Task.Delay(50, TestContext.CancellationToken);
        }

        var disposed = new FakePty();
        disposed.Out.DisposedFailure = true;
        using var second = TerminalSession.Attach(disposed, "sh", new TerminalBuffer(10, 2));
        await Task.Delay(50, TestContext.CancellationToken);
        Assert.IsFalse(second.HasExited);
    }

    [TestMethod]
    public void EnvironmentIncludesTerminalVariables()
    {
        var env = PtyFactory.BuildEnvironment(new Dictionary<string, string> { ["EDEX_EXTRA"] = "1" });
        Assert.AreEqual("xterm-256color", env["TERM"]);
        Assert.AreEqual("1", env["EDEX_EXTRA"]);
        Assert.IsFalse(PtyFactory.BuildEnvironment(null).ContainsKey("EDEX_EXTRA"));
        Assert.ThrowsExactly<ArgumentException>(() => PtyFactory.Spawn(new PtyOptions { Shell = " " }));
    }

    [TestMethod]
    public void InteractiveShellRoundTrip()
    {
        var options = OperatingSystem.IsWindows()
            ? new PtyOptions
            {
                Shell = "cmd.exe",
                Columns = 100,
                Rows = 20,
                WorkingDirectory = Path.GetTempPath(),
                Environment = new Dictionary<string, string> { ["EDEX_T"] = "yes" },
            }
            : new PtyOptions
            {
                Shell = "sh",
                Columns = 100,
                Rows = 20,
                WorkingDirectory = Path.GetTempPath(),
                Environment = new Dictionary<string, string> { ["EDEX_T"] = "yes" },
            };
        using var session = TerminalSession.Start(options);
        Assert.IsGreaterThan(0, session.ProcessId);
        session.Send(OperatingSystem.IsWindows() ? "echo %EDEX_T%-ok\r" : "echo $EDEX_T-ok\r");
        WaitFor(() => session.Buffer.ScrollbackText().Contains("yes-ok", StringComparison.Ordinal));
        session.Resize(90, 15);
        session.Send("exit\r");
        WaitFor(() => session.HasExited, 30);
    }

    [TestMethod]
    public void MissingProgramFails()
    {
        var name = "edex-no-such-program-" + Guid.NewGuid().ToString("N");
        if (OperatingSystem.IsWindows())
        {
            Assert.ThrowsExactly<System.ComponentModel.Win32Exception>(
                () => PtyFactory.Spawn(new PtyOptions { Shell = name }));
        }
        else
        {
            using var session = TerminalSession.Start(
                new PtyOptions { Shell = name, WorkingDirectory = "/does/not/exist" });
            WaitFor(() => session.HasExited, 30);
            Assert.AreEqual(127, session.ExitCode);
        }
    }

    [TestMethod]
    public void ResolvesExecutablesOnPath()
    {
        Assert.AreEqual("/bin/sh", UnixPty.ResolveExecutable("/bin/sh"));

        // Search a controlled directory instead of the machine's real PATH, so the
        // test checks the resolver itself on every OS (Windows included).
        var dir = Path.Combine(Path.GetTempPath(), "edex-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "edex-fake-shell");
            File.WriteAllText(exe, "");
            Assert.AreEqual(exe, UnixPty.ResolveExecutable("edex-fake-shell", dir));
            Assert.AreEqual(exe,
                UnixPty.ResolveExecutable("edex-fake-shell", $"/nonexistent{Path.PathSeparator}{dir}"));
            Assert.AreEqual("edex-missing-binary", UnixPty.ResolveExecutable("edex-missing-binary", dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

[TestClass]
public class MacSysctlTests
{
    [TestMethod]
    public void ReadsKeysOnMacOnly()
    {
        if (OperatingSystem.IsMacOS())
        {
            Assert.IsGreaterThan(0UL, MacSysctl.ReadUInt64("hw.memsize"));
            Assert.AreNotEqual("", MacSysctl.ReadString("machdep.cpu.brand_string"));
        }

        // Missing keys are reported as defaults, never as exceptions.
        Assert.AreEqual(0UL, MacSysctl.ReadUInt64("edex.no.such.key"));
        Assert.AreEqual("", MacSysctl.ReadString("edex.no.such.key"));

        // Off macOS the sysctl API does not exist: the readers degrade to defaults
        // instead of throwing DllNotFoundException.
        if (!OperatingSystem.IsMacOS())
        {
            Assert.AreEqual(0UL, MacSysctl.ReadUInt64("hw.memsize"));
            Assert.AreEqual("", MacSysctl.ReadString("machdep.cpu.brand_string"));
        }
    }
}
