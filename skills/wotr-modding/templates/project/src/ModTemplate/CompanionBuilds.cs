using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Classes;
using Kingmaker.Blueprints.Classes.Selection;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Class.LevelUp;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Parts;

namespace ModTemplate
{
    /// <summary>
    /// Build verification and repair helpers for our companions (dev commands <prefix>_build, <prefix>_levelup,
    /// <prefix>_buildsim, and the on-load repair). Background: a companion's level-up plan comes from the
    /// AddClassLevels on its "levels" feature. Plans for levels 2-20 are computed once, when the unit is
    /// created, and saved in UnitProgressionData.m_LevelPlans. Mythic plans are computed live. A manual pick
    /// during level-up drops the remaining plan (LevelUpController.Commit → DropLevelPlans).
    /// </summary>
    internal static class CompanionBuilds
    {
        internal static IEnumerable<string> CompanionIds =>
            Main.Ids.GuidById.Keys.Where(k => k.EndsWith(".unit") && Main.Ids.GuidById.ContainsKey(k.Substring(0, k.Length - 5) + ".levels"))
                .Select(k => k.Substring(0, k.Length - 5));

        internal static string IdOf(UnitEntityData u)
        {
            var g = u?.OriginalBlueprint?.AssetGuid.ToString();
            return CompanionIds.FirstOrDefault(id => Main.Ids.GuidById[id + ".unit"] == g);
        }

        internal static IEnumerable<UnitEntityData> OurCompanions() =>
            Game.Instance.Player.AllCrossSceneUnits.Where(u => IdOf(u) != null).Distinct();

        internal static UnitEntityData Find(string part) =>
            OurCompanions().FirstOrDefault(u => IdOf(u) == part
                || (u.CharacterName ?? "").IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);

        static string N(BlueprintScriptableObject b) => b == null ? "null" : b.name;

        static List<AddClassLevels> Providers(UnitEntityData u) =>
            u.Progression.LevelUpPlanProviders.Select(p => p.Component).ToList();

        static bool Planned(List<AddClassLevels> providers, BlueprintFeatureSelection sel, BlueprintFeature f) =>
            providers.Any(c => c.Selections.Any(se => se.Selection == sel && se.Features.Contains(f)));

        internal static bool HasGroup(UnitEntityData u, FeatureGroup g) =>
            u.Progression.Features.Enumerable.Any(f => f.Blueprint.Groups.Contains(g) && !f.Blueprint.name.Contains("None"));

        /// <summary>A real background: something other than BackgroundNone picked under the backgrounds selections.</summary>
        internal static bool HasBackground(UnitEntityData u) =>
            u.Progression.Selections.Any(kv => kv.Key.name.StartsWith("Backgrounds") && kv.Key.name != "BackgroundsBaseSelection"
                && kv.Value.SelectionsByLevel.Values.Any(l => l.Any(f => f.name != "BackgroundNone")));

        internal static bool MythicPlanDisabled(UnitEntityData u) =>
            Traverse.Create(u.Progression).Field("m_MythicLevelPlanDisabled").GetValue<bool>();

        internal static List<int> PlanLevels(UnitEntityData u) =>
            Traverse.Create(u.Progression).Field("m_LevelPlans").GetValue<List<LevelPlanData>>().Select(p => p.Level).ToList();

