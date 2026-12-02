using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.DialogSystem.Blueprints;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Persistence;
using Kingmaker.GameModes;
using UnityEngine;
using WotrBridge.Core;

namespace WotrBridge
{
    /// <summary>
    /// Every place the bridge touches game code lives here, so API mismatches are fixed in one file.
    ///
    /// Member names were checked against the decompiled Assembly-CSharp (Unity 2020.3.48 build,
    /// Enhanced Edition) on 2026-11-16.
    /// Everything here runs on Unity's main thread.
    /// </summary>
    internal sealed class GameApi : IGame
    {
        readonly MonoBehaviour _host;

        public GameApi(MonoBehaviour host) { _host = host; }

        // ---- /state ------------------------------------------------------------------------

        public object GetState(int logLines)
        {
            var game = Game.Instance;
            bool loading = IsLoading();
            return new
            {
                mode = Mode(game, loading),
                rawMode = game?.CurrentMode.ToString(),
                loading,
                area = Area(game),
                party = Party(game),
                roster = Roster(game),
                dialog = DialogState(),
                log = Main.GameLog.Last(logLines),
            };
        }

        internal static bool IsLoading()
        {
            // Verified: LoadingProcess.IsLoadingInProcess (Kingmaker.EntitySystem.Persistence).
            try { return LoadingProcess.Instance != null && LoadingProcess.Instance.IsLoadingInProcess; }
            catch { return false; }
        }

        internal static string Mode(Game game, bool loading)
        {
            if (loading) return "loading";
            if (game == null) return "other";
            // Verified: Game.UI.MainMenu is non-null while the main menu is up (used by SaveLoadWindow).
            if (game.UI?.MainMenu != null || game.CurrentlyLoadedArea == null) return "main_menu";
            var m = game.CurrentMode;
            if (m == GameModeType.Dialog) return "dialog";
            if (m == GameModeType.Cutscene || m == GameModeType.CutsceneGlobalMap) return "cutscene";
            if (m == GameModeType.GlobalMap) return "globalmap";
            if (m == GameModeType.Kingdom || m == GameModeType.KingdomSettlement) return "kingdom";
            if (m == GameModeType.TacticalCombat) return "crusade";
            if (game.Player != null && game.Player.IsInCombat) return "combat";
            if (m == GameModeType.Default || m == GameModeType.Pause) return "exploring";
            return "other";
        }

        static object Area(Game game)
        {
            var area = game?.CurrentlyLoadedArea;
            if (area == null) return null;
            return new
            {
                id = area.AssetGuid.ToString(),
                name = area.name,
                part = game.CurrentlyLoadedAreaPart?.name,
            };
        }

        static object Party(Game game)
        {
            var party = game?.Player?.Party;
            if (party == null) return new object[0];
            return party.Select(UnitSummary).ToList();
        }

        /// <summary>Every character the player has (party, remote, ex), with companion state.</summary>
        static object Roster(Game game)
        {
            var all = game?.Player?.AllCharacters;
            if (all == null) return new object[0];
            return all.Select(u => new
            {
                id = u.UniqueId,
                name = u.CharacterName,
                blueprint = u.Blueprint.AssetGuid.ToString(),
                state = u.Get<Kingmaker.UnitLogic.Parts.UnitPartCompanion>()?.State.ToString() ?? "MainCharacter",
                inGame = u.IsInGame,
            }).ToList();
        }

        internal static object UnitSummary(UnitEntityData u)
        {
            var p = u.Descriptor.Progression;
            var pos = u.Position;
            return new
            {
                id = u.UniqueId,
                name = u.CharacterName,
                blueprint = u.Blueprint.AssetGuid.ToString(),
                level = p.CharacterLevel,
                classes = p.Classes.Select(c => new { name = c.CharacterClass.name, level = c.Level }).ToList(),
                hp = u.HPLeft,
                hpMax = u.MaxHP,
                position = new[] { Round(pos.x), Round(pos.y), Round(pos.z) },
                inParty = true,
            };
        }

        static float Round(float f) => (float)Math.Round(f, 2);

        // ---- dialog ------------------------------------------------------------------------

