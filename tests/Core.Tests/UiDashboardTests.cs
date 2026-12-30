// SPDX-License-Identifier: GPL-3.0-only
using Edex.Core.Files;
using Edex.Core.Geo;
using Edex.Core.Input;
using Edex.Core.Monitoring;
using Edex.Core.Networking;
using Edex.Core.Settings;
using Edex.Core.Terminal;
using Edex.Core.Themes;
using Edex.Core.Ui;

namespace Edex.Core.Tests;

public sealed partial class DashboardTests
{
    [TestMethod]
    public void PushSampleFillsHistoryUpToCapacity()
    {
        var dashboard = NewDashboard();
        Assert.AreEqual(0, dashboard.HistoryCount);
        dashboard.AttachSystem(Snapshot(50, 0, 0));
        dashboard.AttachNetwork(Network(true, 5));
        for (int i = 0; i < Dashboard.HistoryCapacity + 10; i++)
        {
            dashboard.PushSample();
        }

        Assert.AreEqual(Dashboard.HistoryCapacity, dashboard.HistoryCount);
        Assert.HasCount(Dashboard.HistoryCapacity, dashboard.CpuHistory);
        Assert.IsTrue(dashboard.CpuHistory.All(v => Math.Abs(v - 0.5) < 0.001));
        Assert.IsTrue(dashboard.DownloadHistory.All(v => v == 2048));
        Assert.IsTrue(dashboard.UploadHistory.All(v => v == 512));
    }

    [TestMethod]
    public void PushSampleWithoutDataStoresZeros()
    {
        var dashboard = NewDashboard();
        dashboard.PushSample();
        Assert.AreEqual(1, dashboard.HistoryCount);
        Assert.AreEqual(0, dashboard.CpuHistory[0]);
    }

    [TestMethod]
    public void PushSampleClampsImpossibleCpuValues()
    {
        var dashboard = NewDashboard();
        dashboard.AttachSystem(Snapshot(double.NaN, 0, 0));
        dashboard.PushSample();
        Assert.AreEqual(0, dashboard.CpuHistory[0]);
    }

    [TestMethod]
    public void HistoryPreservesInsertionOrder()
    {
        var dashboard = NewDashboard();
        for (int i = 1; i <= 3; i++)
        {
            dashboard.AttachSystem(Snapshot(i * 10, 0, 0));
            dashboard.PushSample();
        }

        Assert.AreEqual(3, dashboard.HistoryCount);
        Assert.AreSequenceEqual(ExpectedCpuRamp, dashboard.CpuHistory.Select(v => Math.Round(v, 3)).ToArray());
    }

    [TestMethod]
    public void HitTestResolvesKeyboardKeys()
    {
        var dashboard = NewDashboard();
        dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.IsNotEmpty(dashboard.Keys);
        var target = dashboard.Keys[5].Bounds;
        var hit = dashboard.HitTest(target.X + 1, target.Y + 1);
        Assert.IsNotNull(hit);
        Assert.AreEqual(UiPanel.Keyboard, hit.Panel);
        Assert.AreEqual(5, hit.Index);
        Assert.AreSame(dashboard.Keys[5].Key, hit.Value);
    }

    [TestMethod]
    public void HitTestResolvesTerminalCells()
    {
        var dashboard = NewDashboard();
        var snapshot = Terminal();
        dashboard.AttachTerminal(snapshot);
        dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var bounds = dashboard.Layout.Rect(UiPanel.Terminal).Inset(Dashboard.Padding);
        double cellWidth = bounds.Width / snapshot.Columns;
        double cellHeight = bounds.Height / snapshot.Rows;
        var hit = dashboard.HitTest(bounds.X + cellWidth * 3.5, bounds.Y + cellHeight * 2.5);
        Assert.IsNotNull(hit);
        Assert.AreEqual(UiPanel.Terminal, hit.Panel);
        Assert.AreEqual(2 * snapshot.Columns + 3, hit.Index);
    }

    [TestMethod]
    public void HitTestResolvesFileRows()
    {
        var dashboard = NewDashboard();
        dashboard.AttachListing(new DirectoryListing(
            "/tmp",
            [new FileEntry("a.txt", "/tmp/a.txt", FileEntryKind.File, 1, DateTime.UnixEpoch, false)],
            null));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var row = scene.Elements.First(e => e.Payload is FileEntry);
        var hit = dashboard.HitTest(row.Bounds.X + 1, row.Bounds.Y + 1);
        Assert.IsNotNull(hit);
        Assert.AreEqual(UiPanel.Files, hit.Panel);
        Assert.IsInstanceOfType<FileEntry>(hit.Value);
    }