        /// <summary>Picks per selection and level. Picks that aren't in our plan are marked "?" (game fallback or manual).</summary>
        internal static string Describe(UnitEntityData u)
        {
            var sb = new StringBuilder();
            var pr = u.Progression;
            var providers = Providers(u);
            sb.AppendLine($"{IdOf(u)} ({u.CharacterName}) level {pr.CharacterLevel} mythic {pr.MythicLevel} xp {pr.Experience}");
            sb.AppendLine("  classes: " + string.Join(", ", pr.Classes.Select(c => N(c.CharacterClass) + " " + c.Level
                + (c.Archetypes.Any() ? " (" + string.Join("/", c.Archetypes.Select(N)) + ")" : ""))));
            sb.AppendLine("  stats: " + string.Join(" ", new[] { "Strength", "Dexterity", "Constitution", "Intelligence", "Wisdom", "Charisma" }
                .Select(s => s.Substring(0, 3) + " " + u.Stats.GetStat((Kingmaker.EntitySystem.Stats.StatType)Enum.Parse(typeof(Kingmaker.EntitySystem.Stats.StatType), s)).BaseValue)));
            foreach (var kv in pr.Selections.OrderBy(k => k.Value.SelectionsByLevel.Keys.DefaultIfEmpty(0).Min()))
                sb.AppendLine("  " + N(kv.Key) + ": " + string.Join(", ", kv.Value.SelectionsByLevel.OrderBy(l => l.Key)
                    .Select(l => "L" + l.Key + " " + string.Join("+", l.Value.Select(f => N(f) + (Planned(providers, kv.Key, f) ? "" : "?"))))));
            var plans = PlanLevels(u);
            sb.AppendLine($"  deity {(HasGroup(u, FeatureGroup.Deities) ? "yes" : "NO")}  background {(HasBackground(u) ? "yes" : "NO")}"
                + $"  plan levels {(plans.Count == 0 ? "NONE" : plans.Min() + "-" + plans.Max())}  mythic plan {(MythicPlanDisabled(u) ? "DISABLED" : "on")}"
                + $"  doll {(u.Get<UnitPartDollData>()?.Default?.RacePreset != null ? "yes" : "no")}");
            return sb.ToString();
        }

        /// <summary>Level up along the plan, as the game's auto-level does. Returns levels gained.</summary>
        internal static int LevelUp(UnitEntityData u, int max, bool mythic)
        {
            int done = 0;
            for (int i = 0; i < max; i++)
            {
                int before = mythic ? u.Progression.MythicLevel : u.Progression.CharacterLevel;
                if (mythic) LevelUpController.ApplyMythicUpPlanOneStep(u, ignoreSettings: true);
                else LevelUpController.ApplyLevelUpPlanOneStep(u, ignoreSettings: true);
                if ((mythic ? u.Progression.MythicLevel : u.Progression.CharacterLevel) == before) break;
                done++;
            }
            return done;
        }

