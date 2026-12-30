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
public sealed class UiRectTests
{
    [TestMethod]
    public void ContainsIsExclusiveOnFarEdges()
    {
        var rect = new UiRect(10, 20, 30, 40);
        Assert.IsTrue(rect.Contains(10, 20));
        Assert.IsTrue(rect.Contains(39.5, 59.5));
        Assert.IsFalse(rect.Contains(40, 60));
        Assert.IsFalse(rect.Contains(9.9, 20));
    }

    [TestMethod]
    public void EmptyRectContainsNothing()
    {
        Assert.IsTrue(UiRect.Empty.IsEmpty);
        Assert.IsFalse(UiRect.Empty.Contains(0, 0));
        Assert.IsFalse(new UiRect(0, 0, 0, 10).Contains(0, 0));
    }

    [TestMethod]
    public void InsetShrinksOnBothSidesAndClampsAtZero()
    {
        var rect = new UiRect(0, 0, 100, 50);
        Assert.AreEqual(new UiRect(5, 5, 90, 40), rect.Inset(5));
        Assert.AreEqual(new UiRect(2, 3, 96, 44), rect.Inset(2, 3));
        Assert.IsTrue(new UiRect(0, 0, 4, 4).Inset(10).IsEmpty);
    }

    [TestMethod]
    public void SliceTopAndBelowSplitVertically()
    {
        var rect = new UiRect(0, 0, 100, 200);
        var top = rect.SliceTop(60);
        Assert.AreEqual(60, top.Height);
        var rest = rect.Below(top, 10);
        Assert.AreEqual(70, rest.Y);
        Assert.AreEqual(130, rest.Height);
    }

    [TestMethod]
    public void SliceTopClampsToAvailableHeight()
    {
        var rect = new UiRect(0, 0, 10, 20);
        Assert.AreEqual(20, rect.SliceTop(500).Height);
        Assert.AreEqual(0, rect.SliceTop(-5).Height);
    }

    [TestMethod]
    public void BelowOfTallerRectIsEmpty()
    {
        var rect = new UiRect(0, 0, 10, 20);
        Assert.IsTrue(rect.Below(new UiRect(0, 30, 10, 5), 0).IsEmpty);
    }

    [TestMethod]
    public void ColumnAndRowDivideSpaceWithGaps()
    {
        var rect = new UiRect(0, 0, 100, 90);
        var first = rect.Column(0, 2, 10);
        var second = rect.Column(1, 2, 10);
        Assert.AreEqual(45, first.Width);
        Assert.AreEqual(55, second.X);
        Assert.AreEqual(45, second.Width);
        Assert.AreEqual(40, rect.Row(0, 2, 10).Height);
        Assert.AreEqual(50, rect.Row(1, 2, 10).Y);
    }

    [TestMethod]
    public void ColumnAndRowClampOutOfRangeAndRejectZeroCount()
    {
        var rect = new UiRect(0, 0, 100, 100);
        Assert.AreEqual(rect.Column(1, 2, 0), rect.Column(9, 2, 0));
        Assert.AreEqual(rect.Row(-3, 2, 0), rect.Row(0, 2, 0));
        Assert.IsTrue(rect.Column(0, 0, 0).IsEmpty);
        Assert.IsTrue(rect.Row(0, 0, 0).IsEmpty);
    }
}

[TestClass]
public sealed class UiLayoutTests
{
    [TestMethod]
    public void FullSizeWindowShowsEveryPanel()
    {
        var layout = UiLayout.Compute(1600, 900, showKeyboard: true);
        foreach (var panel in Enum.GetValues<UiPanel>())
        {
            if (panel != UiPanel.None)
            {
                Assert.IsTrue(layout.IsVisible(panel), $"pannello mancante: {panel}");
            }
        }

        Assert.HasCount(9, layout.VisiblePanels);
    }

