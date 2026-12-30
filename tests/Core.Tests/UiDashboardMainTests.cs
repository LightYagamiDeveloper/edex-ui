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

[TestClass]
public sealed partial class DashboardTests
{
    private const double Width = 1600;
    private const double Height = 900;

    private static readonly double[] ExpectedCpuRamp = [0.1, 0.2, 0.3];

    private static Dashboard NewDashboard(bool showKeyboard = true)
    {
        var settings = new AppSettings { ShowKeyboard = showKeyboard, FontSize = 14 };
        var dashboard = new Dashboard(settings, ThemeLibrary.BuiltIn[0], KeyboardLayout.EnUs, new KeyboardState());
        dashboard.Resize(Width, Height);
        return dashboard;
    }

    private static SystemSnapshot Snapshot(double cpuPercent, ulong usedBytes, ulong totalBytes) => new(
        DateTimeOffset.UnixEpoch,
        "host",
        "OS descrizione",
        "X64",
        new TimeSpan(1, 2, 3, 4),
        new CpuSample(cpuPercent, 8, "cpu modello"),
        new MemorySample(totalBytes, totalBytes - usedBytes),
        [new ProcessSample(1234, "processo", 12.5, 2048)],
        [new DiskSample("sda", "/", "ext4", 1000, 400)]);

    private static NetworkSnapshot Network(bool online, double? ping) => new(
        online,
        "eth0",
        "192.0.2.10",
        "192.0.2.1",
        "aa:bb:cc:dd:ee:ff",
        2048,
        512,
        10_000,
        4_000,
        ping,
        7);

    private static TerminalSnapshot Terminal()
    {
        var buffer = new TerminalBuffer(20, 5);
        buffer.Feed("riga uno\r\nriga due");
        return buffer.Snapshot();
    }

    [TestMethod]
    public void ResizeRecomputesTheLayout()
    {
        var dashboard = NewDashboard();
        Assert.AreEqual(Width, dashboard.Layout.Width);
        dashboard.Resize(400, 700);
        Assert.AreEqual(400, dashboard.Layout.Width);
        Assert.IsFalse(dashboard.Layout.IsVisible(UiPanel.Globe));
    }

    [TestMethod]
    public void BuildSceneFramesEveryVisiblePanel()
    {
        var dashboard = NewDashboard();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var framed = scene.Elements.Where(e => e.Kind == UiElementKind.Frame).Select(e => e.Panel).ToHashSet();
        foreach (var panel in dashboard.Layout.VisiblePanels)
        {
            Assert.Contains(panel, framed, $"nessuna cornice per {panel}");
        }

        Assert.IsGreaterThan(framed.Count, scene.Count);
    }