        /// <summary>
        /// Create the companion fresh from its blueprint and level it 2-20 and MR 1-10 along its plan. At each
        /// level, report anything the plan leaves for the player (which would make them pick by hand, dropping
        /// the plan): unfilled selections, empty spell slots, unspent skill or attribute points. Also reports
        /// picks not in our plan (game fallbacks) and level-1 picks whose prerequisites fail (level 1 is applied
        /// with prerequisites ignored).
        /// </summary>
        internal static string Simulate(string id)
        {
            var bp = ResourcesLibrary.TryGetBlueprint<BlueprintUnit>(BlueprintGuid.Parse(Main.Ids.GuidById[id + ".unit"]));
            if (bp == null) return id + ": unit blueprint not loaded";
            var sb = new StringBuilder();
            var problems = new List<string>();
            UnitEntityData u = null;
            try
            {
                u = Game.Instance.CreateUnitVacuum(bp);
                var pr = u.Progression;
                // Level-1 prerequisite check.
                var providers = Providers(u);
                foreach (var f in pr.Selections.SelectMany(kv => kv.Value.SelectionsByLevel.Where(l => l.Key <= 1).SelectMany(l => l.Value)).Distinct())
                {
                    var prereqs = f.GetComponents<Kingmaker.Blueprints.Classes.Prerequisites.Prerequisite>()
                        .Where(p => !(p is Kingmaker.Blueprints.Classes.Prerequisites.PrerequisiteNoFeature)
                                    && p.Group != Kingmaker.Blueprints.Classes.Prerequisites.Prerequisite.GroupType.ForcedTrue).ToList();
                    bool Ok(Kingmaker.Blueprints.Classes.Prerequisites.Prerequisite p) { try { return p.CheckRaw(null, u.Descriptor, null); } catch { return true; } }
                    foreach (var p in prereqs.Where(p => p.Group == Kingmaker.Blueprints.Classes.Prerequisites.Prerequisite.GroupType.All && !Ok(p)))
                        problems.Add($"L1 {N(f)}: prerequisite {p.GetType().Name} not met at level 1");
                    var any = prereqs.Where(p => p.Group == Kingmaker.Blueprints.Classes.Prerequisites.Prerequisite.GroupType.Any).ToList();
                    if (any.Count > 0 && !any.Any(Ok)) problems.Add($"L1 {N(f)}: none of its {any.Count} alternative prerequisites met at level 1");
                }
                if (PlanLevels(u).Count == 0) problems.Add("no level plan was created (unit not player faction?)");

                pr.AdvanceExperienceTo(Game.Instance.BlueprintRoot.Progression.XPTable.GetBonus(20), log: false);
                pr.AdvanceMythicExperience(10, log: false);
                for (int pass = 0; pass < 2; pass++)
                {
                    bool mythic = pass == 1;
                    for (int step = 0; step < 20; step++)
                    {
                        int before = mythic ? pr.MythicLevel : pr.CharacterLevel;
                        bool canUp = mythic ? pr.CanLevelUpMythic : pr.CanLevelUpNormal;
                        if (!canUp) break;
                        bool hasPlan = pr.GetNextLevelPlan(mythic) != null;
                        string tag = (mythic ? "MR" : "L") + (before + 1);
                        if (!hasPlan) { problems.Add(tag + ": no plan for this level"); break; }
                        var c = LevelUpController.Start(u, mythic ? LevelUpState.CharBuildMode.Mythic : LevelUpState.CharBuildMode.LevelUp,
                                                        instantCommit: false, ignoreSettings: true);
                        foreach (var s in c.State.Selections.Where(s => !s.Selected))
                            problems.Add($"{tag}: {N(s.Selection as BlueprintScriptableObject)} left empty");
                        foreach (var s in c.State.SpellSelections.Where(s => s.HasEmpty()))
                            problems.Add($"{tag}: spell slot left empty ({N(s.Spellbook)})");
                        if (c.State.SkillPointsRemaining > 0) problems.Add($"{tag}: {c.State.SkillPointsRemaining} skill points unspent");
                        if (c.State.AttributePoints > 0) problems.Add($"{tag}: {c.State.AttributePoints} attribute points unspent");
                        c.Commit();
                        if ((mythic ? pr.MythicLevel : pr.CharacterLevel) == before) { problems.Add(tag + ": level-up didn't take"); break; }
                    }
                }
                sb.Append(Describe(u));
                providers = Providers(u);
                foreach (var kv in pr.Selections)
                    foreach (var l in kv.Value.SelectionsByLevel)
                        foreach (var f in l.Value.Where(f => !Planned(providers, kv.Key, f)))
                            if (kv.Key.AllFeatures.Length > 1 && f.name != "BaseRaceFeature") problems.Add($"L{l.Key} {N(kv.Key)}: {N(f)} isn't in our plan (fallback)");
                if (!HasGroup(u, FeatureGroup.Deities)) problems.Add("no deity");
                if (!HasBackground(u)) problems.Add("no background");
                problems = problems.Distinct().ToList();
                sb.AppendLine(problems.Count == 0 ? "  BUILD OK" : "  PROBLEMS (" + problems.Count + "):\n    " + string.Join("\n    ", problems));
            }
            catch (Exception e)
            {
                sb.AppendLine(id + ": simulation failed: " + e);
            }
            finally
            {
                try { if (u != null) { if (u.IsInState) u.MarkForDestroy(); else u.Dispose(); } } catch { }
            }
            return sb.ToString();
        }