        internal static object DialogState()
        {
            var dc = Game.Instance?.DialogController; // Verified: Dialog, CurrentCue, Answers, CurrentSpeaker, SelectAnswer
            if (dc == null || dc.Dialog == null) return null;
            var cue = dc.CurrentCue;
            var answers = (dc.Answers ?? Enumerable.Empty<BlueprintAnswer>()).ToList();
            return new
            {
                blueprint = dc.Dialog.AssetGuid.ToString(),
                name = dc.Dialog.name,
                speaker = dc.CurrentSpeaker?.CharacterName,
                cue = cue == null ? null : new { id = cue.AssetGuid.ToString(), name = cue.name, text = cue.DisplayText },
                answers = answers.Select((a, i) => new
                {
                    index = i,
                    id = a.AssetGuid.ToString(),
                    name = a.name,
                    text = a.DisplayText,
                    available = a.CanSelect(),
                }).ToList(),
            };
        }

        public void Answer(int? index, string id, Action<object> done, Action<Exception> fail)
        {
            var dc = Game.Instance?.DialogController;
            if (dc == null || dc.Dialog == null) throw new BridgeException(409, "no dialog open");
            var answers = (dc.Answers ?? Enumerable.Empty<BlueprintAnswer>()).ToList();
            BlueprintAnswer answer = index != null
                ? (index >= 0 && index < answers.Count ? answers[index.Value] : null)
                : answers.FirstOrDefault(a => a.AssetGuid.ToString() == id);
            if (answer == null) throw new BridgeException(422, "no such answer (have " + answers.Count + ")");
            if (!answer.CanSelect()) throw new BridgeException(422, "answer not available: " + answer.name);
            var before = Snapshot(dc);
            dc.SelectAnswer(answer);
            _host.StartCoroutine(WaitForDialogChange(before, done, fail));
        }

        public void StartDialog(string dialogGuid, string unitId, Action<object> done, Action<Exception> fail)
        {
            var dialog = ResourcesLibrary.TryGetBlueprint<BlueprintDialog>(BlueprintGuid.Parse(dialogGuid));
            if (dialog == null) throw new BridgeException(422, "no BlueprintDialog " + dialogGuid);
            UnitEntityData unit = null;
            if (!string.IsNullOrEmpty(unitId))
            {
                unit = Game.Instance.State.Units.FirstOrDefault(u => u.UniqueId == unitId);
                if (unit == null) throw new BridgeException(422, "no unit " + unitId);
            }
            var main = Game.Instance.Player.MainCharacter.Value;
            var before = Snapshot(Game.Instance.DialogController);
            // Verified: DialogController.StartDialogWithUnit(dialog, unit, initiator).
            Game.Instance.DialogController.StartDialogWithUnit(dialog, unit ?? main, main);
            _host.StartCoroutine(WaitForDialogChange(before, done, fail));
        }

        static string Snapshot(Kingmaker.Controllers.Dialog.DialogController dc)
            => (dc?.Dialog?.AssetGuid.ToString() ?? "-") + "/" + (dc?.CurrentCue?.AssetGuid.ToString() ?? "-") + "/" + (dc?.Answers?.Count() ?? 0);