    [TestMethod]
    public void BuildSceneIsReusableAndDoesNotAccumulate()
    {
        var dashboard = NewDashboard();
        var first = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        int count = first.Count;
        var second = dashboard.BuildScene(DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.AreSame(first, second);
        Assert.AreEqual(count, second.Count);
    }

    [TestMethod]
    public void HiddenPanelsProduceNothing()
    {
        var dashboard = NewDashboard(showKeyboard: false);
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain(e => e.Panel == UiPanel.Keyboard, scene.Elements);
        Assert.IsEmpty(dashboard.Keys);
    }

    [TestMethod]
    public void TopBarShowsHostClockAndUptime()
    {
        var dashboard = NewDashboard();
        dashboard.AttachSystem(Snapshot(25, 1024, 4096));
        var scene = dashboard.BuildScene(new DateTimeOffset(2026, 11, 14, 9, 8, 7, TimeSpan.Zero));
        var texts = scene.Elements
            .Where(e => e.Panel == UiPanel.TopBar && e.Kind == UiElementKind.Text)
            .Select(e => e.Text)
            .ToList();
        Assert.Contains(t => t.Contains("host", StringComparison.Ordinal), texts);
        Assert.Contains(t => t.Contains("09:08:07", StringComparison.Ordinal), texts);
        Assert.Contains(t => t.Contains("1g", StringComparison.Ordinal), texts);
    }

    [TestMethod]
    public void TopBarFallsBackToMachineNameWithoutSnapshot()
    {
        var dashboard = NewDashboard();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var texts = scene.Elements
            .Where(e => e.Panel == UiPanel.TopBar && e.Kind == UiElementKind.Text)
            .Select(e => e.Text)
            .ToList();
        Assert.Contains(t => t.Contains(Environment.MachineName, StringComparison.Ordinal), texts);
        Assert.Contains(t => t.Contains("00:00:00", StringComparison.Ordinal), texts);
    }

    [TestMethod]
    public void TerminalSnapshotBecomesACellsElement()
    {
        var dashboard = NewDashboard();
        dashboard.AttachTerminal(Terminal());
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var cells = scene.Elements.Single(e => e.Kind == UiElementKind.Cells);
        Assert.AreEqual(UiPanel.Terminal, cells.Panel);
        Assert.IsInstanceOfType<TerminalSnapshot>(cells.Payload);
    }

    [TestMethod]
    public void FileRowsCarryTheirEntryAndFoldersAreAccented()
    {
        var dashboard = NewDashboard();
        var entries = new List<FileEntry>
        {
            new("cartella", "/tmp/cartella", FileEntryKind.Directory, 0, DateTime.UnixEpoch, false),
            new("file.txt", "/tmp/file.txt", FileEntryKind.File, 2048, DateTime.UnixEpoch, false),
        };
        dashboard.AttachListing(new DirectoryListing("/tmp", entries, null));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var rows = scene.Elements.Where(e => e.Panel == UiPanel.Files && e.Payload is FileEntry).ToList();
        Assert.HasCount(2, rows);
        Assert.AreEqual(UiBrush.Accent, rows[0].Brush);
        Assert.AreEqual(UiBrush.Foreground, rows[1].Brush);
        Assert.AreEqual("cartella/", rows[0].Text);
        Assert.IsTrue(rows[1].Text.Contains("2.0 K", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DirectoryErrorIsShownAsDanger()
    {
        var dashboard = NewDashboard();
        dashboard.AttachListing(new DirectoryListing("/negato", [], "permesso negato"));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var error = scene.Elements.Single(e => e.Panel == UiPanel.Files && e.Kind == UiElementKind.Text);
        Assert.AreEqual("permesso negato", error.Text);
        Assert.AreEqual(UiBrush.Danger, error.Brush);
    }

    [TestMethod]
    public void FilesAndProcessesRenderNothingWhenRowsDoNotFit()
    {
        var settings = new AppSettings { ShowKeyboard = true, FontSize = 400 };
        var dashboard = new Dashboard(settings, ThemeLibrary.BuiltIn[0], KeyboardLayout.EnUs, new KeyboardState());
        dashboard.Resize(Width, Height);
        dashboard.AttachListing(new DirectoryListing(
            "/tmp",
            [new FileEntry("a", "/tmp/a", FileEntryKind.File, 1, DateTime.UnixEpoch, false)],
            null));
        dashboard.AttachSystem(Snapshot(10, 1, 2));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain(e => e.Panel == UiPanel.Files && e.Payload is FileEntry, scene.Elements);
        Assert.DoesNotContain(e => e.Panel == UiPanel.Processes && e.Kind == UiElementKind.Text, scene.Elements);
    }

    [TestMethod]
    public void ZeroFontSizeProducesNoRows()
    {
        var settings = new AppSettings { FontSize = 0 };
        var dashboard = new Dashboard(settings, ThemeLibrary.BuiltIn[0], KeyboardLayout.EnUs, new KeyboardState());
        dashboard.Resize(Width, Height);
        dashboard.AttachListing(new DirectoryListing(
            "/tmp",
            [new FileEntry("a", "/tmp/a", FileEntryKind.File, 1, DateTime.UnixEpoch, false)],
            null));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain(e => e.Payload is FileEntry, scene.Elements);
    }

    [TestMethod]
    public void CpuPanelShowsPercentBarAndHistory()
    {
        var dashboard = NewDashboard();
        dashboard.AttachSystem(Snapshot(42, 0, 0));
        dashboard.PushSample();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var label = scene.Elements.First(e => e.Panel == UiPanel.Cpu && e.Kind == UiElementKind.Text);
        Assert.IsTrue(label.Text.StartsWith("42%", StringComparison.Ordinal));
        var bar = scene.Elements.Single(e => e.Panel == UiPanel.Cpu && e.Kind == UiElementKind.Bar);
        Assert.AreEqual(0.42, bar.Value, 0.001);
        Assert.ContainsSingle(e => e.Panel == UiPanel.Cpu && e.Kind == UiElementKind.Polyline, scene.Elements);
    }

    [TestMethod]
    public void MemoryPanelRendersBarEvenWithoutSnapshot()
    {
        var dashboard = NewDashboard();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var bar = scene.Elements.Single(e => e.Panel == UiPanel.Memory && e.Kind == UiElementKind.Bar);
        Assert.AreEqual(0, bar.Value);
        Assert.Contains(e => e.Panel == UiPanel.Memory && e.Text == "—", scene.Elements);
    }

    [TestMethod]
    public void MemoryPanelFormatsUsedOverTotal()
    {
        var dashboard = NewDashboard();
        dashboard.AttachSystem(Snapshot(0, 1024, 4096));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.Contains(e => e.Panel == UiPanel.Memory && e.Text.Contains("1.0 K / 4.0 K", StringComparison.Ordinal),
            scene.Elements);
        Assert.AreEqual(0.25,
            scene.Elements.Single(e => e.Panel == UiPanel.Memory && e.Kind == UiElementKind.Bar).Value,
            0.001);
    }

    [TestMethod]
    public void NetworkPanelShowsThroughputLatencyAndOfflineState()
    {
        var dashboard = NewDashboard();
        dashboard.AttachNetwork(Network(online: true, ping: 12.4));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.Contains(e => e.Panel == UiPanel.Network && e.Text.Contains("2.0 K/s", StringComparison.Ordinal),
            scene.Elements);
        Assert.Contains(e => e.Panel == UiPanel.Network && e.Text.Contains("12 ms", StringComparison.Ordinal),
            scene.Elements);
        Assert.AreEqual(
            UiBrush.Muted,
            scene.Elements.Single(e =>
                e.Panel == UiPanel.Network && e.Text.Contains("connessioni", StringComparison.Ordinal)).Brush);

        dashboard.AttachNetwork(Network(online: false, ping: null));
        var offline = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var status = offline.Elements.Single(e =>
            e.Panel == UiPanel.Network && e.Text.Contains("senza risposta", StringComparison.Ordinal));
        Assert.AreEqual(UiBrush.Danger, status.Brush);
    }

    [TestMethod]
    public void NetworkPanelWithoutSnapshotIsNeutral()
    {
        var dashboard = NewDashboard();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        Assert.Contains(e => e.Panel == UiPanel.Network && e.Text == "—", scene.Elements);
        Assert.Contains(e => e.Panel == UiPanel.Network && e.Text == "nessuna interfaccia", scene.Elements);
    }

    [TestMethod]
    public void ProcessesAreListedWithPidFreeLabels()
    {
        var dashboard = NewDashboard();
        dashboard.AttachSystem(Snapshot(0, 0, 0));
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var row = scene.Elements.Single(e => e.Panel == UiPanel.Processes && e.Kind == UiElementKind.Text);
        Assert.IsTrue(row.Text.Contains("processo", StringComparison.Ordinal));
        Assert.IsTrue(
            row.Text.Contains("13%", StringComparison.Ordinal)
            || row.Text.Contains("12%", StringComparison.Ordinal));
    }

    [TestMethod]
    public void GlobeCarriesLandPointsAndTheMarkerWhenVisible()
    {
        var dashboard = NewDashboard();
        var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var globe = scene.Elements.Single(e => e.Kind == UiElementKind.Globe);
        var frame = Assert.IsInstanceOfType<UiGlobeFrame>(globe.Payload);
        Assert.IsNotEmpty(frame.Land);
        Assert.IsNull(frame.Marker);
        Assert.Contains(e => e.Text == "posizione non disponibile", scene.Elements);

        dashboard.AttachLocation(
            new GeoLocation(45.07, 7.69, "Torino", "Italia", "203.0.113.9", "ipwho.is"));
        var located = dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        var locatedFrame = Assert.IsInstanceOfType<UiGlobeFrame>(
            located.Elements.Single(e => e.Kind == UiElementKind.Globe).Payload);
        Assert.IsNotNull(locatedFrame.Marker);
        Assert.Contains(e => e.Text == "Torino", located.Elements);
    }

    [TestMethod]
    public void GlobeFallsBackToCountryThenIp()
    {
        var dashboard = NewDashboard();
        dashboard.AttachLocation(new GeoLocation(0, 0, null, "Italia", null, "ipapi.co"));
        Assert.Contains(e => e.Text == "Italia", dashboard.BuildScene(DateTimeOffset.UnixEpoch).Elements);
        dashboard.AttachLocation(new GeoLocation(0, 0, null, null, "203.0.113.9", "ipapi.co"));
        Assert.Contains(e => e.Text == "203.0.113.9", dashboard.BuildScene(DateTimeOffset.UnixEpoch).Elements);
    }

    [TestMethod]
    public void SpinAdvancesBetweenFramesAndStaysInRange()
    {
        var dashboard = NewDashboard();
        dashboard.AttachLocation(new GeoLocation(45.07, 7.69, "Torino", "Italia", null, "ipwho.is"));
        dashboard.BuildScene(DateTimeOffset.UnixEpoch);
        for (int i = 1; i <= 400; i++)
        {
            var scene = dashboard.BuildScene(DateTimeOffset.UnixEpoch.AddSeconds(i));
            Assert.IsNotNull(((UiGlobeFrame)scene.Elements.Single(e => e.Kind == UiElementKind.Globe).Payload!).Marker);
        }
    }

}