        internal static void Register()
        {
            SmartConsole.RegisterCommand(Main.Prefix + "_build", Main.Prefix + "_build [name or id]: our companions' picks, plan, deity/background, doll", line =>
            {
                var part = line.Split(' ').Skip(1).FirstOrDefault();
                var units = part == null ? OurCompanions().ToList() : new[] { Find(part) }.Where(x => x != null).ToList();
                if (units.Count == 0) { SmartConsole.Print(Main.Prefix + "_build: no companion matches"); return; }
                foreach (var u in units) { var d = Describe(u); SmartConsole.Print(d); Log.Info("build:\n" + d); }
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_levelup", Main.Prefix + "_levelup <name or id> [n] [mythic]: level up along the plan, like auto-level", line =>
            {
                var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
                var u = a.Length > 0 ? Find(a[0]) : null;
                if (u == null) { SmartConsole.Print(Main.Prefix + "_levelup: no companion matches"); return; }
                int n = a.Length > 1 && int.TryParse(a[1], out var x) ? x : 1;
                int got = LevelUp(u, n, a.Contains("mythic"));
                SmartConsole.Print(Main.Prefix + $"_levelup: {IdOf(u)} +{got} → level {u.Progression.CharacterLevel} mythic {u.Progression.MythicLevel}");
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_mythicxp", Main.Prefix + "_mythicxp <name or id> <rank>: give mythic experience up to that rank (tests)", line =>
            {
                var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
                var u = a.Length > 0 ? Find(a[0]) : null;
                if (u == null || a.Length < 2 || !int.TryParse(a[1], out var r)) { SmartConsole.Print(Main.Prefix + "_mythicxp: usage <name> <rank>"); return; }
                u.Progression.AdvanceMythicExperience(r, log: false);
                SmartConsole.Print(Main.Prefix + $"_mythicxp: {IdOf(u)} mythic xp {u.Progression.MythicExperience}");
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_dropplan", Main.Prefix + "_dropplan <name or id>: drop the level plan, as a manual pick does (tests)", line =>
            {
                var u = Find(line.Split(' ').Skip(1).FirstOrDefault() ?? "");
                if (u == null) { SmartConsole.Print(Main.Prefix + "_dropplan: no companion matches"); return; }
                u.Progression.DropLevelPlans(false);
                u.Progression.ClearRestoreLevelPlans();
                SmartConsole.Print(Main.Prefix + "_dropplan: " + IdOf(u) + " plan dropped");
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_where", Main.Prefix + "_where: each companion's distance from its home in this area (locator + offset)", line =>
            {
                var area = Game.Instance.CurrentlyLoadedArea?.name;
                foreach (var u in OurCompanions())
                {
                    var cid = IdOf(u);
                    if (!Main.Ids.Extra.TryGetValue(cid + ".unit", out var x) || !(x["homes"] is Newtonsoft.Json.Linq.JArray homes)) continue;
                    foreach (var h in homes.Where(h => (string)h["area"] == area))
                    {
                        var id = (string)h["entity"];
                        var loc = Game.Instance.State.LoadedAreaState.AllEntityData.FirstOrDefault(e => e.UniqueId == id);
                        if (loc?.View == null) { SmartConsole.Print($"{cid}: home locator {id} not loaded in {area}"); continue; }
                        var o = h["offset"];
                        var want = loc.View.transform.position + new UnityEngine.Vector3((float)o[0], (float)o[1], (float)o[2]);
                        var d = UnityEngine.Vector3.Distance(new UnityEngine.Vector3(want.x, 0, want.z), new UnityEngine.Vector3(u.Position.x, 0, u.Position.z));
                        SmartConsole.Print($"{cid}: {d:F1} m from home (home {want}, at {u.Position}, inGame {u.IsInGame}, {u.Get<Kingmaker.UnitLogic.Parts.UnitPartCompanion>()?.State})");
                    }
                }
            });
            SmartConsole.RegisterCommand(Main.Prefix + "_buildsim", Main.Prefix + "_buildsim [id]: simulate levels 1-20 and MR 1-10 of a fresh companion", line =>
            {
                var id = line.Split(' ').Skip(1).FirstOrDefault();
                foreach (var cid in id == null ? CompanionIds.ToList() : new List<string> { id })
                {
                    var r = Simulate(cid);
                    SmartConsole.Print(r);
                    Log.Info("buildsim:\n" + r);
                }
            });
        }
    }
}
