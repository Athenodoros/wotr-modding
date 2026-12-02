using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Localization;
using Kingmaker.Modding;
using UnityEngine;

namespace ModTemplate
{
    /// <summary>
    /// Runtime part of the mod. Content itself is native game blueprints (.jbp in Blueprints/,
    /// strings in Localization/), compiled from content/*.json by tools/compile_content.py and loaded by
    /// Owlcat's mod loader. This code only does what blueprints can't:
    ///  - logging to &lt;Name&gt;.log in the mod folder (readable on a player's machine),
    ///  - starting our root etude in every save (Bootstrap),
    ///  - installing and binding our custom portraits,
    ///  - giving our units their names (a unit's name is a Unity asset, not blueprint data),
    ///  - optional features driven by ids.json: interjections, hub fights, companion builds and dolls,
    ///    loading screens,
    ///  - dev console commands (only reachable with cheats enabled, e.g. with the WotrBridge dev mod).
    /// Every step is guarded: a failure is logged and that feature is skipped; it never breaks a save.
    /// </summary>
    public static class Main
    {
        internal static ContentIds Ids = new ContentIds();
        internal static string ModPath;
        internal static string Name = "ModTemplate";
        internal static string Prefix => Ids.Prefix;

        [OwlcatModificationEnterPoint]
        public static void Load(OwlcatModification modification)
        {
            ModPath = modification.Path;
            Name = modification.Manifest?.UniqueName ?? Name;
            Log.Init(ModPath, Name);
            Log.Info(Name + " " + modification.Manifest?.Version + " loading from " + ModPath);
            Log.Guard("read ids.json", () => Ids = ContentIds.Load(Path.Combine(ModPath, "ids.json")));
            Log.Info("content: " + Ids.GuidById.Count + " blueprints");
            Log.Guard("install portraits", Portraits.Install);
            Log.Guard("read loading screens", () => LoadingScreens.Load(ModPath));
            Log.Guard("patch", () =>
            {
                var h = new Harmony(Main.Name);
                h.Patch(AccessTools.PropertyGetter(typeof(BlueprintUnit), nameof(BlueprintUnit.CharacterName)),
                        postfix: new HarmonyMethod(typeof(UnitNames), nameof(UnitNames.Postfix)));
                h.Patch(AccessTools.Method(typeof(Kingmaker.Blueprints.JsonSystem.BlueprintsCache), "Init"),
                        postfix: new HarmonyMethod(typeof(Main), nameof(AfterBlueprintsLoaded)));
            });
            Log.Guard("patch loading screens", () => LoadingScreens.Patch(new Harmony(Main.Name + ".loading")));
            Log.Guard("patch interjections", () => Interjections.Patch(new Harmony(Main.Name + ".interjections")));
            Log.Guard("subscribe", () => Kingmaker.PubSubSystem.EventBus.Subscribe(new Bootstrap()));
            DevEvents.Record("mod_loaded", new { blueprints = Ids.GuidById.Count });
        }

        public static void AfterBlueprintsLoaded()
        {
            Log.Guard("verify content", () =>
            {
                int missing = 0;
                foreach (var kv in Ids.GuidById)
                {
                    if (ResourcesLibrary.TryGetBlueprint(BlueprintGuid.Parse(kv.Value)) == null)
                    {
                        missing++;
                        Log.Warn("blueprint not loaded: " + kv.Key + " " + kv.Value);
                    }
                }
                SelfTest.MissingBlueprints = missing;
                Log.Info("content check: " + (Ids.GuidById.Count - missing) + "/" + Ids.GuidById.Count + " blueprints loaded");
                DevEvents.Record("content_checked", new { total = Ids.GuidById.Count, missing });
            });
            Log.Guard("register dev commands", DevCommands.Register);
            Log.Guard("register build commands", CompanionBuilds.Register);
            Log.Guard("register care commands", CompanionCare.Register);
            Log.Guard("bind portraits", Portraits.Bind);
        }
    }

    /// <summary>
    /// Starts our content in any save: on every area load, if our root etude hasn't started yet, start
    /// it (it starts all "autostart" etudes, which carry the actual triggers). Idempotent.
    /// </summary>
    internal sealed class Bootstrap : Kingmaker.PubSubSystem.IAreaHandler
    {
        public void OnAreaBeginUnloading() { }

