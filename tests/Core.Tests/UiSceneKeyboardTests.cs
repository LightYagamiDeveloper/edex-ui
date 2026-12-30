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
public sealed class UiSceneTests
{
    [TestMethod]
    public void ClearEmptiesTheSceneAndAddAppends()
    {
        var scene = new UiScene();
        Assert.AreEqual(0, scene.Count);
        scene.Text(new UiRect(0, 0, 10, 10),
            "a",
            new UiTextStyle(UiBrush.Foreground, 12, UiTextAlign.Left, UiPanel.None));
        scene.Rule(new UiRect(0, 0, 10, 1), UiBrush.Muted, UiPanel.None);
        Assert.AreEqual(2, scene.Count);
        scene.Clear();
        Assert.AreEqual(0, scene.Count);
    }

    [TestMethod]
    public void BarClampsOutOfRangeAndNonFiniteFractions()
    {
        var scene = new UiScene();
        scene.Bar(new UiRect(0, 0, 10, 10), 1.8, UiBrush.Accent, UiPanel.None);
        scene.Bar(new UiRect(0, 0, 10, 10), -0.4, UiBrush.Accent, UiPanel.None);
        scene.Bar(new UiRect(0, 0, 10, 10), double.NaN, UiBrush.Accent, UiPanel.None);
        Assert.AreEqual(1, scene.Elements[0].Value);
        Assert.AreEqual(0, scene.Elements[1].Value);
        Assert.AreEqual(0, scene.Elements[2].Value);
    }

    [TestMethod]
    public void HitTestReturnsTheTopmostElement()
    {
        var scene = new UiScene();
        var bounds = new UiRect(0, 0, 100, 100);
        scene.Add(new UiElement { Kind = UiElementKind.Frame, Bounds = bounds, Text = "sotto", Panel = UiPanel.Cpu });
        scene.Add(new UiElement { Kind = UiElementKind.Text, Bounds = bounds, Text = "sopra", Panel = UiPanel.Memory });
        var hit = scene.HitTest(50, 50);
        Assert.IsNotNull(hit);
        Assert.AreEqual("sopra", hit.Value.Text);
        Assert.AreEqual(UiPanel.Memory, hit.Value.Panel);
    }

    [TestMethod]
    public void HitTestSkipsRulesAndMissesOutside()
    {
        var scene = new UiScene();
        scene.Rule(new UiRect(0, 0, 100, 100), UiBrush.Muted, UiPanel.None);
        Assert.IsNull(scene.HitTest(10, 10));
        scene.Frame(new UiRect(0, 0, 100, 100), UiPanel.Globe, "g");
        Assert.IsNull(scene.HitTest(150, 150));
        Assert.IsNotNull(scene.HitTest(10, 10));
    }

    [TestMethod]
    public void BuildersCarryTheirPayloadAndPanel()
    {
        var scene = new UiScene();
        var bounds = new UiRect(0, 0, 10, 10);
        double[] samples = [0.1, 0.9];
        scene.Polyline(bounds, samples, UiBrush.Accent, UiPanel.Network);
        scene.Cells(bounds, "snapshot", UiPanel.Terminal);
        scene.Keys(bounds, "keys", UiPanel.Keyboard);
        scene.Globe(bounds, "globe", UiPanel.Globe);
        Assert.AreSame(samples, scene.Elements[0].Payload);
        Assert.AreEqual(UiPanel.Network, scene.Elements[0].Panel);
        Assert.AreEqual(UiElementKind.Cells, scene.Elements[1].Kind);
        Assert.AreEqual(UiPanel.Terminal, scene.Elements[1].Panel);
        Assert.AreEqual(UiPanel.Keyboard, scene.Elements[2].Panel);
        Assert.AreEqual(UiPanel.Globe, scene.Elements[3].Panel);
    }
}

[TestClass]
public sealed class UiKeyboardTests
{
    private static KeyboardLayout TwoRows() => new(
        "test",
        [
            [new KeyDefinition("q"), new KeyDefinition("w")],
            [new KeyDefinition("shift", null, KeyAction.Shift, 2), new KeyDefinition("a")],
        ]);

    [TestMethod]
    public void ArrangeProducesOneEntryPerKeyWithProportionalWidths()
    {
        var keys = UiKeyboard.Arrange(TwoRows(), new UiRect(0, 0, 300, 100), new KeyboardState());
        Assert.HasCount(4, keys);
        Assert.AreEqual(keys[0].Bounds.Width, keys[1].Bounds.Width);
        Assert.IsGreaterThan(keys[3].Bounds.Width, keys[2].Bounds.Width);
        Assert.IsGreaterThan(keys[0].Bounds.Y, keys[2].Bounds.Y);
    }

    [TestMethod]
    public void ArrangeOnEmptyBoundsOrWithoutRowsGivesNothing()
    {
        Assert.IsEmpty(UiKeyboard.Arrange(TwoRows(), UiRect.Empty, new KeyboardState()));
        Assert.IsEmpty(UiKeyboard.Arrange(
            new KeyboardLayout("vuota", []),
            new UiRect(0, 0, 100, 100),
            new KeyboardState()));
        var withEmptyRow = new KeyboardLayout("mista", [[], [new KeyDefinition("x")]]);
        Assert.HasCount(1, UiKeyboard.Arrange(withEmptyRow, new UiRect(0, 0, 100, 100), new KeyboardState()));
    }

    [TestMethod]
    public void ModifierKeysAreReportedActive()
    {
        var state = new KeyboardState();
        var layout = TwoRows();
        Assert.IsFalse(UiKeyboard.Arrange(layout, new UiRect(0, 0, 300, 100), state)[2].Active);
        state.Press(layout.Rows[1][0]);
        Assert.IsTrue(UiKeyboard.Arrange(layout, new UiRect(0, 0, 300, 100), state)[2].Active);
    }

    [TestMethod]
    public void HitTestFindsTheKeyUnderThePointer()
    {
        var keys = UiKeyboard.Arrange(TwoRows(), new UiRect(0, 0, 300, 100), new KeyboardState());
        var target = keys[3].Bounds;
        Assert.AreEqual(3, UiKeyboard.HitTest(keys, target.X + 1, target.Y + 1));
        Assert.AreEqual(-1, UiKeyboard.HitTest(keys, 5000, 5000));
        Assert.AreEqual(-1, UiKeyboard.HitTest([], 5, 5));
    }
}
