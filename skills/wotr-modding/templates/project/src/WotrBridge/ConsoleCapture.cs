using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Core.Cheats;
using WotrBridge.Core;

namespace WotrBridge
{
    /// <summary>
    /// Runs developer-console lines and captures what they log.
    ///
    /// The game's console only executes and registers commands in development builds (startup.json
    /// "development": true, which changes lots of other behaviour too). This class looks a command up in the
    /// console's registry itself and invokes it, falling back to the cheats manager for attribute-based
    /// cheats, and patches registration so commands are kept in release builds.
    ///
    /// Most cheat commands only register when BuildModeUtility.IsCheatsEnabled, i.e. startup.json
    /// has "EnableCheats": true. tools/deploy sets that on this dev machine only.
    ///
    /// Output: commands print through SmartConsole.WriteLine (a no-op outside dev builds) or Owlcat
    /// log channels. A Harmony postfix on WriteLine plus the BridgeLogSink capture both.
    /// </summary>
    internal static class ConsoleCapture
    {
        static FieldInfo _dictField;        // SmartConsole.s_masterDictionary (AutoCompleteDictionary<Command>)
        static MethodInfo _tryGetValue;
        static FieldInfo _callbackField;    // SmartConsole.Command.m_callback
        static string _bindError = "not initialised";

        static readonly object Lock = new object();
        static List<string> _capture;

        public static void Bind(Action<string> log)
        {
            try
            {
                var t = typeof(SmartConsole);
                _dictField = t.GetField("s_masterDictionary", BindingFlags.Static | BindingFlags.NonPublic);
                _callbackField = typeof(SmartConsole.Command).GetField("m_callback");
                _tryGetValue = _dictField?.FieldType.GetMethod("TryGetValue");
                if (_dictField == null || _callbackField == null || _tryGetValue == null)
                {
                    _bindError = "SmartConsole internals changed (s_masterDictionary / m_callback / TryGetValue)";
                    log(_bindError);
                    return;
                }

                var harmony = new HarmonyLib.Harmony("wotr.bridge");
                var postfix = new HarmonyLib.HarmonyMethod(typeof(ConsoleCapture).GetMethod(nameof(OnWriteLine), BindingFlags.Static | BindingFlags.NonPublic));
                harmony.Patch(t.GetMethod("WriteLine", new[] { typeof(string) }), postfix: postfix);
                // Print returns before calling WriteLine outside dev builds, so hook it too. In dev
                // builds Print → WriteLine would double up; we're never in one (see class docs).
                harmony.Patch(t.GetMethod("Print", new[] { typeof(string) }), postfix: postfix);

                // SmartConsole.RegisterCommand drops everything outside dev builds, so the legacy
                // commands (load, save, etude_start, tp2loc, ...) never register. Replace the 4-arg
                // overload (the 2- and 3-arg ones are also dev-gated, so patch those to forward).
                _cmdDictField = t.GetField("s_commandDictionary", BindingFlags.Static | BindingFlags.NonPublic);
                var cb = typeof(SmartConsole.ConsoleCommandFunction);
                harmony.Patch(t.GetMethod("RegisterCommand", new[] { typeof(string), typeof(string), typeof(string), cb }),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(ConsoleCapture).GetMethod(nameof(RegisterPrefix4), BindingFlags.Static | BindingFlags.NonPublic)));
                harmony.Patch(t.GetMethod("RegisterCommand", new[] { typeof(string), typeof(string), cb }),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(ConsoleCapture).GetMethod(nameof(RegisterPrefix3), BindingFlags.Static | BindingFlags.NonPublic)));
                harmony.Patch(t.GetMethod("RegisterCommand", new[] { typeof(string), cb }),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(ConsoleCapture).GetMethod(nameof(RegisterPrefix2), BindingFlags.Static | BindingFlags.NonPublic)));

