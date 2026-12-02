using System;
using System.Linq;
using Kingmaker;
using Kingmaker.Controllers.Rest;

namespace WotrBridge
{
    /// <summary>Console commands that drive game flows end-to-end tests need but can't click through.</summary>
    internal static class TestCommands
    {
        static int _pendingCampFrames;
        static int _frame;
        static bool _awaitResults;

        /// <summary>Called every frame by BridgeBehaviour: finishes bridge_rest once Rest mode is active.</summary>
        public static void Tick()
        {
            if ((++_frame & 63) == 0) FixCheatDefaults();
            if (_awaitResults) { TickResults(); return; }
            if (_pendingCampFrames <= 0) return;
            _pendingCampFrames--;
            try
            {
                if (Game.Instance.CurrentMode != Kingmaker.GameModes.GameModeType.Rest)
                {
                    if (_pendingCampFrames == 0) Main.Log.Log("bridge_rest: Rest mode never became active");
                    return;
                }
                _pendingCampFrames = 0;
                var rc = Game.Instance.RestController;
                var ok = rc.StartCamp();
                Main.Log.Log("bridge_rest: StartCamp=" + ok + " phase=" + rc.CurrentPhase);
                Main.EventLog.Record("rest_started", new { ok, area = Game.Instance.CurrentlyLoadedArea?.name });
                _awaitResults = ok;
            }
            catch (Exception e) { _pendingCampFrames = 0; Main.Log.Exception(e, "bridge_rest tick"); }
        }

        /// <summary>
        /// In release builds SmartConsole.Variable only stores its initial value when IsDevelopment, so with
        /// EnableCheats on, CheatsCommon.RandomEncounters reads false and RestController skips EVERY camping
        /// encounter (companion camp scenes included). Restore the intended default so tests see the game
        /// as a player does. (Players without EnableCheats are unaffected.)
        /// </summary>
        /// The game re-creates the variable when it registers cheats again (e.g. on game start), so this is
        /// re-applied whenever the variable object changes (checked from Tick, cheap).
        public static void FixCheatDefaults()
        {
            try
            {
                if (_randomEncProp == null)
                    _randomEncProp = typeof(Kingmaker.Game).Assembly.GetType("Kingmaker.Cheats.CheatsCommon")?.GetProperty("RandomEncounters");
                var v = _randomEncProp?.GetValue(null) as SmartConsole.Variable<bool>;
                if (v == null || ReferenceEquals(v, _fixedVar)) return;
                _fixedVar = v;
                v.Set(true);
                Main.Log.Log("FixCheatDefaults: random_enc = true");
            }
            catch (Exception e) { _randomEncProp = null; Main.Log.Exception(e, "FixCheatDefaults"); }
        }

        static System.Reflection.PropertyInfo _randomEncProp;
        static object _fixedVar;

        /// <summary>Everything RestController.TryRollRandomEncounter looks at before special (camp) encounters.</summary>
        static string EncounterDiagnostics()
        {
            var parts = new System.Collections.Generic.List<string>();
            void Add(string k, Func<object> v) { try { parts.Add(k + "=" + (v() ?? "null")); } catch (Exception e) { parts.Add(k + "=!" + e.GetType().Name); } }
            var rc = Game.Instance.RestController;
            var t = typeof(RestController);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            Add("cheats", () => Kingmaker.Utility.BuildModeUtility.IsCheatsEnabled);
            Add("random_enc", () => (typeof(Kingmaker.Game).Assembly.GetType("Kingmaker.Cheats.CheatsCommon")
                .GetProperty("RandomEncounters").GetValue(null) as SmartConsole.Variable<bool>)?.Get());
            Add("scripted", () => t.GetField("m_ScriptedRest", flags)?.GetValue(rc));
            Add("nightWatchDisabled", () => rc.NightWatchDisabled);
            Add("globalMap", () => Kingmaker.UI.Common.UIUtility.IsGlobalMap());
            Add("chanceIncrease", () => Game.Instance.LoadedAreaState.CampingEncounterChanceIncrease);
            Add("extra", () => Game.Instance.Player.Camping.ExtraEncounters.Count);
            return string.Join(" ", parts);
        }

        /// <summary>The results screen waits for the player to close it; close it like they would.</summary>
        static void TickResults()
        {
            try
            {
                var rc = Game.Instance.RestController;
                if (Game.Instance.CurrentMode != Kingmaker.GameModes.GameModeType.Rest) { _awaitResults = false; return; }
                if (rc.CurrentPhase != RestPhase.ShowingResults) return;
                _awaitResults = false;
                Main.Log.Log("bridge_rest: closing results");
                rc.FinishRest();
                Main.EventLog.Record("rest_finished", new { area = Game.Instance.CurrentlyLoadedArea?.name });
            }
            catch (Exception e) { _awaitResults = false; Main.Log.Exception(e, "bridge_rest results"); }
        }