        /// <summary>
        /// The dialog controller applies a selection over the next frames (cue changes, answers
        /// refresh, or the dialog closes). Wait until the snapshot changes, or ~2s, then report.
        /// </summary>
        static IEnumerator WaitForDialogChange(string before, Action<object> done, Action<Exception> fail)
        {
            var deadline = Time.realtimeSinceStartup + 2f;
            yield return null;
            while (Snapshot(Game.Instance?.DialogController) == before && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return null; // let answers settle after the cue switch
            try { done(DialogState()); }
            catch (Exception e) { fail(e); }
        }

        // ---- console -----------------------------------------------------------------------

        public List<string> RunConsole(string command) => ConsoleCapture.Run(command);

        public List<string> ConsoleCommands() => ConsoleCapture.CommandNames();

        // ---- blueprint index ----------------------------------------------------------------

        public object BlueprintIndexStart(bool rebuild) => BlueprintIndex.Start(_host, rebuild);
        public object BlueprintIndexStatus() => BlueprintIndex.Status();
        public object SearchBlueprints(string q, string type, int limit) => BlueprintIndex.Search(q, type, limit);

        // ---- units ---------------------------------------------------------------------------

        static readonly System.Reflection.FieldInfo InteractionsField =
            typeof(Kingmaker.UnitLogic.Parts.UnitPartInteractions).GetField("m_Interactions",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        public object ListUnits(bool all)
        {
            var party = new HashSet<UnitEntityData>(Game.Instance.Player?.Party ?? new List<UnitEntityData>());
            var result = new List<object>();
            foreach (var u in Game.Instance.State.Units)
            {
                if (u == null || !u.IsInGame || party.Contains(u)) continue;
                var dialogs = Dialogs(u);
                if (!all && dialogs.Count == 0) continue;
                var pos = u.Position;
                result.Add(new
                {
                    id = u.UniqueId,
                    name = u.CharacterName,
                    blueprint = u.Blueprint.AssetGuid.ToString(),
                    blueprintName = u.Blueprint.name,
                    position = new[] { Round(pos.x), Round(pos.y), Round(pos.z) },
                    revealed = u.IsRevealed,
                    dialogs,
                });
            }
            return result;
        }

        public object Camera(string unit, double? zoom, double? rotation)
        {
            var rig = Game.Instance.UI.GetCameraRig();
            if (rig == null) throw new BridgeException(409, "no camera (not in an area?)");
            string focused = null;
            if (!string.IsNullOrEmpty(unit))
            {
                var u = Game.Instance.State.Units.FirstOrDefault(x => x.UniqueId == unit)
                     ?? Game.Instance.State.Units.FirstOrDefault(x => x.IsInGame && (x.CharacterName ?? "").IndexOf(unit, StringComparison.OrdinalIgnoreCase) >= 0);
                if (u == null) throw new BridgeException(404, "no unit matching '" + unit + "'");
                rig.ScrollToImmediately(u.Position);
                focused = u.UniqueId + " " + u.CharacterName;
            }
            if (zoom.HasValue) rig.CameraZoom.ZoomToImmediate((float)Math.Max(0, Math.Min(1, zoom.Value)));
            if (rotation.HasValue) rig.SetRotation((float)rotation.Value);
            return new { ok = true, focused, zoom, rotation };
        }

        static List<object> Dialogs(UnitEntityData u)
        {
            var list = new List<object>();
            var part = u.Get<Kingmaker.UnitLogic.Parts.UnitPartInteractions>();
            var interactions = part == null ? null : InteractionsField?.GetValue(part) as System.Collections.IEnumerable;
            if (interactions == null) return list;
            foreach (var i in interactions)
            {
                // DialogOnClick and SpawnerInteractionDialog both expose `BlueprintDialog Dialog`.
                var d = i?.GetType().GetProperty("Dialog")?.GetValue(i) as BlueprintDialog;
                if (d != null) list.Add(new { id = d.AssetGuid.ToString(), name = d.name, via = i.GetType().Name });
            }
            return list;
        }

        // ---- saves (verified: SaveManager enumerable, CreateNewSave, Game.LoadGame/SaveGame) ----

        public object ListSaves()
        {
            var sm = Game.Instance.SaveManager;
            sm.UpdateSaveListIfNeeded(force: false);
            return sm.Where(s => s != null)
                     .Select(s => new { name = s.Name, file = s.FileName, type = s.Type.ToString(), area = s.Area?.name })
                     .ToList();
        }

        public object LoadSave(string key)
        {
            var sm = Game.Instance.SaveManager;
            sm.UpdateSaveListIfNeeded(force: true);
            var save = sm.FirstOrDefault(s => s != null && (s.FileName == key || s.Name == key));
            if (save == null) throw new BridgeException(422, "no save with file or name '" + key + "'");
            // From the main menu the game must go through MainMenu.LoadGame → EnterGame, which loads
            // the obligatory BaseMechanics scene first; calling Game.LoadGame directly there fails with
            // "Destination scene is not valid". In-game, Game.LoadGame is what the save/load UI uses.
            if (Game.Instance.IsModeActive(Kingmaker.GameModes.GameModeType.Dialog))
                throw new BridgeException(409, "a dialog is open; finish it before loading (loading over a dialog hangs the game)");
            var menu = Game.Instance.UI?.MainMenu;
            // Booting: no area yet and the menu UI isn't up. Game.LoadGame here starts an endless
            // "Destination scene is not valid" loop, so refuse and let the client retry.
            if (menu == null && Game.Instance.CurrentlyLoadedArea == null)
                throw new BridgeException(409, "main menu not ready yet; retry");
            if (menu != null) menu.LoadGame(save);
            else Game.Instance.LoadGame(save);
            return new { loading = save.FileName, name = save.Name, area = save.Area?.name };
        }

        public object SaveAs(string name)
        {
            if (Game.Instance.Player == null || Game.Instance.CurrentlyLoadedArea == null)
                throw new BridgeException(409, "no game loaded");
            var save = Game.Instance.SaveManager.CreateNewSave(name);
            Game.Instance.SaveGame(save);
            return new { saving = save.Name, file = save.FileName };
        }

        // ---- screenshot --------------------------------------------------------------------

        public void CaptureScreenshot(float scale, Action<byte[]> done, Action<Exception> fail)
        {
            _host.StartCoroutine(CaptureAtEndOfFrame(scale, done, fail));
        }

        static IEnumerator CaptureAtEndOfFrame(float scale, Action<byte[]> done, Action<Exception> fail)
        {
            yield return new WaitForEndOfFrame();
            Texture2D shot = null, scaled = null;
            try
            {
                shot = ScreenCapture.CaptureScreenshotAsTexture();
                var tex = shot;
                if (scale < 0.999f)
                {
                    int w = Math.Max(1, (int)(shot.width * scale)), h = Math.Max(1, (int)(shot.height * scale));
                    var rt = RenderTexture.GetTemporary(w, h);
                    Graphics.Blit(shot, rt);
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    scaled = new Texture2D(w, h, TextureFormat.RGB24, false);
                    scaled.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    scaled.Apply();
                    RenderTexture.active = prev;
                    RenderTexture.ReleaseTemporary(rt);
                    tex = scaled;
                }
                done(tex.EncodeToPNG());
            }
            catch (Exception e) { fail(e); }
            finally
            {
                if (shot != null) UnityEngine.Object.Destroy(shot);
                if (scaled != null) UnityEngine.Object.Destroy(scaled);
            }
        }
    }

    /// <summary>Records bridge-side events (area loads, dialog cues) by diffing state once per frame.</summary>
    internal sealed class StateWatcher
    {
        string _area, _dialog, _cue;
        bool _disabled, _wasLoading;

        public void Tick(EventLog log)
        {
            if (_disabled) return;
            var game = Game.Instance;
            if (game == null) return;
            if (GameApi.IsLoading()) { _wasLoading = true; return; }

            // Fire on every completed load (reloading the same area/save counts too).
            var area = game.CurrentlyLoadedArea?.AssetGuid.ToString();
            if (area != _area || _wasLoading)
            {
                _area = area;
                _wasLoading = false;
                if (area != null) log.Record("area_loaded", new { area, name = game.CurrentlyLoadedArea.name });
            }

            var dc = game.DialogController;
            var dialog = dc?.Dialog?.AssetGuid.ToString();
            if (dialog != _dialog)
            {
                if (_dialog != null) log.Record("dialog_closed", new { dialog = _dialog });
                if (dialog != null) log.Record("dialog_opened", new { dialog, name = dc.Dialog.name });
                _dialog = dialog;
                _cue = null;
            }

            var cue = dc?.CurrentCue;
            var cueId = cue?.AssetGuid.ToString();
            if (dialog != null && cueId != _cue)
            {
                _cue = cueId;
                if (cueId != null) log.Record("dialog_cue", new { cue = cueId, name = cue.name, text = cue.DisplayText });
            }
        }

        public void Disable(Exception e)
        {
            _disabled = true;
            Main.Log.Exception(e, "StateWatcher disabled after error");
        }
    }
}