                _bindError = null;
                log("console bound (cheats enabled: " + Kingmaker.Utility.BuildModeUtility.IsCheatsEnabled + ")");
            }
            catch (Exception e) { _bindError = "console bind failed: " + e.Message; log(_bindError); }
        }

        static FieldInfo _cmdDictField;
        internal static int Registered;

        static bool RegisterPrefix4(string name, string exampleUsage, string helpDescription, SmartConsole.ConsoleCommandFunction callback)
        {
            var key = name.ToLower();
            var command = new SmartConsole.Command { m_name = key, m_paramsExample = exampleUsage, m_help = helpDescription, m_callback = callback };
            SetItem(_cmdDictField.GetValue(null), key, command);
            SetItem(_dictField.GetValue(null), key, command);
            Registered++;
            return false; // skip the original (dev-gated) body
        }

        static bool RegisterPrefix3(string name, string helpDescription, SmartConsole.ConsoleCommandFunction callback)
            => RegisterPrefix4(name, "", helpDescription, callback);

        static bool RegisterPrefix2(string name, SmartConsole.ConsoleCommandFunction callback)
            => RegisterPrefix4(name, "", "-", callback);

        static void SetItem(object dict, string key, SmartConsole.Command value)
        {
            if (dict == null) return;
            dict.GetType().GetProperty("Item").SetValue(dict, value, new object[] { key });
        }

        /// <summary>
        /// Game.Initialize registers the cheat commands before mods load, i.e. before our patch, so
        /// they were all dropped. Re-run those registrations now (main thread, once). The keyboard
        /// shortcuts they also bind go to a throwaway KeyboardAccess, so the game's real key bindings
        /// aren't doubled up.
        /// </summary>
        public static void RegisterLegacyCommands(Action<string> log)
        {
            if (_bindError != null || _legacyRegistered) return;
            _legacyRegistered = true;
            var scratch = new Kingmaker.UI.KeyboardAccess();
            int before = Registered;
            // Some of these classes are internal, so call them by name.
            var asm = typeof(Kingmaker.Game).Assembly;
            foreach (var name in new[] { "Kingmaker.Cheats.CheatsCommon", "Kingmaker.Cheats.CheatsRelease", "Kingmaker.Cheats.CheatsSilly" })
            {
                var m = asm.GetType(name)?.GetMethod("RegisterCheats", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                                                    null, new[] { typeof(Kingmaker.UI.KeyboardAccess) }, null);
                if (m == null) { log(name + ".RegisterCheats(KeyboardAccess) not found"); continue; }
                Try(() => m.Invoke(null, new object[] { scratch }), name, log);
            }
            log("registered " + (Registered - before) + " legacy console commands");
        }

        static bool _legacyRegistered;

        static void Try(Action a, string what, Action<string> log)
        {
            try { a(); }
            catch (Exception e)
            {
                var inner = (e as TargetInvocationException)?.InnerException ?? e;
                log(what + ".RegisterCheats threw: " + inner.GetType().Name + ": " + inner.Message);
            }
        }

        public static List<string> CommandNames()
        {
            var names = new List<string>();
            foreach (var k in SmartConsole.Everyting) names.Add(k);
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        // Harmony postfix: runs even though WriteLine's body skips everything outside dev builds.
        static void OnWriteLine(string message) => Add(message);

        internal static void OnLog(string channel, string message)
        {
            if (channel == "WotrBridge") return;
            Add(channel == "SmartConsole" || channel == "Cheats" ? message : "[" + channel + "] " + message);
        }

        static void Add(string message)
        {
            lock (Lock) _capture?.Add(message);
        }


        /// <summary>Main thread only.</summary>
        public static List<string> Run(string line)
        {
            if (_bindError != null) throw new BridgeException(503, "console unavailable: " + _bindError);
            var parts = SmartConsole.CComParameterSplit(line);
            if (parts.Length == 0) throw new BridgeException(400, "empty command");

            var output = new List<string>();
            lock (Lock) _capture = output;
            try
            {
                var args = new object[] { parts[0], null };
                bool legacy = (bool)_tryGetValue.Invoke(_dictField.GetValue(null), args);
                if (legacy)
                {
                    var cb = (SmartConsole.ConsoleCommandFunction)_callbackField.GetValue(args[1]);
                    cb(line);
                }
                else
                {
                    var task = CheatsManagerHolder.Instance.ExecuteCommandWithDefaultLogging(parts[0], parts.Skip(1).ToArray());
                    // Same as the game's own ExecuteLine. Commands that truly await later frames would
                    // deadlock here; if one does, the request times out (504) rather than hanging.
                    if (!task.Wait(5000)) Add("(command still running after 5s; returning)");
                    else if (task.IsFaulted) Add("EXCEPTION: " + task.Exception?.GetBaseException().Message);
                }
            }
            catch (TargetInvocationException e) { Add("EXCEPTION: " + e.InnerException?.Message); }
            catch (Exception e) when (!(e is BridgeException)) { Add("EXCEPTION: " + e.Message); }
            finally { lock (Lock) _capture = null; }
            return output;
        }
    }
}
