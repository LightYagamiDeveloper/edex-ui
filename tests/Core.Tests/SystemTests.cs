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
public class SafeTests
{
    [TestMethod]
    public void ReturnsValueOrFallback()
    {
        Assert.AreEqual(5, Safe.Run(() => 5, -1));
        Assert.AreEqual(-1, Safe.Run<int>(() => throw new IOException(), -1));
        Assert.AreEqual(-1, Safe.Run<int>(() => throw new FormatException(), -1));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => Safe.Run<int>(() => throw new ArgumentNullException("x"), -1));
    }
}

[TestClass]
public class MonitoringTests
{
    public TestContext TestContext { get; set; }

    private const int sampleGapMs = 30;
    private const int topProcessLimit = 3;
    private const int fullCpuPercent = 100;

    [TestMethod]
    public async Task CpuCounterSamples()
    {
        var counter = CpuCounters.Create();
        Assert.IsGreaterThanOrEqualTo(0, counter.SampleTotalPercent());
        await Task.Delay(sampleGapMs, TestContext.CancellationToken);
        Assert.IsInRange(0, fullCpuPercent, counter.SampleTotalPercent());
        Assert.IsFalse(string.IsNullOrWhiteSpace(CpuInfo.ReadModel()));
        Assert.AreEqual(0, CpuCounters.Percent(5, 0));
        Assert.AreEqual(50, CpuCounters.Percent(5, 10));
    }

    [TestMethod]
    public void LinuxCounterReadsStatFile()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "stat");
        File.WriteAllText(path, "cpu  100 0 100 800 0 0 0 0\ncpu0 1 1 1 1\n");
        var counter = new LinuxCpuCounter(path);
        Assert.AreEqual(0, counter.SampleTotalPercent());
        File.WriteAllText(path, "cpu  200 0 200 900 0 0 0 0\n");
        Assert.AreEqual(66.7, Math.Round(counter.SampleTotalPercent(), 1));
        File.WriteAllText(path, "intr 1 2 3\n");
        Assert.AreEqual(0, counter.SampleTotalPercent());
        File.WriteAllText(path, "cpu  a b c d\n");
        Assert.AreEqual(0, counter.SampleTotalPercent());
        Assert.AreEqual(0, new LinuxCpuCounter(Path.Combine(dir.Path, "missing")).SampleTotalPercent());
        Assert.AreEqual((800UL, 1000UL), LinuxCpuCounter.Parse("cpu 100 0 100 800"));
    }

    [TestMethod]
    public void ParsesMeminfo()
    {
        var withAvailable = MemoryInfo.ParseMeminfo(
            "MemTotal: 1000 kB\nMemFree: 100 kB\nMemAvailable: 400 kB\nBuffers: 1 kB\nCached: 1 kB\nshort\n");
        Assert.AreEqual(1000UL * 1024, withAvailable.TotalBytes);
        Assert.AreEqual(400UL * 1024, withAvailable.AvailableBytes);
        Assert.AreEqual(600UL * 1024, withAvailable.UsedBytes);
        var without = MemoryInfo.ParseMeminfo("MemTotal: 1000 kB\nMemFree: 100 kB\nBuffers: 50 kB\nCached: 50 kB\n");
        Assert.AreEqual(200UL * 1024, without.AvailableBytes);
        Assert.AreEqual(0, new MemorySample(0, 0).UsedPercent);
        Assert.AreEqual(0UL, new MemorySample(10, 20).UsedBytes);
        Assert.AreEqual(75, new MemorySample(100, 25).UsedPercent);
        var live = MemoryInfo.Read();
        Assert.IsGreaterThan(0UL, live.TotalBytes);
    }

    [TestMethod]
    public void DisksAndMounts()
    {
        Assert.IsTrue(SystemMonitor.IsHiddenMount("/snap/core", 1));
        Assert.IsTrue(SystemMonitor.IsHiddenMount("/System/Volumes/VM", 1));
        Assert.IsFalse(SystemMonitor.IsHiddenMount("/System/Volumes/Data", 1));
        Assert.IsTrue(SystemMonitor.IsHiddenMount("/boot/efi", 1));
        Assert.IsFalse(SystemMonitor.IsHiddenMount("/boot/efi", 4L << 30));
        Assert.IsTrue(SystemMonitor.IsHiddenMount("/run/user", 1));
        Assert.IsTrue(SystemMonitor.IsHiddenMount("/dev/shm", 1));
        Assert.IsFalse(SystemMonitor.IsHiddenMount("/home", 1));
        Assert.AreEqual(0, new DiskSample("d", "/", "ext4", 0, 0).UsedPercent);
        Assert.AreEqual(25, new DiskSample("d", "/", "ext4", 100, 75).UsedPercent);
        Assert.IsNotEmpty(SystemMonitor.ReadDisks());
    }

    [TestMethod]
    public async Task SamplesTwice()
    {
        var monitor = new SystemMonitor();
        monitor.Sample();
        await Task.Delay(sampleGapMs, TestContext.CancellationToken);
        var snapshot = monitor.Sample(topProcessLimit);
        Assert.IsLessThanOrEqualTo(topProcessLimit, snapshot.TopProcesses.Count);
        Assert.IsFalse(string.IsNullOrEmpty(snapshot.HostName));
    }
}