        public static void Register()
        {
            // bridge_rest: the real camp flow (open camp → start resting), as if the player pressed Rest.
            // Night watch / encounter rolls / BlueprintCampingEncounter actions all run normally.
            // The autosave at the end is dropped by SaveGuard.
            // bridge_tp <unit name>: put the main character next to that unit (for screenshots / fog of war).
            SmartConsole.RegisterCommand("bridge_tp", "Teleport the main character next to a unit: bridge_tp <name>", line =>
            {
                try
                {
                    var name = string.Join(" ", line.Split(' ').Skip(1));
                    var target = Game.Instance.State.Units.FirstOrDefault(u => u.CharacterName == name);
                    if (target == null) { SmartConsole.Print("bridge_tp: no unit named '" + name + "'"); return; }
                    var main = Game.Instance.Player.MainCharacter.Value;
                    main.Position = target.Position + new UnityEngine.Vector3(1.5f, 0f, -1.5f);
                    SmartConsole.Print("bridge_tp: main character at " + main.Position);
                }
                catch (Exception e) { SmartConsole.Print("bridge_tp failed: " + e.Message); }
            });

            // bridge_kill <unit name>: kill every unit with that name the way the game's kill cheat does.
            // bridge_end_dialog: stop whatever dialog is open (test cleanup; base-game hub dialogs can loop forever).
            SmartConsole.RegisterCommand("bridge_end_dialog", "Stop the open dialog", line =>
            {
                try
                {
                    var dc = Game.Instance.DialogController;
                    var open = dc?.Dialog != null;
                    if (open) dc.StopDialog();
                    SmartConsole.Print("bridge_end_dialog: " + (open ? "stopped" : "none open"));
                }
                catch (Exception e) { SmartConsole.Print("bridge_end_dialog failed: " + e.Message); }
            });

            // bridge_combat: who is in combat, and who the game counts as the party's enemy.
            SmartConsole.RegisterCommand("bridge_combat", "List units in combat (enemies of the party marked)", line =>
            {
                try
                {
                    var main = Game.Instance.Player.MainCharacter.Value;
                    foreach (var u in Game.Instance.State.Units.Where(u => u.IsInCombat || (u.IsInGame && u.IsEnemy(main) && !u.Descriptor.State.IsDead)))
                        SmartConsole.Print("combat " + (u.IsEnemy(main) ? "ENEMY " : "      ") + u.CharacterName + " [" + u.Blueprint.name + "] faction=" + u.Faction?.name
                                           + " dead=" + u.Descriptor.State.IsDead + " inCombat=" + u.IsInCombat + " ingame=" + u.IsInGame);
                }
                catch (Exception e) { SmartConsole.Print("bridge_combat failed: " + e.Message); }
            });

            SmartConsole.RegisterCommand("bridge_kill", "Kill all units with a name: bridge_kill <name>", line =>
            {
                try
                {
                    // Combat auto-pauses, and the kill only lands while the game runs.
                    if (Game.Instance.IsPaused) { Game.Instance.IsPaused = false; SmartConsole.Print("bridge_kill: unpaused"); }
                    var name = string.Join(" ", line.Split(' ').Skip(1));
                    var kill = typeof(Kingmaker.Game).Assembly.GetType("Kingmaker.Cheats.CheatsCombat")
                        .GetMethod("KillUnit", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    int n = 0;
                    foreach (var u in Game.Instance.State.Units.Where(u => u.CharacterName == name && !u.Descriptor.State.IsDead).ToList())
                    { kill.Invoke(null, new object[] { u }); n++; }
                    SmartConsole.Print("bridge_kill: " + n + " killed");
                }
                catch (Exception e) { SmartConsole.Print("bridge_kill failed: " + (e.InnerException ?? e).Message); }
            });

            SmartConsole.RegisterCommand("bridge_rest", "Start a normal rest (camp + sleep) for tests", line =>
            {
                try
                {
                    if (!RestHelper.CanRest()) { SmartConsole.Print("bridge_rest: cannot rest here (combat or area disallows camping)"); return; }
                    var rc = Game.Instance.RestController;
                    FixCheatDefaults();
                    SmartConsole.Print("bridge_rest: " + EncounterDiagnostics());
                    rc.Start(null);
                    _pendingCampFrames = 300;   // StartMode takes effect on a later frame; Tick finishes it
                    SmartConsole.Print("bridge_rest: started=True (camp opening)");
                }
                catch (Exception e)
                {
                    SmartConsole.Print("bridge_rest failed: " + e.Message);
                    Main.Log.Exception(e, "bridge_rest");
                }
            });
        }
    }
}
