using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Localization;
using UnityEngine;

namespace ModTemplate
{
    /// <summary>
    /// Runs once per game session, on the first area load: checks everything the mod depends on and writes a
    /// single summary to &lt;Name&gt;.log ("SELFTEST PASS" or "SELFTEST FAIL: ..."), plus the environment details
    /// we'd otherwise have to ask the player for. On failure it also shows an in-game warning, so a problem
    /// is visible immediately instead of after hours of play. Never throws.
    /// </summary>
    /// <remarks>FailNotice shows a message box once loading is over and the game is in normal play (UI raised during
    /// area load is lost).</remarks>
    internal sealed class FailNotice : MonoBehaviour
    {
        string _msg;
        float _readySince = -1;

        public static void Show(string msg)
        {
            var go = new GameObject(Main.Name + ".FailNotice");
            DontDestroyOnLoad(go);
            go.AddComponent<FailNotice>()._msg = msg;
        }

        void Update()
        {
            try
            {
                bool ready = Game.HasInstance && !Kingmaker.EntitySystem.Persistence.LoadingProcess.Instance.IsLoadingInProcess
                             && (Game.Instance.CurrentMode == Kingmaker.GameModes.GameModeType.Default || Game.Instance.CurrentMode == Kingmaker.GameModes.GameModeType.GlobalMap);
                if (!ready) { _readySince = -1; return; }
                if (_readySince < 0) _readySince = Time.unscaledTime;
                if (Time.unscaledTime - _readySince < 2f) return;
                Kingmaker.UI.Common.UIUtility.ShowMessageBox(_msg, Kingmaker.UI.MessageModalBase.ModalType.Message, _ => { });
                Log.Info("selftest notice shown");
            }
            catch (Exception e) { Log.Error(e, "selftest notice"); }
            Destroy(gameObject);
        }
    }

    internal static class SelfTest
    {
        static bool _done;
        internal static int MissingBlueprints = -1;
        internal static int PortraitsBound = -1;

        public static void RunOnce()
        {
            if (_done) return;
            _done = true;
            var problems = new List<string>();
            void Check(string what, Func<string> test)
            {
                try { var p = test(); if (p != null) problems.Add(what + ": " + p); }
                catch (Exception e) { problems.Add(what + ": threw " + e.GetType().Name + " " + e.Message); }
            }

            // Environment, for remote diagnosis.
            Log.Guard("selftest env", () =>
            {
                var p = Game.Instance.Player;
                var mc = p?.MainCharacter.Value;
                Log.Info("ENV game=" + Application.version + " unity=" + Application.unityVersion + " os=" + SystemInfo.operatingSystem
                         + " cpu=" + SystemInfo.processorType + " mem=" + SystemInfo.systemMemorySize + "MB locale=" + LocalizationManager.CurrentLocale);
                Log.Info("ENV mods=" + string.Join(", ", Kingmaker.Modding.OwlcatModificationsManager.Instance.AppliedModifications.Select(m => m.Manifest?.UniqueName ?? "?"))
                         + " umm=" + AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "UnityModManager"));
                Log.Info("ENV area=" + Game.Instance.CurrentlyLoadedArea?.name + " chapter=" + p?.Chapter + " mc=" + mc?.CharacterName
                         + " mythic=" + string.Join("/", mc?.Progression.Classes.Where(c => c.CharacterClass.IsMythic).Select(c => c.CharacterClass.name + c.Level) ?? new string[0]));
            });

            Check("blueprints", () => MissingBlueprints == 0 ? null : MissingBlueprints < 0 ? "never checked" : MissingBlueprints + " failed to load");
            // Our units' names come from our strings, so one unit name checks both strings and the name patch.
            var unitId = Main.Ids.TypeById.Where(kv => kv.Value == "BlueprintUnit").Select(kv => kv.Key).OrderBy(k => k).FirstOrDefault();
            if (unitId != null)
                Check("strings and unit names", () =>
                {
                    var key = Main.Prefix + "." + unitId + ".name";
                    var t = LocalizationManager.CurrentPack?.GetText(key, false);
                    if (string.IsNullOrEmpty(t)) return "our text is missing for locale " + LocalizationManager.CurrentLocale;
                    var n = ResourcesLibrary.TryGetBlueprint<BlueprintUnit>(BlueprintGuid.Parse(Main.Ids.GuidById[unitId]))?.CharacterName;
                    return n == t ? null : unitId + "'s name resolves to '" + n + "', expected '" + t + "'";
                });
            Check("portraits", () =>
            {
                if (PortraitsBound != Main.Ids.PortraitById.Count) return PortraitsBound + "/" + Main.Ids.PortraitById.Count + " bound";
                var missing = Main.Ids.PortraitById.Values.Where(id => !File.Exists(Path.Combine(Application.persistentDataPath, "Portraits", id, "Medium.png"))).ToList();
                return missing.Count == 0 ? null : "images missing: " + string.Join(", ", missing);
            });
            Check("root etude", () =>
            {
                var root = ResourcesLibrary.TryGetBlueprint<Kingmaker.AreaLogic.Etudes.BlueprintEtude>(BlueprintGuid.Parse(Main.Ids.GuidById[Main.Ids.RootId]));
                return Game.Instance.Player.EtudesSystem.EtudeIsNotStarted(root) ? "not started" : null;
            });

            if (problems.Count == 0)
            {
                Log.Info("SELFTEST PASS (" + Main.Ids.GuidById.Count + " blueprints, " + PortraitsBound + " portraits)");
                DevEvents.Record("selftest", new { pass = true });
                return;
            }
            Log.Warn("SELFTEST FAIL: " + string.Join(" | ", problems));
            DevEvents.Record("selftest", new { pass = false, problems });
            var msg = Main.Name + " found a problem when this save loaded:\n\n" + string.Join("\n", problems.Take(4))
                      + "\n\nThe rest of your game is unaffected. Details are in " + Main.Name + ".log in the mod's folder.";
            Log.Guard("selftest notice", () => FailNotice.Show(msg));
        }
    }
}
