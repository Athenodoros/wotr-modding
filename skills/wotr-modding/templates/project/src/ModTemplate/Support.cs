using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Owlcat.Runtime.Core.Logging;

namespace ModTemplate
{
    /// <summary>
    /// Logging to the game's log channel AND to a plain file in the mod folder (&lt;Name&gt;.log), so the
    /// log can be read on a player's machine without digging through the game's own logs.
    /// Never throws.
    /// </summary>
    internal static class Log
    {
        static LogChannel Channel = LogChannelFactory.GetOrCreate("ModTemplate");
        static readonly object Gate = new object();
        static string _path;

        public static void Init(string modPath, string name)
        {
            try
            {
                Channel = LogChannelFactory.GetOrCreate(name);
                _path = Path.Combine(modPath, name + ".log");
                // Keep the previous session's log for diagnosis, start a fresh one.
                if (File.Exists(_path)) File.Copy(_path, _path + ".prev", true);
                File.WriteAllText(_path, "");
            }
            catch { _path = null; }
        }

        public static void Info(string msg) { Write("INFO ", msg); try { Channel.Log(msg); } catch { } }
        public static void Warn(string msg) { Write("WARN ", msg); try { Channel.Warning(msg); } catch { } }

        public static void Error(Exception e, string msg)
        {
            Write("ERROR", msg + ": " + e);
            try { Channel.Exception(e, msg); } catch { }
            DevEvents.Record("mod_error", new { message = msg, exception = e.GetType().Name + ": " + e.Message });
        }

        static void Write(string level, string msg)
        {
            if (_path == null) return;
            try
            {
                lock (Gate) File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " " + msg + "\n", Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>Runs an action; on failure logs and returns false instead of breaking the game.</summary>
        public static bool Guard(string what, Action action)
        {
            try { action(); return true; }
            catch (Exception e) { Error(e, what + " failed"); return false; }
        }
    }

    /// <summary>
    /// Reports what our content did to the dev bridge (WotrBridge.Events.Record) when it is installed.
    /// Reflection only: this mod must run fine for players who don't have the bridge.
    /// </summary>
    internal static class DevEvents
    {
        static MethodInfo _record;
        static bool _looked;

        public static void Record(string type, object data = null)
        {
            if (!_looked)
            {
                _looked = true;
                _record = Type.GetType("WotrBridge.Events, WotrBridge")?.GetMethod("Record");
            }
            try { _record?.Invoke(null, new[] { type, data }); } catch { /* never break the game for telemetry */ }
        }
    }

    /// <summary>ids.json written by the content compiler: our id → (guid, blueprint type), plus "$meta".</summary>
    internal sealed class ContentIds
    {
        /// <summary>From "$meta": the id prefix for strings and console commands, and our root etude's id.</summary>
        public string Prefix = "mod", RootId = "mod.root";
        public readonly Dictionary<string, string> GuidById = new Dictionary<string, string>();
        public readonly Dictionary<string, string> TypeById = new Dictionary<string, string>();
        public readonly Dictionary<string, string> IdByGuid = new Dictionary<string, string>();
        /// <summary>BlueprintPortrait id → custom portrait folder id (Portraits/&lt;folder&gt;/).</summary>
        public readonly Dictionary<string, string> PortraitById = new Dictionary<string, string>();
        /// <summary>The whole ids.json entry, for extra fields (companion units: build_version, doll, homes; hub_fight; before).</summary>
        public readonly Dictionary<string, Newtonsoft.Json.Linq.JObject> Extra = new Dictionary<string, Newtonsoft.Json.Linq.JObject>();

        public static ContentIds Load(string path)
        {
            var ids = new ContentIds();
            if (!File.Exists(path)) { Log.Warn("no ids.json at " + path); return ids; }
            var j = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
            if (j["$meta"] is Newtonsoft.Json.Linq.JObject meta)
            {
                ids.Prefix = (string)meta["prefix"] ?? ids.Prefix;
                ids.RootId = (string)meta["root"] ?? ids.Prefix + ".root";
            }
            foreach (var p in j.Properties())
            {
                if (p.Name.StartsWith("$")) continue;
                var guid = (string)p.Value["guid"];
                ids.GuidById[p.Name] = guid;
                ids.TypeById[p.Name] = (string)p.Value["type"];
                ids.IdByGuid[guid] = p.Name;
                var portrait = (string)p.Value["portrait"];
                if (portrait != null) ids.PortraitById[p.Name] = portrait;
                if (p.Value is Newtonsoft.Json.Linq.JObject o) ids.Extra[p.Name] = o;
            }
            return ids;
        }
    }
}