    [TestMethod]
    public void PanelsStayInsideTheWindowAndDoNotOverlapTheTerminal()
    {
        var layout = UiLayout.Compute(1440, 900, showKeyboard: true);
        var terminal = layout.Rect(UiPanel.Terminal);
        foreach (var panel in layout.VisiblePanels)
        {
            var rect = layout.Rect(panel);
            Assert.IsTrue(rect.X >= 0 && rect.Y >= 0);
            Assert.IsLessThanOrEqualTo(layout.Width, rect.Right, $"{panel} esce a destra");
            Assert.IsLessThanOrEqualTo(layout.Height, rect.Bottom, $"{panel} esce in basso");
            if (panel == UiPanel.Terminal)
            {
                continue;
            }

            Assert.IsFalse(Overlaps(rect, terminal), $"{panel} si sovrappone al terminale");
        }
    }

    [TestMethod]
    public void RightColumnStacksFivePanelsTopToBottom()
    {
        var layout = UiLayout.Compute(1600, 900, showKeyboard: true);
        double previousBottom = double.MinValue;
        foreach (var panel in new[] { UiPanel.Cpu, UiPanel.Memory, UiPanel.Network, UiPanel.Processes, UiPanel.Globe })
        {
            var rect = layout.Rect(panel);
            Assert.IsGreaterThan(previousBottom, rect.Y, $"{panel} non è sotto il precedente");
            previousBottom = rect.Bottom;
        }
    }

    [TestMethod]
    public void NarrowWindowDropsSideColumnsAndKeepsTerminal()
    {
        var layout = UiLayout.Compute(420, 700, showKeyboard: true);
        Assert.IsFalse(layout.IsVisible(UiPanel.Files));
        Assert.IsFalse(layout.IsVisible(UiPanel.Keyboard));
        Assert.IsFalse(layout.IsVisible(UiPanel.Globe));
        Assert.IsTrue(layout.IsVisible(UiPanel.Terminal));
        Assert.IsTrue(layout.IsVisible(UiPanel.TopBar));
    }

    [TestMethod]
    public void ShortWindowKeepsOnlyTheTopBar()
    {
        var layout = UiLayout.Compute(1600, 90, showKeyboard: true);
        Assert.IsTrue(layout.IsVisible(UiPanel.TopBar));
        Assert.IsFalse(layout.IsVisible(UiPanel.Terminal));
    }

    [TestMethod]
    public void DegenerateSizesProduceNoPanels()
    {
        Assert.IsEmpty(UiLayout.Compute(0, 0, true).VisiblePanels);
        Assert.IsEmpty(UiLayout.Compute(-100, -100, true).VisiblePanels);
        Assert.IsEmpty(UiLayout.Compute(10, 10, true).VisiblePanels);
        Assert.IsEmpty(UiLayout.Compute(double.NaN, 900, true).VisiblePanels);
        Assert.IsEmpty(UiLayout.Compute(1600, double.PositiveInfinity, true).VisiblePanels);
    }

    [TestMethod]
    public void HiddenKeyboardGivesItsSpaceToFiles()
    {
        var withKeyboard = UiLayout.Compute(1600, 900, showKeyboard: true);
        var without = UiLayout.Compute(1600, 900, showKeyboard: false);
        Assert.IsTrue(withKeyboard.IsVisible(UiPanel.Keyboard));
        Assert.IsFalse(without.IsVisible(UiPanel.Keyboard));
        Assert.IsGreaterThan(withKeyboard.Rect(UiPanel.Files).Height, without.Rect(UiPanel.Files).Height);
        Assert.AreEqual(withKeyboard.Rect(UiPanel.Files).X, without.Rect(UiPanel.Files).X);
    }

    [TestMethod]
    public void UnknownPanelIsEmpty()
    {
        Assert.IsTrue(UiLayout.Compute(1600, 900, true).Rect(UiPanel.None).IsEmpty);
    }

    private static bool Overlaps(UiRect a,
        UiRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
