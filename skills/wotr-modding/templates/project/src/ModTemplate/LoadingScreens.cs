using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ModTemplate
{
    /// <summary>
    /// Optional: our loading-screen tips and pictures (content: "loading_screens", compiled to Loading/loading.json).
    /// Postfixes on the game's loading view: sometimes replace the tip line (Show) or the picture
    /// (SetupLoadingArea, local areas only; the global map shows companions instead). Entries are gated on
    /// chapter and our flags, evaluated against the game state seen at the last area load, since the
    /// state being loaded isn't readable yet while the loading screen opens. Any failure leaves the game's own
    /// tip and picture.
    /// </summary>
    internal static class LoadingScreens
    {
        sealed class Entry
        {
            public string Text, Caption, Image, Flag, NotFlag;
            public int MinChapter;
        }

        static readonly List<Entry> Hints = new List<Entry>(), Pictures = new List<Entry>();
        static float _hintChance = 0.3f, _pictureChance = 0.15f;
        static string _dir;
        static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();
        // Snapshot from the last area load: chapter and which of our flags were unlocked.
        static int _chapter = -1;
        static HashSet<string> _flags = new HashSet<string>();
        static Entry _lastHint, _lastPicture;
        internal static int ForcePicture = -1, ForceHint = -1;   // dev: <prefix>_loading

        public static void Load(string modPath)
        {
            _dir = Path.Combine(modPath, "Loading");
            var file = Path.Combine(_dir, "loading.json");
            if (!File.Exists(file)) { Log.Info("loading screens: none in this build"); return; }
            var j = JObject.Parse(File.ReadAllText(file));
            var st = j["settings"] as JObject;
            if (st?["hint_chance"] != null) _hintChance = (float)st["hint_chance"];
            if (st?["picture_chance"] != null) _pictureChance = (float)st["picture_chance"];
            Entry Read(JToken t) => new Entry
            {
                Text = (string)t["text"], Caption = (string)t["caption"], Image = (string)t["image"],
                Flag = (string)t["flag"], NotFlag = (string)t["not_flag"], MinChapter = (int?)t["min_chapter"] ?? 0,
            };
            foreach (var t in j["hints"] ?? new JArray()) Hints.Add(Read(t));
            foreach (var t in j["pictures"] ?? new JArray()) Pictures.Add(Read(t));
            Log.Info("loading screens: " + Hints.Count + " tips, " + Pictures.Count + " pictures (chances " + _hintChance + "/" + _pictureChance + ")");
        }

        public static void Patch(Harmony h)
        {
            if (Hints.Count == 0 && Pictures.Count == 0) return;
            var view = AccessTools.TypeByName("Kingmaker.UI.MVVM._PCView.LoadingScreen.LoadingScreenPCView");
            h.Patch(AccessTools.Method(view, "Show"), postfix: new HarmonyMethod(typeof(LoadingScreens), nameof(AfterShow)));
            h.Patch(AccessTools.Method(view, "SetupLoadingArea"), postfix: new HarmonyMethod(typeof(LoadingScreens), nameof(AfterSetupArea)));
        }

        /// <summary>Called on every area load (Bootstrap): remember what's unlocked for the next loading screen.</summary>
        public static void Snapshot()
        {
            var p = Game.Instance.Player;
            if (p == null) return;
            _chapter = p.Chapter;
            var flags = new HashSet<string>();
            foreach (var e in Hints.Concat(Pictures))
                foreach (var id in new[] { e.Flag, e.NotFlag })
                {
                    if (id == null || flags.Contains(id) || !Main.Ids.GuidById.TryGetValue(id, out var g)) continue;
                    var f = ResourcesLibrary.TryGetBlueprint<Kingmaker.Blueprints.BlueprintUnlockableFlag>(BlueprintGuid.Parse(g));
                    if (f != null && p.UnlockableFlags.IsUnlocked(f)) flags.Add(id);
                }
            _flags = flags;
        }

        static bool Eligible(Entry e) =>
            _chapter >= 0 && _chapter >= e.MinChapter
            && (e.Flag == null || _flags.Contains(e.Flag))
            && (e.NotFlag == null || !_flags.Contains(e.NotFlag));

        static Entry Pick(List<Entry> list, float chance, ref int force, Entry last)
        {
            if (force >= 0 && force < list.Count) { var f = list[force]; force = -1; return f; }
            if (UnityEngine.Random.value >= chance) return null;
            var ok = list.Where(Eligible).ToList();
            if (ok.Count > 1 && last != null) ok.Remove(last);   // no immediate repeats
            return ok.Count == 0 ? null : ok[UnityEngine.Random.Range(0, ok.Count)];
        }

        static void AfterShow(object __instance)
        {
            try
            {
                var e = Pick(Hints, _hintChance, ref ForceHint, _lastHint);
                if (e == null) return;
                _lastHint = e;
                Traverse.Create(__instance).Field("m_Hint").GetValue<TMPro.TextMeshProUGUI>().text = e.Text;
                Log.Info("loading screen tip: " + Short(e.Text));
            }
            catch (Exception ex) { Log.Error(ex, "loading tip"); }
        }

        static void AfterSetupArea(object __instance, Kingmaker.Blueprints.Area.BlueprintArea area)
        {
            try
            {
                if (area != null && area.IsGlobalMap) return;
                var e = Pick(Pictures, _pictureChance, ref ForcePicture, _lastPicture);
                if (e == null) return;
                var sprite = SpriteFor(e.Image);
                if (sprite == null) return;
                _lastPicture = e;
                var t = Traverse.Create(__instance);
                var picture = t.Field("m_Picture").GetValue<UnityEngine.UI.Image>();
                picture.sprite = sprite;
                picture.gameObject.SetActive(true);
                if (e.Caption != null) t.Field("m_Hint").GetValue<TMPro.TextMeshProUGUI>().text = e.Caption;
                Log.Info("loading screen picture: " + e.Image);
            }
            catch (Exception ex) { Log.Error(ex, "loading picture"); }
        }

        static Sprite SpriteFor(string image)
        {
            if (Sprites.TryGetValue(image, out var s)) return s;
            var path = Path.Combine(_dir, image);
            if (!File.Exists(path)) { Log.Warn("loading picture missing: " + path); Sprites[image] = null; return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGB24, false);
            if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(path))) { Log.Warn("loading picture unreadable: " + path); Sprites[image] = null; return null; }
            tex.wrapMode = TextureWrapMode.Clamp;
            UnityEngine.Object.DontDestroyOnLoad(tex);
            s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            UnityEngine.Object.DontDestroyOnLoad(s);
            return Sprites[image] = s;
        }

        static string Short(string s) => s.Length <= 60 ? s : s.Substring(0, 60) + "…";

        public static string Describe() =>
            "chapter " + _chapter + ", flags [" + string.Join(", ", _flags) + "]\n"
            + string.Join("\n", Hints.Select((e, i) => "tip " + i + (Eligible(e) ? " ok  " : " --  ") + Short(e.Text)))
            + "\n" + string.Join("\n", Pictures.Select((e, i) => "picture " + i + (Eligible(e) ? " ok  " : " --  ") + e.Image));
    }
}
