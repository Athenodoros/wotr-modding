using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Classes;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.ResourceLinks;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Class.LevelUp;
using Kingmaker.UnitLogic.Parts;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ModTemplate
{
    /// <summary>
    /// Keeps our companions in shape on every load, quietly, in exploration only:
    ///  - Rebuild: when a companion's build version (flag "&lt;id&gt;.build") is older than this mod's, respec it to
    ///    the current build at the same XP, using the game's own respec commit (UnitHelper.RespecOnCommit) on
    ///    a fresh unit levelled along the new plan. This fixes old picks, adds deity and background, and puts
    ///    the companion back on auto-level (the plan comes with the fresh unit).
    ///  - Doll: give a companion a dressable model (UnitPartDollData) if it has none, so armour shows and the
    ///    inventory doll works. Head/hair are stored as asset ids (index lists differ with owned DLC).
    /// Both only touch a companion whose model is loaded (respec needs the view). Failures are logged and
    /// leave the companion as it was.
    /// </summary>
    internal sealed class CompanionCare : MonoBehaviour
    {
        static CompanionCare _instance;
        float _next;
        // Kept apart so a failed rebuild doesn't also stop the doll.
        readonly HashSet<string> _failedRebuild = new HashSet<string>();
        readonly HashSet<string> _failedDoll = new HashSet<string>();
        static bool _patchesLogged;

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = new GameObject(Main.Name + ".CompanionCare");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<CompanionCare>();
        }

        static JObject Extra(string cid) => Main.Ids.Extra.TryGetValue(cid + ".unit", out var j) ? j : null;
        internal static int TargetVersion(string cid) => (int?)Extra(cid)?["build_version"] ?? 1;

        static BlueprintUnlockableFlag BuildFlag(string cid) =>
            Main.Ids.GuidById.TryGetValue(cid + ".build", out var g)
                ? ResourcesLibrary.TryGetBlueprint<BlueprintUnlockableFlag>(BlueprintGuid.Parse(g)) : null;

        internal static int CurrentVersion(string cid)
        {
            var f = BuildFlag(cid);
            var flags = Game.Instance.Player.UnlockableFlags;
            return f != null && flags.IsUnlocked(f) ? flags.GetFlagValue(f) : 0;
        }

        static void SetVersion(string cid, int v)
        {
            var f = BuildFlag(cid);
            if (f == null) return;
            var flags = Game.Instance.Player.UnlockableFlags;
            if (!flags.IsUnlocked(f)) flags.Unlock(f);
            flags.SetFlagValue(f, v);
        }

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 2f;
            try
            {
                if (!Game.HasInstance || Game.Instance.Player == null) return;
                if (Kingmaker.EntitySystem.Persistence.LoadingProcess.Instance.IsLoadingInProcess) return;
                if (Game.Instance.CurrentMode != Kingmaker.GameModes.GameModeType.Default) return;
                if (Game.Instance.Player.IsInCombat) return;
                // The game leaves LevelUpController set after a commit; only an open, uncommitted level-up counts.
                var luc = Game.Instance.LevelUpController;
                if (luc != null && !luc.Committed && !luc.Stopped) return;
                foreach (var u in CompanionBuilds.OurCompanions().ToList())
                {
                    var cid = CompanionBuilds.IdOf(u);
                    if (u.View == null) continue;
                    var have = CurrentVersion(cid);
                    var want = TargetVersion(cid);
                    if (have < want && u.Progression.CharacterLevel > 1 && !_failedRebuild.Contains(cid))
                    {
                        if (Rebuild(u)) SetVersion(cid, want); else _failedRebuild.Add(cid);
                        return;   // one per tick
                    }
                    if (have < want && u.Progression.CharacterLevel <= 1) SetVersion(cid, want);   // level 1: already on the new build
                    if (_failedDoll.Contains(cid)) continue;
                    if (u.Get<UnitPartDollData>()?.Default?.RacePreset != null && !u.Descriptor.ForceUseClassEquipment)
                    {
                        u.Descriptor.ForceUseClassEquipment = true;
                        u.View.UpdateClassEquipment(forceUpdate: true);
                        Log.Info("doll " + cid + ": class outfit on");
                    }
                    if (u.Get<UnitPartDollData>()?.Default?.RacePreset == null && Extra(cid)?["doll"] is JObject doll)
                    {
                        if (!ApplyDoll(u, doll)) _failedDoll.Add(cid);
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error(e, "companion care");
                _next = Time.unscaledTime + 30f;
            }
        }

        /// <summary>One line on a unit's levels, for the rebuild log: the cached level next to the sum of its class
        /// levels (a mismatch means a stale level cache), plans, and the AddClassLevels components it carries.</summary>
        internal static string LevelState(UnitEntityData t)
        {
            var p = t.Progression;
            int cs = p.Classes.Where(c => !c.CharacterClass.IsMythic).Sum(c => c.Level);
            int ms = p.Classes.Where(c => c.CharacterClass.IsMythic).Sum(c => c.Level);
            var prov = string.Join(", ", p.LevelUpPlanProviders.Select(x => (x.Component.CharacterClass?.name ?? "?") + "x" + x.Component.Levels));
            return $"level {p.CharacterLevel} (class levels {cs}) mythic {p.MythicLevel} (class levels {ms}) xp {p.Experience}"
                + $" plans {CompanionBuilds.PlanLevels(t).Count} race {p.Race?.name ?? "none"} canLevelUp {p.CanLevelUpNormal} providers [{prov}]";
        }

        /// <summary>The level counters are cached; if they disagree with the class levels, clear the cache.</summary>
        static void FixLevelCache(UnitEntityData t, string cid)
        {
            var p = t.Progression;
            int cs = p.Classes.Where(c => !c.CharacterClass.IsMythic).Sum(c => c.Level);
            int ms = p.Classes.Where(c => c.CharacterClass.IsMythic).Sum(c => c.Level);
            if (cs == p.CharacterLevel && ms == p.MythicLevel) return;
            Log.Warn($"rebuild {cid}: level cache {p.CharacterLevel}/{p.MythicLevel} but class levels {cs}/{ms}; resetting the cache");
            var tr = Traverse.Create(p);
            tr.Field("m_CharacterLevel").SetValue(null);
            tr.Field("m_MythicLevel").SetValue(null);
        }

        /// <summary>
        /// The game applies a companion's first level (and plans the rest) from AddClassLevels as the unit is
        /// created. If that didn't happen (levelling mods can prevent it), do what it would have done:
        /// call AddClassLevels.LevelUp for each non-mythic component, in order.
        /// </summary>
        static void ApplyClassLevelsDirectly(UnitEntityData temp, string cid)
        {
            var comps = temp.Progression.LevelUpPlanProviders.Select(x => (x.Component, x.Fact)).ToList();
            if (comps.Count == 0)
                comps = temp.Facts.List.OfType<UnitFact>()
                    .SelectMany(f => f.Blueprint.ComponentsArray.OfType<AddClassLevels>().Select(c => (c, f))).ToList();
            Log.Warn($"rebuild {cid}: the fresh unit has no class levels; applying {comps.Count(x => !x.Item1.CharacterClass.IsMythic)} AddClassLevels component(s) directly"
                + $" (player faction {temp.IsPlayerFaction}, no-plan flag {(bool)ContextData<AddClassLevels.DoNotCreatePlan>.Current}, plan holder {temp.Descriptor.Get<LevelUpPlanUnitHolder>() != null},"
                + $" level limit {temp.OriginalBlueprint.GetComponent<ClassLevelLimit>()?.LevelLimit})");
            // UnitDescriptor.Initialize adds the plan holder for AddClassLevels and removes it afterwards; do the same.
            temp.Descriptor.Ensure<LevelUpPlanUnitHolder>();
            try
            {
                foreach (var (c, fact) in comps)
                {
                    if (c.CharacterClass == null || c.CharacterClass.IsMythic) continue;
                    AddClassLevels.LevelUp(c, temp.Descriptor, c.Levels, fact);
                    Log.Info($"rebuild {cid}: applied {c.CharacterClass.name} x{c.Levels}: {LevelState(temp)}");
                }
            }
            finally { temp.Descriptor.Remove<LevelUpPlanUnitHolder>(); }
            FixLevelCache(temp, cid);
        }

        /// <summary>Dev test only: makes AddClassLevels skip on unit creation, reproducing that failure.</summary>
        internal static bool SimulateNoAutoLevels;
        static bool SkipOnActivate() => !SimulateNoAutoLevels;

        /// <summary>Once per session: which mods patch the methods a rebuild goes through (names the culprit on
        /// a machine we can't test on).</summary>
        static void LogPatches()
        {
            if (_patchesLogged) return;
            _patchesLogged = true;
            var targets = new (Type type, string[] names)[]
            {
                (typeof(AddClassLevels), new[] { "OnActivate", "OnTurnOn", "LevelUp", "AddLevel", "PerformSelections", "GetLevels" }),
                (typeof(UnitProgressionData), new[] { "SetupLevelsIfNecessary", "AddClassLevel", "get_CharacterLevel", "get_MythicLevel", "get_CanLevelUpNormal", "GetNextLevelPlan", "AdvanceExperienceTo", "AddLevelPlan", "DropLevelPlans" }),
                (typeof(LevelUpController), new[] { "Start", "ApplyLevelup", "Commit", "ApplyLevelUpPlanOneStep", "ApplyMythicUpPlanOneStep", "ApplyLevelUpPlan", "IsPlanEnabled", "SelectClass" }),
                (typeof(Game), new[] { "CreateUnitVacuum" }),
                (typeof(UnitDescriptor), new[] { "Initialize" }),
                (typeof(UnitHelper), new[] { "RespecOnCommit", "Respec" }),
                (typeof(Kingmaker.UnitLogic.Class.LevelUp.Actions.SelectClass), new[] { "Apply" }),
                (typeof(Kingmaker.UnitLogic.Class.LevelUp.Actions.ApplyClassMechanics), new[] { "Apply" }),
                (typeof(LevelUpPlanUnitHolder), new[] { "RequestPlan" }),
            };
            var sb = new System.Text.StringBuilder("patches on rebuild path:");
            int n = 0;
            foreach (var (type, names) in targets)
            {
                foreach (var m in AccessTools.GetDeclaredMethods(type).Where(m => names.Contains(m.Name)))
                {
                    var info = Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    string L(IEnumerable<Patch> ps) => string.Join(", ", ps.Select(p => p.owner + ":" + p.PatchMethod?.DeclaringType?.FullName));
                    sb.Append($"\n  {type.Name}.{m.Name}({m.GetParameters().Length}) pre[{L(info.Prefixes)}] post[{L(info.Postfixes)}] trans[{L(info.Transpilers)}] fin[{L(info.Finalizers)}]");
                    n++;
                }
            }
            if (n == 0) sb.Append(" none");
            Log.Info(sb.ToString());
        }

        /// <summary>Respec to the current build at the same XP and mythic XP, without UI (see class comment).
        /// Written for this mod: it prepares a preview unit through the game's public APIs and hands it to the game's
        /// own respec commit, rather than re-implementing the respec. Keep it to that.</summary>
        internal static bool Rebuild(UnitEntityData target)
        {
            var cid = CompanionBuilds.IdOf(target);
            try { LogPatches(); } catch (Exception e) { Log.Error(e, "log patches"); }
            try
            {
                Log.Info($"rebuild {cid}: from v{CurrentVersion(cid)} level {target.Progression.CharacterLevel} mythic {target.Progression.MythicLevel}\n" + CompanionBuilds.Describe(target));
                UnitEntityData temp;
                using (ContextData<UnitEntityData.DoNotCreateItems>.Request())
                    temp = Game.Instance.CreateUnitVacuum(target.OriginalBlueprint);
                Log.Info($"rebuild {cid}: fresh unit: {LevelState(temp)}");
                FixLevelCache(temp, cid);
                if (temp.Progression.CharacterLevel == 0)
                {
                    ApplyClassLevelsDirectly(temp, cid);
                    Log.Info($"rebuild {cid}: after direct class levels: {LevelState(temp)}");
                }
                temp.PreviewOf = target;
                temp.Progression.AdvanceExperienceTo(target.Progression.Experience, log: false);
                temp.Progression.AdvanceMythicExperience(target.Progression.MythicExperience, log: false);
                if (!Game.Instance.Player.Campaign.AllowMythicChange)
                    temp.Progression.SetObligatoryMythicClasses(target.Progression.ClassesOrder.Where(c => c.IsMythic));
                temp.Alignment.CopyFrom(target.Alignment);
                // Same levels as now; any pending level-ups stay for the normal (auto-)level-up.
                int lv = CompanionBuilds.LevelUp(temp, target.Progression.CharacterLevel - temp.Progression.CharacterLevel, mythic: false);
                FixLevelCache(temp, cid);
                int mr = CompanionBuilds.LevelUp(temp, target.Progression.MythicLevel - temp.Progression.MythicLevel, mythic: true);
                FixLevelCache(temp, cid);
                if (temp.Progression.CharacterLevel < target.Progression.CharacterLevel || temp.Progression.MythicLevel < target.Progression.MythicLevel)
                {
                    Log.Warn($"rebuild {cid}: new build only reached level {temp.Progression.CharacterLevel} mythic {temp.Progression.MythicLevel}; leaving the companion as it is\n  {LevelState(temp)}\n" + CompanionBuilds.Describe(temp));
                    return false;
                }
                var pets = target.Pets.Select(p => p.Entity).Where(p => p != null).ToArray();
                AccessTools.Method(typeof(UnitHelper), "RespecOnCommit").Invoke(null, new object[] { target, temp, pets, null });
                Log.Info($"rebuild {cid}: done (+{lv} levels, +{mr} mythic on the new build)\n" + CompanionBuilds.Describe(target));
                DevEvents.Record("companion_rebuilt", new { id = cid, level = target.Progression.CharacterLevel });
                return true;
            }
            catch (Exception e)
            {
                Log.Error(e, "rebuild " + cid);
                return false;
            }
        }

        static EquipmentEntityLink Link(string id) => string.IsNullOrEmpty(id) ? null : new EquipmentEntityLink { AssetId = id };

        /// <summary>
        /// Build a DollState from the companion's race and gender, apply our choices, store it as the unit's
        /// default doll and rebuild the model. doll: {head, hair, beard (asset ids), hair_color, skin, eyes,
        /// preset, equip, equip2 (indices)}; missing parts keep the race defaults.
        /// </summary>
        internal static bool ApplyDoll(UnitEntityData u, JObject doll)
        {
            var cid = CompanionBuilds.IdOf(u);
            try
            {
                var race = u.Progression.Race;
                if (race == null) { Log.Warn("doll " + cid + ": no race"); return false; }
                var ds = new DollState();
                ds.SetRace(race);
                ds.SetGender(u.Gender);
                var cls = u.Progression.Classes.FirstOrDefault()?.CharacterClass;
                if (cls != null) ds.SetClass(cls);
                int I(string k) => (int?)doll[k] ?? -1;
                if (I("preset") >= 0 && I("preset") < race.Presets.Length) ds.SetRacePreset(race.Presets[I("preset")]);
                if (Link((string)doll["head"]) is EquipmentEntityLink h && h.Load() != null) ds.SetHead(h);
                if (Link((string)doll["hair"]) is EquipmentEntityLink hr && hr.Load() != null) ds.SetHair(hr);
                if (Link((string)doll["beard"]) is EquipmentEntityLink b && b.Load() != null) ds.SetBeard(b);
                if (I("hair_color") >= 0) ds.SetHairColor(I("hair_color"));
                if (I("skin") >= 0) ds.SetSkinColor(I("skin"));
                if (I("eyes") >= 0) ds.SetEyesColor(I("eyes"));
                if (I("equip") >= 0 || I("equip2") >= 0) ds.SetEquipColors(I("equip"), I("equip2"));
                var data = ds.CreateData();
                if (data.RacePreset == null) { Log.Warn("doll " + cid + ": no race preset"); return false; }
                u.Ensure<UnitPartDollData>().SetDefault(data);
                // Story companions don't wear their class outfit under armour unless forced (UseClassEquipment is
                // true only for custom companions); without it a doll shows bare legs. Saved with the unit.
                u.Descriptor.ForceUseClassEquipment = true;
                RefreshView(u);
                Log.Info($"doll {cid}: {race.name} {u.Gender}, {data.EquipmentEntityIds.Count} parts");
                DevEvents.Record("companion_doll", new { id = cid });
                return true;
            }
            catch (Exception e)
            {
                Log.Error(e, "doll " + cid);
                return false;
            }
        }

        /// <summary>Replace the unit's model with a fresh one (what the respec commit does).</summary>
        internal static void RefreshView(UnitEntityData u)
        {
            var view = u.View;
            if (view == null) return;
            var parent = view.transform.parent;
            u.DetachView();
            view.DestroyViewObject();
            u.AttachToViewOnLoad(null);
            if (u.View != null && parent != null) u.View.transform.SetParent(parent, worldPositionStays: true);
            // A view attached after the items are already worn doesn't draw them: redo class outfit and gear.
            if (u.View != null)
            {
                u.View.UpdateClassEquipment(forceUpdate: true);
                u.View.UpdateBodyEquipmentVisibility();
            }
        }

        /// <summary>Middle colour of a ramp texture as #rrggbb (ramps aren't CPU-readable, so blit first).</summary>
        static string Swatch(Texture2D t)
        {
            if (t == null) return "-";
            var rt = RenderTexture.GetTemporary(t.width, t.height, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(t, rt);
                RenderTexture.active = rt;
                var c = new Texture2D(t.width, t.height, TextureFormat.RGBA32, false);
                c.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0);
                c.Apply();
                var px = c.GetPixel(t.width / 2, t.height / 2);
                UnityEngine.Object.Destroy(c);
                return "#" + ColorUtility.ToHtmlStringRGB(px);
            }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }

        internal static void Register()
        {
            SmartConsole.RegisterCommand(Main.Prefix + "_rebuild", Main.Prefix + "_rebuild <name or id> [simulate-noacl]: respec a companion to the current build now (simulate-noacl: as if AddClassLevels skipped on the fresh unit)", line =>
            {
                var u = CompanionBuilds.Find(line.Split(' ').Skip(1).FirstOrDefault() ?? "");
                if (u == null) { SmartConsole.Print(Main.Prefix + "_rebuild: no companion matches"); return; }
                var cid = CompanionBuilds.IdOf(u);
                bool simulate = line.Contains("simulate-noacl");
                Harmony h = null;
                if (simulate)
                {
                    h = new Harmony(Main.Name + ".test");
                    h.Patch(AccessTools.Method(typeof(AddClassLevels), "OnActivate"), prefix: new HarmonyMethod(typeof(CompanionCare), nameof(SkipOnActivate)));
                    SimulateNoAutoLevels = true;
                }
                bool ok;
                try { ok = Rebuild(u); }
                finally { SimulateNoAutoLevels = false; h?.UnpatchAll(Main.Name + ".test"); }
                if (ok) SetVersion(cid, TargetVersion(cid));
                SmartConsole.Print(Main.Prefix + "_rebuild: " + cid + (ok ? " rebuilt" : " FAILED (see the mod log)") + "\n" + CompanionBuilds.Describe(u));
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_doll", Main.Prefix + "_doll <name> [list | key value ...]: show face options, or set head/hair/beard (index) and hair_color/skin/eyes/preset/equip/equip2", line =>
            {
                var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
                var u = a.Length > 0 ? CompanionBuilds.Find(a[0]) : null;
                if (u == null) { SmartConsole.Print(Main.Prefix + "_doll: no companion matches"); return; }
                var race = u.Progression.Race;
                var opts = u.Gender == Gender.Male ? race.MaleOptions : race.FemaleOptions;
                if (a.Length == 1 || a[1] == "list")
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"{race.name} {u.Gender}: {opts.Heads.Length} heads, {opts.Hair.Length} hair, {opts.Beards.Length} beards, {race.Presets.Length} presets");
                    string Names(EquipmentEntityLink[] l) => string.Join(", ", l.Select((x, i) => i + ":" + (x.Load()?.name ?? "?")));
                    sb.AppendLine("heads: " + Names(opts.Heads));
                    sb.AppendLine("hair: " + Names(opts.Hair));
                    if (opts.Beards.Length > 0) sb.AppendLine("beards: " + Names(opts.Beards));
                    var ds = new DollState();
                    ds.SetRace(race); ds.SetGender(u.Gender);
                    sb.AppendLine("hair_color: " + string.Join(" ", ds.GetHairRamps().Select((t, i) => i + ":" + Swatch(t))));
                    sb.AppendLine("skin: " + string.Join(" ", ds.GetSkinRamps().Select((t, i) => i + ":" + Swatch(t))));
                    sb.AppendLine("eyes: " + string.Join(" ", ds.GetEyesColorRamps().Select((t, i) => i + ":" + Swatch(t))));
                    SmartConsole.Print(sb.ToString());
                    Log.Info("doll options " + CompanionBuilds.IdOf(u) + ":\n" + sb);
                    return;
                }
                var doll = (Extra(CompanionBuilds.IdOf(u))?["doll"] as JObject)?.DeepClone() as JObject ?? new JObject();
                for (int i = 1; i + 1 < a.Length; i += 2)
                {
                    if (!int.TryParse(a[i + 1], out var n)) continue;
                    switch (a[i])
                    {
                        case "head": doll["head"] = opts.Heads.ElementAtOrDefault(n)?.AssetId; break;
                        case "hair": doll["hair"] = opts.Hair.ElementAtOrDefault(n)?.AssetId; break;
                        case "beard": doll["beard"] = opts.Beards.ElementAtOrDefault(n)?.AssetId; break;
                        default: doll[a[i]] = n; break;
                    }
                }
                bool ok = ApplyDoll(u, doll);
                SmartConsole.Print(Main.Prefix + "_doll: " + (ok ? "applied " : "FAILED ") + doll.ToString(Newtonsoft.Json.Formatting.None));
            });
        }
    }
}
