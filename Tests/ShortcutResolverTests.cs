using System.Windows.Forms;
using LaptopedWM.Core;
using LaptopedWM.Native;
using Xunit;

namespace LaptopedWM.Tests;

public class ShortcutResolverTests
{
    [Theory]
    [InlineData(Keys.W, 0, "overview")]
    [InlineData(Keys.W, AltTabHook.ModAlt, "overview")] // Alt still held from Alt+Tab
    [InlineData(Keys.Home, 0, "home")]
    [InlineData(Keys.H, 0, "home")]
    [InlineData(Keys.F, 0, "focus_fill")]
    [InlineData(Keys.M, 0, "focus_fill")]
    [InlineData(Keys.C, 0, "center")]
    [InlineData(Keys.Oemplus, 0, "zoom_in")]
    [InlineData(Keys.Add, 0, "zoom_in")]
    [InlineData(Keys.OemMinus, 0, "zoom_out")]
    [InlineData(Keys.Subtract, 0, "zoom_out")]
    [InlineData(Keys.D0, 0, "zoom_reset")]
    [InlineData(Keys.NumPad0, 0, "zoom_reset")]
    [InlineData(Keys.Z, 0, "zoom_reset")]
    [InlineData(Keys.R, 0, "rearrange")]
    [InlineData(Keys.F12, 0, "screenshot")]
    [InlineData(Keys.D1, 0, "bookmark_jump_1")]
    [InlineData(Keys.NumPad4, 0, "bookmark_jump_4")]
    public void DefaultShortcutsMatch(Keys key, int mods, string expected)
    {
        var theme = new Theme();
        Assert.True(ShortcutResolver.TryMatch(theme, mods, key, out string action));
        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData(Keys.D1, "bookmark_save_1")]
    [InlineData(Keys.D2, "bookmark_save_2")]
    [InlineData(Keys.D3, "bookmark_save_3")]
    [InlineData(Keys.D4, "bookmark_save_4")]
    [InlineData(Keys.NumPad1, "bookmark_save_1")]
    public void ShiftDigitSavesBookmarkInsteadOfJumping(Keys key, string expected)
    {
        var theme = new Theme();
        Assert.True(ShortcutResolver.TryMatch(theme, AltTabHook.ModShift, key, out string action));
        Assert.Equal(expected, action);
    }

    [Fact]
    public void ShiftDigitDoesNotAlsoMatchJumpShortcut()
    {
        var theme = new Theme();
        Assert.True(ShortcutResolver.TryMatch(theme, AltTabHook.ModShift | AltTabHook.ModAlt, Keys.D1, out string action));
        Assert.Equal("bookmark_save_1", action);
        Assert.False(ShortcutResolver.TryMatch(theme, AltTabHook.ModShift, Keys.W, out _));
    }

    [Fact]
    public void RebindReplacesDefaultKeyAndLegacyAlias()
    {
        var theme = new Theme();
        theme.SetShortcut("home", 0, (int)Keys.F);
        Assert.True(ShortcutResolver.TryMatch(theme, 0, Keys.F, out string action));
        Assert.Equal("home", action);
        Assert.False(ShortcutResolver.TryMatch(theme, 0, Keys.H, out _));
        Assert.False(ShortcutResolver.TryMatch(theme, 0, Keys.Home, out _));
    }

    [Fact]
    public void ModifierShortcutRequiresItsModifier()
    {
        var theme = new Theme();
        theme.SetShortcut("overview", AltTabHook.ModCtrl, (int)Keys.W);
        Assert.False(ShortcutResolver.TryMatch(theme, 0, Keys.W, out _));
        Assert.False(ShortcutResolver.TryMatch(theme, AltTabHook.ModAlt, Keys.W, out _));
        Assert.True(ShortcutResolver.TryMatch(theme, AltTabHook.ModCtrl, Keys.W, out string action));
        Assert.Equal("overview", action);
    }

    [Fact]
    public void EnsureShortcutsRestoresMissingDefaultsButKeepsCustomBindings()
    {
        var theme = new Theme();
        theme.Shortcuts.Remove("overview");
        theme.SetShortcut("home", AltTabHook.ModCtrl, (int)Keys.H);
        theme.Shortcuts["center"] = new KeyChord { Mods = 0, Key = 0 };

        theme.EnsureShortcuts();

        Assert.True(theme.Shortcuts.ContainsKey("overview"));
        Assert.Equal(0x57, theme.Shortcuts["overview"].Key);
        Assert.Equal(AltTabHook.ModCtrl, theme.Shortcuts["home"].Mods);
        Assert.Equal((int)Keys.C, theme.Shortcuts["center"].Key);
    }

    [Fact]
    public void ThemeJsonRoundTripPreservesShortcutsAndNewSettings()
    {
        var theme = new Theme();
        theme.SetShortcut("overview", AltTabHook.ModCtrl, (int)Keys.O);
        theme.GestureFourFingerTap = false;
        theme.DownscalePreviews = false;
        theme.PreviewDownscaleThreshold = 12;
        theme.PreviewDownscalePercent = 40;
        theme.BatterySaver = true;
        theme.BatterySaverAuto = false;

        string json = System.Text.Json.JsonSerializer.Serialize(theme);
        var back = System.Text.Json.JsonSerializer.Deserialize<Theme>(json)!;
        back.EnsureShortcuts();

        Assert.Equal(AltTabHook.ModCtrl, back.GetShortcut("overview").Mods);
        Assert.Equal((int)Keys.O, back.GetShortcut("overview").Key);
        Assert.False(back.GestureFourFingerTap);
        Assert.False(back.DownscalePreviews);
        Assert.Equal(12, back.PreviewDownscaleThreshold);
        Assert.Equal(40, back.PreviewDownscalePercent);
        Assert.True(back.BatterySaver);
        Assert.False(back.BatterySaverAuto);
        Assert.Equal((int)Keys.D1, back.GetShortcut("bookmark_jump_1").Key);
    }

    [Fact]
    public void OldThemeJsonWithoutShortcutsGetsDefaults()
    {
        var back = System.Text.Json.JsonSerializer.Deserialize<Theme>("{\"ShowDots\":false}")!;
        back.EnsureShortcuts();

        Assert.False(back.ShowDots);
        Assert.True(back.DownscalePreviews);
        Assert.True(back.GestureThreeFingerSwipes);
        Assert.Equal(0x57, back.GetShortcut("overview").Key);
        Assert.Equal(AltTabHook.ModShift, back.GetShortcut("bookmark_save_1").Mods);
    }
}