        public void OnAreaDidLoad()
        {
            Log.Guard("bootstrap", () =>
            {
                if (!Main.Ids.GuidById.TryGetValue(Main.Ids.RootId, out var guid)) { Log.Warn("no root etude in content"); return; }
                var root = ResourcesLibrary.TryGetBlueprint<Kingmaker.AreaLogic.Etudes.BlueprintEtude>(BlueprintGuid.Parse(guid));
                var etudes = Game.Instance.Player?.EtudesSystem;
                if (root == null || etudes == null) { Log.Warn("bootstrap: root etude or etude system missing"); return; }
                var area = Game.Instance.CurrentlyLoadedArea?.name;
                if (etudes.EtudeIsNotStarted(root))
                {
                    etudes.StartEtude(root);
                    etudes.UpdateEtudes();
                    Log.Info("bootstrap: started root etude in " + area);
                    DevEvents.Record("content_started", new { area });
                }
                SelfTest.RunOnce();
                HubFight.Ensure();
                CompanionCare.Ensure();
                Log.Guard("loading snapshot", LoadingScreens.Snapshot);
                foreach (var kv in Main.Ids.TypeById)
                {
                    if (kv.Value != "BlueprintEtude") continue;
                    var e = ResourcesLibrary.TryGetBlueprint<Kingmaker.AreaLogic.Etudes.BlueprintEtude>(BlueprintGuid.Parse(Main.Ids.GuidById[kv.Key]));
                    if (e != null)
                        Log.Info("etude " + kv.Key + ": " + (etudes.EtudeIsNotStarted(e) ? "not started" : etudes.EtudeIsCompleted(e) ? "completed" : "started") + " (area " + area + ")");
                }
            });
        }
    }

    /// <summary>Our units have no LocalizedName asset; resolve their name from "&lt;prefix&gt;.&lt;id&gt;.name".</summary>
    internal static class UnitNames
    {
        public static void Postfix(BlueprintUnit __instance, ref string __result)
        {
            try
            {
                if (!Main.Ids.IdByGuid.TryGetValue(__instance.AssetGuid.ToString(), out var id)) return;
                var text = LocalizationManager.CurrentPack?.GetText(Main.Prefix + "." + id + ".name", false);
                if (!string.IsNullOrEmpty(text)) __result = text;
            }
            catch (Exception e) { Log.Error(e, "unit name"); }
        }
    }

    /// <summary>Copies Portraits/&lt;id&gt;/*.png from the mod into the game's custom portrait folder.</summary>
    internal static class Portraits
    {
        public static void Install()
        {
            var src = Path.Combine(Main.ModPath, "Portraits");
            if (!Directory.Exists(src)) return;
            var dst = Path.Combine(Application.persistentDataPath, "Portraits");
            int copied = 0;
            foreach (var dir in Directory.GetDirectories(src))
            {
                var target = Path.Combine(dst, Path.GetFileName(dir));
                Directory.CreateDirectory(target);
                foreach (var f in Directory.GetFiles(dir, "*.png"))
                {
                    var t = Path.Combine(target, Path.GetFileName(f));
                    if (File.Exists(t) && new FileInfo(t).Length == new FileInfo(f).Length) continue;
                    File.Copy(f, t, true);
                    copied++;
                }
            }
            Log.Info("portraits: " + copied + " file(s) installed into " + dst);
        }

        /// <summary>
        /// Points our BlueprintPortraits at their custom folders. Must run after blueprints load: PortraitData's
        /// custom id is private (the blueprint serializer can't set it) and its constructor needs
        /// CustomPortraitsManager, which isn't ready while mods load.
        /// </summary>
        public static void Bind()
        {
            int bound = 0;
            foreach (var kv in Main.Ids.PortraitById)
            {
                var bp = ResourcesLibrary.TryGetBlueprint<BlueprintPortrait>(BlueprintGuid.Parse(Main.Ids.GuidById[kv.Key]));
                if (bp == null) { Log.Warn("portrait blueprint missing: " + kv.Key); continue; }
                if (!File.Exists(Path.Combine(Application.persistentDataPath, "Portraits", kv.Value, "Medium.png")))
                    Log.Warn("portrait images missing for " + kv.Value + " (will show the default silhouette)");
                bp.Data = new PortraitData(kv.Value);
                bound++;
            }
            SelfTest.PortraitsBound = bound;
            Log.Info("portraits: bound " + bound + "/" + Main.Ids.PortraitById.Count);
        }
    }