[TestClass]
public class FilesTests
{
    [TestMethod]
    public void BrowserHandlesBadPathsAndLinks()
    {
        var bad = FileBrowser.List("bad\0path");
        Assert.IsNotNull(bad.Error);

        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "a.txt"), "hello");
        File.WriteAllText(Path.Combine(dir.Path, ".hidden"), "");
        Directory.CreateDirectory(Path.Combine(dir.Path, "sub"));
        var listing = FileBrowser.List(dir.Path);
        Assert.IsNull(listing.Error);
        Assert.AreSequenceEqual(["..", "sub", "a.txt"], listing.Entries.Select(e => e.Name));
        Assert.AreEqual(5, listing.Entries.Single(e => e.Name == "a.txt").Size);
        const int entriesWithHidden = 4;
        Assert.HasCount(entriesWithHidden, FileBrowser.List(dir.Path, showHidden: true).Entries);

        Assert.IsNotNull(FileBrowser.List(Path.Combine(dir.Path, "a.txt")).Error);

        try
        {
            File.CreateSymbolicLink(Path.Combine(dir.Path, "link"), Path.Combine(dir.Path, "a.txt"));
            File.CreateSymbolicLink(Path.Combine(dir.Path, "dangling"), Path.Combine(dir.Path, "nowhere"));
            var links = FileBrowser.List(dir.Path).Entries;
            Assert.AreEqual(FileEntryKind.Link, links.Single(e => e.Name == "link").Kind);
            Assert.AreEqual(FileEntryKind.Link, links.Single(e => e.Name == "dangling").Kind);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive($"Link simbolici non creabili in questo ambiente: {e.Message}");
        }
    }

    [TestMethod]
    public void BrowserRootHasNoParentEntry()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.DoesNotContain(e => e.Name == "..", FileBrowser.List(root).Entries);
    }

    [TestMethod]
    public void ExpandsHome()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.AreEqual(home, FileBrowser.ExpandHome("~"));
        Assert.AreEqual(Path.Combine(home, "x"), FileBrowser.ExpandHome("~/x"));
        Assert.AreEqual(Path.Combine(home, "x"), FileBrowser.ExpandHome("~" + (char)92 + "x"));
        Assert.AreEqual("/tmp", FileBrowser.ExpandHome("/tmp"));
    }

    [TestMethod]
    public void ClassifiesSpecialNames()
    {
        Assert.AreEqual(FileCategory.Code, FileTypes.Classify("Makefile", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Text, FileTypes.Classify("LICENSE", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Data, FileTypes.Classify(".env", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Link, FileTypes.Classify("thing", FileEntryKind.Link));
        Assert.AreEqual(FileCategory.Other, FileTypes.Classify("thing", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Data, FileTypes.Classify(".zzz", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Other, FileTypes.Classify(".weird.zzz", FileEntryKind.File));
        Assert.AreEqual(FileCategory.Link, FileTypes.Classify("x.zzz", FileEntryKind.Link));
        Assert.AreEqual(FileCategory.Other, FileTypes.Classify("x.zzz", FileEntryKind.File));
        Assert.AreEqual("", FileTypes.Label("noext"));
        Assert.AreEqual("", FileTypes.Label("x.verylong"));
        Assert.AreEqual("MD", FileTypes.Label("x.md"));
        Assert.IsTrue(FileTypes.IsTextLike(FileCategory.Code));
        Assert.IsFalse(FileTypes.IsTextLike(FileCategory.Folder));
    }
}

[TestClass]
public class ThemeExtraTests
{
    [TestMethod]
    public void EffectiveColorsFallBack()
    {
        var plain = ThemeLibrary.BuiltIn[0];
        Assert.AreEqual(plain.Foreground, plain.EffectiveTerminalForeground);
        Assert.AreEqual(plain.Background, plain.EffectiveTerminalBackground);
        Assert.AreEqual(plain.Accent, plain.EffectiveCursor);
        var custom = plain with { TerminalForeground = "#111111", TerminalBackground = "#222222", Cursor = "#333333" };
        Assert.AreEqual("#111111", custom.EffectiveTerminalForeground);
        Assert.AreEqual("#222222", custom.EffectiveTerminalBackground);
        Assert.AreEqual("#333333", custom.EffectiveCursor);
    }

    [TestMethod]
    public void LoadAndFind()
    {
        Assert.HasCount(ThemeLibrary.BuiltIn.Count, ThemeLibrary.Load(null));
        Assert.HasCount(ThemeLibrary.BuiltIn.Count, ThemeLibrary.Load("/does/not/exist"));
        Assert.IsNull(ThemeLibrary.TryParse("null", "x"));
        Assert.AreEqual(
            "fallback",
            ThemeLibrary.TryParse(ThemeLibrary.Serialize(ThemeLibrary.BuiltIn[0] with { Name = " " }),
                "fallback")?.Name);
        Assert.IsNull(ThemeLibrary.TryParse(
            ThemeLibrary.Serialize(ThemeLibrary.BuiltIn[0] with { Ansi = ["#000000"] }),
            "x"));
        Assert.IsNull(ThemeLibrary.TryParse("{", "x"));
        Assert.AreEqual("amber", ThemeLibrary.Find(ThemeLibrary.BuiltIn, "AMBER").Name);
        Assert.AreEqual("tron", ThemeLibrary.Find(ThemeLibrary.BuiltIn, "nope").Name);
        Assert.IsFalse(ColorUtil.IsValidHex(null));
        Assert.AreEqual(((byte)255, (byte)255, (byte)255), ColorUtil.Parse("bad"));
        Assert.AreEqual(((byte)0, (byte)0, (byte)0), ColorUtil.Xterm256(3));
        Assert.AreEqual(((byte)0, (byte)0, (byte)95), ColorUtil.Xterm256(17));
    }
}

[TestClass]
public class TerminalExtraTests
{
    [TestMethod]
    public void CellPositionOrdering()
    {
        var a = new CellPosition(1, 1);
        var b = new CellPosition(2, 1);
        var c = new CellPosition(0, 2);
        Assert.IsTrue(a < b && b < c);
        Assert.IsTrue(c > b && b > a);
        Assert.IsTrue(a <= new CellPosition(1, 1) && a >= new CellPosition(1, 1));
        Assert.IsTrue(a <= b && c >= b);
        Assert.IsFalse(a > b);
        var selection = new TextSelection(c, a);
        Assert.AreEqual(a, selection.Start);
        Assert.AreEqual(c, selection.End);
        Assert.IsFalse(selection.IsEmpty);
        Assert.IsTrue(new TextSelection(a, a).IsEmpty);
        Assert.IsTrue(selection.Contains(5, 1));
        Assert.IsFalse(selection.Contains(0, 0));
    }

    [TestMethod]
    public void SelectionWordsAndText()
    {
        var buffer = new TerminalBuffer(12, 3);
        buffer.Feed("ab $$ cd/e\r\nxyz");
        var snapshot = buffer.Snapshot();
        Assert.AreEqual("ab", TextSelection.Word(snapshot, new CellPosition(0, 0)).GetText(snapshot));
        Assert.AreEqual("$", TextSelection.Word(snapshot, new CellPosition(4, 0)).GetText(snapshot));
        Assert.AreEqual("cd/e", TextSelection.Word(snapshot, new CellPosition(8, 0)).GetText(snapshot));
        var blank = TextSelection.Word(snapshot, new CellPosition(11, 0));
        Assert.AreEqual(11, blank.End.Column);
        var outside = TextSelection.Word(snapshot, new CellPosition(3, 9));
        Assert.IsEmpty(outside.GetText(snapshot));
        Assert.AreEqual(
            "\nab $$ cd/e\nxyz\n",
            new TextSelection(new CellPosition(-3, -2), new CellPosition(40, 5)).GetText(snapshot));
        Assert.AreEqual("xyz", TextSelection.Line(snapshot, 1).GetText(snapshot));
    }

    [TestMethod]
    public void MouseEdgeCases()
    {
        Assert.AreEqual(
            "\x1b[<3;1;1m",
            MouseEncoder.Encode(
                MouseTrackingMode.AnyEvent,
                true,
                new MouseEvent(MouseEventKind.Release, MouseButton.None, new CellPosition(0, 0))));
        Assert.IsNull(MouseEncoder.Encode(
            MouseTrackingMode.Normal,
            false,
            new MouseEvent(MouseEventKind.Press, MouseButton.Left, new CellPosition(300, 0))));
        Assert.IsNull(MouseEncoder.Encode(
            MouseTrackingMode.Normal,
            false,
            new MouseEvent(MouseEventKind.Press, MouseButton.Left, new CellPosition(0, 300))));
        Assert.IsNull(MouseEncoder.Encode(
            MouseTrackingMode.Normal,
            true,
            new MouseEvent(MouseEventKind.Release, MouseButton.WheelUp, new CellPosition(0, 0))));
    }
}