    [TestMethod]
    public void HitTestOutsideAnyPanelFails()
    {
        var dashboard = NewDashboard();
        dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.IsNull(dashboard.HitTest(-50, -50));
    }

    [TestMethod]
    public void HitTestOnKeyboardPanelButBetweenKeysFails()
    {
        var dashboard = NewDashboard(showKeyboard: false);
        dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.IsNull(dashboard.HitTest(dashboard.Layout.Rect(UiPanel.Keyboard).X + 1, 1));
    }

    [TestMethod]
    public void TerminalCellIndexRejectsOutOfBoundsAndMissingSnapshot()
    {
        var dashboard = NewDashboard();
        Assert.AreEqual(-1, dashboard.TerminalCellIndex(10, 10));
        dashboard.AttachTerminal(Terminal());
        Assert.AreEqual(-1, dashboard.TerminalCellIndex(-100, -100));
        var bounds = dashboard.Layout.Rect(UiPanel.Terminal).Inset(Dashboard.Padding);
        Assert.AreEqual(-1, dashboard.TerminalCellIndex(bounds.Right + 500, bounds.Bottom + 500));
    }

    [TestMethod]
    public void TerminalCellIndexRejectsCollapsedCells()
    {
        var settings = new AppSettings { ShowKeyboard = true };
        var dashboard = new Dashboard(settings, ThemeLibrary.BuiltIn[0], KeyboardLayout.EnUs, new KeyboardState());
        dashboard.Resize(200, 130);
        dashboard.AttachTerminal(Terminal());
        var bounds = dashboard.Layout.Rect(UiPanel.Terminal).Inset(Dashboard.Padding);
        Assert.AreEqual(-1, dashboard.TerminalCellIndex(bounds.X + 1, bounds.Y + 1));
    }

    [TestMethod]
    public void NetworkStatusHandlesNullAndMissingPing()
    {
        Assert.AreEqual("nessuna interfaccia", Dashboard.NetworkStatus(null));
        var noPing = new NetworkSnapshot(true, "wlan0", "198.51.100.10", "198.51.100.254", "aa:bb", 0, 0, 0, 0, null, 0);
        var withPing = new NetworkSnapshot(true, "wlan0", "198.51.100.10", "198.51.100.254", "aa:bb", 0, 0, 0, 0, 12.3, 3);
        Assert.IsTrue(Dashboard.NetworkStatus(noPing).Contains("senza risposta", StringComparison.Ordinal));
        Assert.IsTrue(Dashboard.NetworkStatus(withPing).Contains("12 ms", StringComparison.Ordinal));
        Assert.IsTrue(Dashboard.NetworkStatus(withPing).Contains("3 connessioni", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FormattersAreStable()
    {
        Assert.AreEqual("09:08:07", Dashboard.FormatClock(new DateTimeOffset(2026, 11, 14, 9, 8, 7, TimeSpan.Zero)));
        Assert.AreEqual("02:03:04 attivi", Dashboard.FormatUptime(new TimeSpan(0, 2, 3, 4)));
        Assert.AreEqual("1g 02:03 attivi", Dashboard.FormatUptime(new TimeSpan(1, 2, 3, 4)));
        Assert.AreEqual("512 B", Dashboard.FormatBytes(512));
        Assert.AreEqual("1.5 K", Dashboard.FormatBytes(1536));
        Assert.AreEqual("2.0 M", Dashboard.FormatBytes(2 * 1024 * 1024));
        Assert.AreEqual("0 B", Dashboard.FormatBytes(-10));
        Assert.AreEqual("8388608.0 T", Dashboard.FormatBytes(long.MaxValue));
    }

    [TestMethod]
    public void AttachSettersExposeTheirValues()
    {
        var dashboard = NewDashboard();
        var system = Snapshot(1, 2, 3);
        var network = Network(true, 1);
        var listing = new DirectoryListing("/tmp", [], null);
        var location = new GeoLocation(1, 2, null, null, null, "test");
        var terminal = Terminal();
        dashboard.AttachSystem(system);
        dashboard.AttachNetwork(network);
        dashboard.AttachListing(listing);
        dashboard.AttachLocation(location);
        dashboard.AttachTerminal(terminal);
        Assert.AreSame(system, dashboard.System);
        Assert.AreSame(network, dashboard.Network);
        Assert.AreSame(listing, dashboard.Listing);
        Assert.AreSame(location, dashboard.Location);
        Assert.AreSame(terminal, dashboard.Terminal);
        Assert.AreSame(ThemeLibrary.BuiltIn[0], dashboard.Theme);
        Assert.AreEqual(KeyboardLayout.EnUs, dashboard.KeyboardLayout);
        Assert.IsNotNull(dashboard.Keyboard);
        Assert.IsNotNull(dashboard.Settings);
    }
}