    /// <summary>
    /// Console commands for testing. Registered through SmartConsole, which only accepts them in dev
    /// builds or when WotrBridge's registration patch is active, so players never see them.
    /// </summary>
    internal static class DevCommands
    {
        public static void Register()
        {
            SmartConsole.RegisterCommand(Main.Prefix + "_list", "List this mod's blueprints: " + Main.Prefix + "_list [type filter]", line =>
            {
                var filter = line.Split(' ').Skip(1).FirstOrDefault();
                foreach (var kv in Main.Ids.GuidById.OrderBy(k => k.Key))
                {
                    var type = Main.Ids.TypeById[kv.Key];
                    if (filter == null || type.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        SmartConsole.Print(kv.Key + " " + kv.Value + " " + type);
                }
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_state", Main.Prefix + "_state: our flags, etudes and queued camp scenes", line =>
            {
                var player = Game.Instance.Player;
                SmartConsole.Print("chapter " + player.Chapter);
                foreach (var kv in Main.Ids.TypeById.OrderBy(k => k.Key))
                {
                    var guid = BlueprintGuid.Parse(Main.Ids.GuidById[kv.Key]);
                    if (kv.Value == "BlueprintUnlockableFlag")
                    {
                        var f = ResourcesLibrary.TryGetBlueprint<Kingmaker.Blueprints.BlueprintUnlockableFlag>(guid);
                        SmartConsole.Print("flag " + kv.Key + " = " + (f == null ? "?" : player.UnlockableFlags.IsUnlocked(f) ? player.UnlockableFlags.GetFlagValue(f).ToString() : "locked"));
                    }
                    else if (kv.Value == "BlueprintEtude")
                    {
                        var e = ResourcesLibrary.TryGetBlueprint<Kingmaker.AreaLogic.Etudes.BlueprintEtude>(guid);
                        SmartConsole.Print("etude " + kv.Key + " = " + (e == null ? "?" : player.EtudesSystem.EtudeIsNotStarted(e) ? "not started" : player.EtudesSystem.EtudeIsCompleted(e) ? "completed" : "started"));
                    }
                }
                foreach (var enc in player.Camping.ExtraEncounters)
                    SmartConsole.Print("camp " + (enc == null ? "null" : Main.Ids.IdByGuid.TryGetValue(enc.AssetGuid.ToString(), out var id) ? id : enc.name));
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_portrait", Main.Prefix + "_portrait <name part>: how a unit's portrait resolves", line =>
            {
                var part = string.Join(" ", line.Split(' ').Skip(1));
                foreach (var u in Game.Instance.State.Units)
                {
                    if (u.CharacterName == null || u.CharacterName.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var ui = u.UISettings;
                    var bp = ui.PortraitBlueprint;
                    var d = ui.Portrait;
                    SmartConsole.Print(u.CharacterName + ": unitBp.m_Portrait=" + (u.Blueprint.PortraitSafe?.name) + " ui.bp=" + bp?.name
                        + " raw=" + ui.PortraitBlueprintRaw?.name + " customRaw=" + (ui.CustomPortraitRaw?.CustomId ?? "null")
                        + " data.custom=" + d?.IsCustom + " id=" + d?.CustomId
                        + " half=" + d?.HalfLengthPortrait?.name + " handle=" + (d?.HalfPortraitHandle != null));
                }
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_flag", Main.Prefix + "_flag <flag id> <value>: unlock one of our flags with a value (tests)", line =>
            {
                var parts = line.Split(' ');
                if (parts.Length < 3 || !Main.Ids.GuidById.TryGetValue(parts[1], out var g) || !int.TryParse(parts[2], out var v))
                { SmartConsole.Print("usage: " + Main.Prefix + "_flag <flag id> <int>"); return; }
                var f = ResourcesLibrary.TryGetBlueprint<Kingmaker.Blueprints.BlueprintUnlockableFlag>(BlueprintGuid.Parse(g));
                if (f == null) { SmartConsole.Print(parts[1] + " is not a flag"); return; }
                Game.Instance.Player.UnlockableFlags.Unlock(f);
                Game.Instance.Player.UnlockableFlags.SetFlagValue(f, v);
                SmartConsole.Print("flag " + parts[1] + " = " + v);
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_unit", Main.Prefix + "_unit <name part>: faction / hostility / combat state", line =>
            {
                var part = string.Join(" ", line.Split(' ').Skip(1));
                foreach (var u in Game.Instance.State.Units)
                {
                    if (u.CharacterName == null || u.CharacterName.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    SmartConsole.Print(u.CharacterName + ": faction=" + u.Faction?.name + " enemy=" + u.IsPlayersEnemy
                        + " inCombat=" + u.CombatState.IsInCombat + " inGame=" + u.IsInGame + " visible=" + u.IsVisibleForPlayer
                        + " dead=" + u.Descriptor.State.IsDead + " hp=" + u.HPLeft + " brainAI=" + (u.Brain?.Blueprint?.name));
                }
            });

            // <prefix>_camp [id]: list queued camp scenes with whether their conditions pass now, or play one the way a
            // successful rest would (skips the rest and its random roll; tests use it for scene content).
            SmartConsole.RegisterCommand(Main.Prefix + "_camp", Main.Prefix + "_camp [camp scene id]: list queued camp scenes, or play one now", line =>
            {
                var id = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
                var queue = Game.Instance.Player.Camping.ExtraEncounters;
                if (id == null)
                {
                    foreach (var enc in queue.ToList())
                        SmartConsole.Print("camp " + ((Main.Ids.IdByGuid.TryGetValue(enc.AssetGuid.ToString(), out var eid) ? eid : enc.name)) + " chance=" + enc.Chance
                                           + " conditions=" + (enc.Conditions.Check() ? "pass" : "fail"));
                    SmartConsole.Print("camp queue: " + queue.Count);
                    return;
                }
                var match = queue.FirstOrDefault(e => Main.Ids.IdByGuid.TryGetValue(e.AssetGuid.ToString(), out var eid2) && eid2 == id);
                if (match == null) { SmartConsole.Print(Main.Prefix + "_camp: " + id + " is not queued"); return; }
                if (!match.Conditions.Check()) { SmartConsole.Print(Main.Prefix + "_camp: " + id + " conditions fail"); return; }
                Log.Info("dev camp play " + id);
                match.EncounterActions.Run();
                SmartConsole.Print(Main.Prefix + "_camp: played " + id);
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_loading", Main.Prefix + "_loading [tip N | picture N]: list loading tips/pictures, or force one for the next load", line =>
            {
                var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
                if (a.Length == 2 && int.TryParse(a[1], out var n))
                {
                    if (a[0] == "tip") LoadingScreens.ForceHint = n; else LoadingScreens.ForcePicture = n;
                    SmartConsole.Print(Main.Prefix + "_loading: next load shows " + a[0] + " " + n);
                    return;
                }
                LoadingScreens.Snapshot();   // listing reflects the current state
                SmartConsole.Print(LoadingScreens.Describe());
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_gold", Main.Prefix + "_gold <amount>: give the party gold (tests take gold routes instead of dice)", line =>
            {
                if (!long.TryParse(line.Split(' ').Skip(1).FirstOrDefault(), out var n)) { SmartConsole.Print("usage: " + Main.Prefix + "_gold <amount>"); return; }
                Game.Instance.Player.GainMoney(n);
                SmartConsole.Print(Main.Prefix + "_gold: party has " + Game.Instance.Player.Money);
            });

            SmartConsole.RegisterCommand(Main.Prefix + "_spawn", Main.Prefix + "_spawn <unit id>: spawn one of our units next to the main character", line =>
            {
                var id = line.Split(' ').Skip(1).FirstOrDefault();
                if (id == null || !Main.Ids.GuidById.TryGetValue(id, out var guid)) { SmartConsole.Print("unknown id '" + id + "'"); return; }
                var bp = ResourcesLibrary.TryGetBlueprint<BlueprintUnit>(BlueprintGuid.Parse(guid));
                if (bp == null) { SmartConsole.Print(id + " is not a loaded BlueprintUnit"); return; }
                var main = Game.Instance.Player.MainCharacter.Value;
                var pos = main.Position + main.OrientationDirection * 2f;
                var unit = Game.Instance.EntityCreator.SpawnUnit(bp, pos, Quaternion.LookRotation(-main.OrientationDirection),
                                                                 Game.Instance.State.LoadedAreaState.MainState);
                SmartConsole.Print("spawned " + id + " uid=" + unit?.UniqueId + " name=" + unit?.CharacterName);
                Log.Info("dev spawn " + id + " → " + unit?.UniqueId);
                DevEvents.Record("unit_spawned", new { id, unit = unit?.UniqueId });
            });
        }
    }
}
