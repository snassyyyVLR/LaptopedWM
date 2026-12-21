using System.Windows.Forms;

namespace LaptopedWM.Core;

/// <summary>
/// Resolves configurable in-canvas shortcuts. Kept separate from OverlayForm so binding and
/// legacy-alias behavior is unit-testable.
/// </summary>
internal static class ShortcutResolver
{
    public static readonly string[] CanvasIds =
    {
        "overview", "home", "focus_fill", "center", "zoom_in", "zoom_out", "zoom_reset",
        "rearrange", "screenshot",
        "bookmark_jump_1", "bookmark_jump_2", "bookmark_jump_3", "bookmark_jump_4",
        "bookmark_save_1", "bookmark_save_2", "bookmark_save_3", "bookmark_save_4",
    };

    private static readonly Dictionary<string, KeyChord> Defaults = Theme.DefaultShortcuts();

    /// <summary>
    /// Zero-modifier shortcuts ignore Alt because Alt may still be held right after Alt+Tab opens
    /// the overlay. Shift and Ctrl are never ignored, so Shift+1 (save bookmark) and 1 (jump) do
    /// not collide.
    /// </summary>
    public static bool MatchesRequiredMods(int requiredMods, int mods) =>
        requiredMods == 0
            ? (mods & ~Native.AltTabHook.ModAlt) == 0
            : (mods & requiredMods) == requiredMods;

    public static bool IsDefaultShortcut(string id, KeyChord chord) =>
        Defaults.TryGetValue(id, out var d) && d.Mods == chord.Mods && d.Key == chord.Key;

    public static bool TryMatch(Theme theme, int mods, Keys key, out string action)
    {
        foreach (string id in CanvasIds)
        {
            KeyChord chord = theme.GetShortcut(id);
            if ((int)key == chord.Key && MatchesRequiredMods(chord.Mods, mods))
            {
                action = id;
                return true;
            }

            // Preserve the alternate keys the old hardcoded handler accepted, but only while the
            // primary binding is still untouched so a user rebind really replaces the old key.
            if (!IsDefaultShortcut(id, chord) || !MatchesRequiredMods(chord.Mods, mods))
                continue;

            bool alias = id switch
            {
                "home" => key == Keys.Home,
                "focus_fill" => key == Keys.M,
                "zoom_in" => key == Keys.Add,
                "zoom_out" => key == Keys.Subtract,
                "zoom_reset" => key == Keys.NumPad0 || key == Keys.Z,
                "bookmark_jump_1" => key == Keys.NumPad1,
                "bookmark_jump_2" => key == Keys.NumPad2,
                "bookmark_jump_3" => key == Keys.NumPad3,
                "bookmark_jump_4" => key == Keys.NumPad4,
                "bookmark_save_1" => key == Keys.NumPad1,
                "bookmark_save_2" => key == Keys.NumPad2,
                "bookmark_save_3" => key == Keys.NumPad3,
                "bookmark_save_4" => key == Keys.NumPad4,
                _ => false,
            };
            if (alias)
            {
                action = id;
                return true;
            }
        }

        action = "";
        return false;
    }
}
