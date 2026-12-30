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
public class KeyboardExtraTests
{
    private static KeyDefinition K(KeyAction action) => new("k", null, action);

    [TestMethod]
    public void EveryActionProducesOutput()
    {
        var state = new KeyboardState();
        var expected = new Dictionary<KeyAction, string>
        {
            [KeyAction.Space] = " ",
            [KeyAction.Enter] = "\r",
            [KeyAction.Backspace] = "\x7f",
            [KeyAction.Tab] = "\t",
            [KeyAction.Escape] = "\x1b",
            [KeyAction.Delete] = "\x1b[3~",
            [KeyAction.Up] = "\x1b[A",
            [KeyAction.Down] = "\x1b[B",
            [KeyAction.Right] = "\x1b[C",
            [KeyAction.Left] = "\x1b[D",
            [KeyAction.Home] = "\x1b[H",
            [KeyAction.End] = "\x1b[F",
            [KeyAction.PageUp] = "\x1b[5~",
            [KeyAction.PageDown] = "\x1b[6~",
        };
        foreach (var (action, text) in expected)
        {
            Assert.AreEqual(text, state.Press(K(action)), action.ToString());
        }

        Assert.AreEqual("\x1bOA", state.Press(K(KeyAction.Up), applicationCursorKeys: true));
        Assert.AreEqual("", state.Press(new KeyDefinition("?", null, (KeyAction)99)));

        state.Press(K(KeyAction.Shift));
        Assert.AreEqual("\x1b[Z", state.Press(K(KeyAction.Tab)));
        state.Press(K(KeyAction.Alt));
        Assert.AreEqual("\x1b ", state.Press(K(KeyAction.Space)));
        state.Press(K(KeyAction.Alt));
        Assert.AreEqual("\x1b\r", state.Press(K(KeyAction.Enter)));
        state.Press(K(KeyAction.Alt));
        Assert.AreEqual("\x1b\x7f", state.Press(K(KeyAction.Backspace)));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\0", state.Press(K(KeyAction.Space)));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\x08", state.Press(K(KeyAction.Backspace)));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\x1b[1;5A", state.Press(K(KeyAction.Up)));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\x1b[3;5~", state.Press(K(KeyAction.Delete)));
    }

    [TestMethod]
    public void CharactersWithModifiers()
    {
        var state = new KeyboardState();
        var letter = new KeyDefinition("a", null);
        var digit = new KeyDefinition("1", "!");
        var multi = new KeyDefinition("ab", null);
        Assert.AreEqual("a", state.Press(letter));
        state.Press(K(KeyAction.CapsLock));
        Assert.AreEqual("A", state.Press(letter));
        Assert.AreEqual("1", state.Press(digit));
        state.Press(K(KeyAction.Shift));
        Assert.AreEqual("a", state.Press(letter));
        state.Press(K(KeyAction.Shift));
        Assert.AreEqual("!", state.Press(digit));
        state.Press(K(KeyAction.CapsLock));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\x01", state.Press(letter));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("1", state.Press(digit));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("\x7f", state.Press(new KeyDefinition("?", null)));
        state.Press(K(KeyAction.Control));
        Assert.AreEqual("ab", state.Press(multi));
        state.Press(K(KeyAction.Alt));
        Assert.AreEqual("\x1b" + "a", state.Press(letter));
        Assert.AreEqual("Shift", state.Display(new KeyDefinition("Shift", null, KeyAction.Shift)));
        Assert.IsTrue(K(KeyAction.Shift).IsModifier);
        Assert.IsFalse(K(KeyAction.Enter).IsModifier);
    }

    [TestMethod]
    public void FindsLayoutsByNameAndCulture()
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            Assert.AreSame(KeyboardLayout.ItIt, KeyboardLayout.Find("IT-it"));
            CultureInfo.CurrentUICulture = new CultureInfo("it-IT");
            Assert.AreSame(KeyboardLayout.ItIt, KeyboardLayout.Find("auto"));
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Assert.AreSame(KeyboardLayout.EnUs, KeyboardLayout.Find(null));
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            Assert.AreEqual("de-DE", KeyboardLayout.Find("auto").Name);
            CultureInfo.CurrentUICulture = new CultureInfo("it-CH");
            Assert.AreSame(KeyboardLayout.ItIt, KeyboardLayout.Find("auto"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }
}

[TestClass]
public class SettingsExtraTests
{
    [TestMethod]
    public void DefaultShellFromEnvironment()
    {
        if (OperatingSystem.IsWindows())
        {
            using var dir = new TempDir();
            Assert.AreEqual("powershell.exe", AppSettings.DefaultShell(null, null));
            Assert.AreEqual("powershell.exe", AppSettings.DefaultShell(dir.Path, null));
            File.WriteAllText(Path.Combine(dir.Path, "pwsh.exe"), "");
            Assert.AreEqual("pwsh.exe", AppSettings.DefaultShell(dir.Path, null));
        }
        else
        {
            Assert.AreEqual("/bin/custom", AppSettings.DefaultShell(null, "/bin/custom"));
            Assert.AreEqual(OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/bash", AppSettings.DefaultShell(null, " "));
        }
        Assert.IsFalse(string.IsNullOrEmpty(AppSettings.DefaultShell()));
    }

    [TestMethod]
    public void StoreUsesEnvironmentDirectoryAndSurvivesBadFiles()
    {
        using var dir = new TempDir();
        var previous = Environment.GetEnvironmentVariable("EDEX_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("EDEX_CONFIG_DIR", dir.Path);
            Assert.AreEqual(dir.Path, new SettingsStore().Directory);
            Environment.SetEnvironmentVariable("EDEX_CONFIG_DIR", null);
            Assert.IsTrue(new SettingsStore().Directory.EndsWith("eDEX-UI-Next", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("EDEX_CONFIG_DIR", previous);
        }
        var store = new SettingsStore(dir.Path);
        File.WriteAllText(store.FilePath, "null");
        Assert.AreEqual("tron", store.Load().Theme);
        File.Delete(store.FilePath);
        Directory.CreateDirectory(store.FilePath);
        Assert.AreEqual("tron", store.Load().Theme);
    }
}
