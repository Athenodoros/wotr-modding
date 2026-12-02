using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.JsonSystem;
using UnityEngine;
using WotrBridge.Core;

namespace WotrBridge
{
    /// <summary>
    /// Builds a (guid, type, name) index of every blueprint in blueprints-pack.bbp, so content
    /// authoring can look up GUIDs ("which etude starts Act 3?", "Seelah's BlueprintUnit") by name.
    ///
    /// Blueprints in the pack are binary-serialised and only named once loaded, so this loads each one
    /// across many frames (time-budgeted), records it, then unloads anything it loaded itself so memory
    /// doesn't balloon. The result is cached to ~/.wotr-bridge/blueprints-index.tsv and reloaded on start;
    /// rebuild only after a game update.
    /// </summary>
    internal static class BlueprintIndex
    {
        public sealed class Entry { public string Guid, Type, Name; }

        static List<Entry> _entries;
        static string _status = "not built";
        static int _done, _total;
        static bool _running;

        static string CachePath => Path.Combine(BridgeConfig.DefaultDir, "blueprints-index.tsv");

        public static object Status() => new { status = _status, running = _running, done = _done, total = _total, entries = _entries?.Count ?? 0, file = CachePath };

        public static void TryLoadCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return;
                _entries = File.ReadAllLines(CachePath).Skip(1)
                    .Select(l => l.Split('\t'))
                    .Where(p => p.Length >= 3)
                    .Select(p => new Entry { Guid = p[0], Type = p[1], Name = p[2] })
                    .ToList();
                _status = "loaded from cache";
            }
            catch (Exception e) { _status = "cache unreadable: " + e.Message; }
        }

        public static object Start(MonoBehaviour host, bool rebuild)
        {
            if (_running) return Status();
            if (_entries != null && !rebuild) return Status();
            _running = true;
            host.StartCoroutine(Build());
            return Status();
        }

        public static object Search(string q, string type, int limit)
        {
            if (_entries == null) throw new BridgeException(409, "index not built: POST /blueprints/index first (" + _status + ")");
            IEnumerable<Entry> hits = _entries;
            if (!string.IsNullOrEmpty(type)) hits = hits.Where(e => e.Type.Equals(type, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(q))
            {
                var terms = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                hits = hits.Where(e => terms.All(t => e.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 || e.Guid == t));
            }
            var list = hits.Take(limit).Select(e => new { guid = e.Guid, type = e.Type, name = e.Name }).ToList();
            return new { count = list.Count, results = list };
        }

        static IEnumerator Build()
        {
            var cache = ResourcesLibrary.BlueprintsCache;
            var dictField = typeof(BlueprintsCache).GetField("m_LoadedBlueprints", BindingFlags.Instance | BindingFlags.NonPublic);
            var dict = dictField?.GetValue(cache) as IDictionary;
            if (dict == null) { _status = "BlueprintsCache.m_LoadedBlueprints not found"; _running = false; yield break; }

            var entryType = dictField.FieldType.GetGenericArguments()[1];
            var bpField = entryType.GetField("Blueprint");
            var guids = dict.Keys.Cast<BlueprintGuid>().ToList();
            _total = guids.Count; _done = 0;
            var result = new List<Entry>(_total);
            var sw = new Stopwatch();
            int failed = 0;

            foreach (var guid in guids)
            {
                if (!sw.IsRunning || sw.ElapsedMilliseconds > 12) { yield return null; sw.Restart(); }
                _done++;
                object boxed = dict[guid];
                bool wasLoaded = bpField.GetValue(boxed) != null;
                SimpleBlueprint bp = null;
                try { bp = cache.Load(guid); }
                catch { failed++; }
                if (bp != null) result.Add(new Entry { Guid = guid.ToString(), Type = bp.GetType().Name, Name = bp.name ?? "" });
                if (!wasLoaded && bp != null)
                {
                    // Unload again: put back the entry with Blueprint = null (offset preserved).
                    boxed = dict[guid];
                    bpField.SetValue(boxed, null);
                    dict[guid] = boxed;
                }
                _status = "indexing " + _done + "/" + _total;
            }

            result.Sort((a, b) => string.CompareOrdinal(a.Type + a.Name, b.Type + b.Name));
            _entries = result;
            try
            {
                var sb = new StringBuilder("guid\ttype\tname\n");
                foreach (var e in result) sb.Append(e.Guid).Append('\t').Append(e.Type).Append('\t').Append(e.Name.Replace('\t', ' ')).Append('\n');
                File.WriteAllText(CachePath, sb.ToString());
                _status = "built: " + result.Count + " blueprints (" + failed + " failed to load)";
            }
            catch (Exception e) { _status = "built but could not write cache: " + e.Message; }
            _running = false;
            Main.EventLog.Record("blueprint_index_built", new { count = result.Count, failed });
        }
    }
}
