using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Controllers.Dialog;
using Kingmaker.DialogSystem.Blueprints;

namespace ModTemplate
{
    /// <summary>
    /// Our characters interject in the game's own story dialogs without patching those dialogs (other mods
    /// often patch base dialogs; editing them too invites conflicts). Content cues with "before": "&lt;game cue guid&gt;"
    /// (ids.json) are swapped in at DialogController.PlayCue just before that cue plays, if their conditions pass
    /// and they haven't been shown; each continues into the game's cue, which then plays normally (our cue is
    /// shown by then, so it isn't swapped in again). Several interjections on one cue play in order.
    /// Any failure leaves the game's cue alone.
    /// </summary>
    internal static class Interjections
    {
        static Dictionary<BlueprintGuid, List<BlueprintGuid>> _map;

        static Dictionary<BlueprintGuid, List<BlueprintGuid>> Map
        {
            get
            {
                if (_map != null) return _map;
                _map = new Dictionary<BlueprintGuid, List<BlueprintGuid>>();
                foreach (var kv in Main.Ids.Extra.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var before = (string)kv.Value["before"];
                    var ours = (string)kv.Value["guid"];
                    if (string.IsNullOrEmpty(before) || string.IsNullOrEmpty(ours)) continue;
                    var key = BlueprintGuid.Parse(before);
                    if (!_map.TryGetValue(key, out var list)) _map[key] = list = new List<BlueprintGuid>();
                    list.Add(BlueprintGuid.Parse(ours));
                }
                Log.Info($"interjections: {_map.Values.Sum(l => l.Count)} on {_map.Count} game cues");
                return _map;
            }
        }

        public static void Patch(Harmony h)
        {
            var m = AccessTools.Method(typeof(DialogController), "PlayCue", new[] { typeof(BlueprintCueBase) });
            h.Patch(m, prefix: new HarmonyMethod(typeof(Interjections), nameof(Prefix)));
            Log.Info("interjections: hooked DialogController.PlayCue");
        }

        static void Prefix(DialogController __instance, ref BlueprintCueBase cue)
        {
            try
            {
                if (!(cue is BlueprintCue) || !Map.TryGetValue(cue.AssetGuid, out var ours)) return;
                if ((int)AccessTools.Field(typeof(DialogController), "m_PlayingBookPageCount").GetValue(__instance) > 0) return;
                var shown = Game.Instance.Player.Dialog.ShownCues;
                foreach (var g in ours)
                {
                    var c = ResourcesLibrary.TryGetBlueprint<BlueprintCue>(g);
                    if (c == null || shown.Contains(c) || !c.CanShow()) continue;
                    Log.Info($"interjection: {(Main.Ids.IdByGuid.TryGetValue(g.ToString(), out var id) ? id : g.ToString())} before {cue.name}");
                    DevEvents.Record("interjection", new { cue = id, before = cue.AssetGuid.ToString() });
                    cue = c;
                    return;
                }
            }
            catch (Exception e)
            {
                Log.Error(e, "interjection");
            }
        }
    }
}
