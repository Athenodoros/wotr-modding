using System;
using Kingmaker.EntitySystem.Persistence;

namespace WotrBridge
{
    /// <summary>
    /// Test hygiene: while the dev bridge is loaded, the game may only write saves named
    /// "wotr_test_*". Autosaves (after rest, on area change), quicksaves and other saves are dropped,
    /// so tests never rotate over a player's own autosave slots or touch their Steam Cloud saves.
    /// Keep the bridge installed only while testing: it blocks a player's normal saves too (with an on-screen
    /// warning each time). tools/deploy.py --remove-dev uninstalls it.
    /// The game setting itself is not changed (that would persist to the player's settings).
    /// </summary>
    internal static class SaveGuard
    {
        public const string AllowedPrefix = "wotr_test_";

        public static void Install(HarmonyLib.Harmony harmony)
        {
            var m = HarmonyLib.AccessTools.Method(typeof(Kingmaker.Game), nameof(Kingmaker.Game.SaveGame),
                                                  new[] { typeof(SaveInfo), typeof(Action) });
            harmony.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(SaveGuard), nameof(Prefix)));
        }

        static bool Prefix(SaveInfo saveInfo)
        {
            try
            {
                var name = saveInfo?.Name ?? "";
                if (name.StartsWith(AllowedPrefix, StringComparison.Ordinal)) return true;
                Main.Log.Log("SaveGuard: blocked " + saveInfo?.Type + " save '" + name + "'");
                Main.EventLog.Record("save_blocked", new { type = saveInfo?.Type.ToString(), name });
                // Say so on screen: a player who forgot the dev bridge is installed must not lose progress silently.
                try { Kingmaker.UI.Common.UIUtility.SendWarning("Save NOT written: the WotrBridge test mod is installed and only allows saves named " + AllowedPrefix + "*. Remove it before playing normally."); }
                catch { }
                return false;
            }
            catch (Exception e)
            {
                // If in doubt, block: a lost test save is harmless, an overwritten player save is not.
                Main.Log.Exception(e, "SaveGuard");
                return false;
            }
        }
    }
}
