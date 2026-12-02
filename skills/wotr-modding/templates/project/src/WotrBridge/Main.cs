using System;
using System.Diagnostics;
using HarmonyLib;
using Kingmaker.Modding;
using Owlcat.Runtime.Core.Logging;
using UnityEngine;
using WotrBridge.Core;

namespace WotrBridge
{
    /// <summary>
    /// Entry point for Owlcat's built-in mod loader (no Unity Mod Manager needed).
    /// The game calls the single [OwlcatModificationEnterPoint] method in each assembly found in
    /// persistentDataPath/Modifications/&lt;mod&gt;/Assemblies/, for mods listed in
    /// OwlcatModificationManagerSettings.json → EnabledModifications. tools/deploy sets that up.
    /// </summary>
    public static class Main
    {
        internal static readonly LogChannel Log = LogChannelFactory.GetOrCreate("WotrBridge");
        internal static HttpServer Server;
        internal static readonly MainThreadQueue Queue = new MainThreadQueue();
        internal static readonly Core.EventLog EventLog = new Core.EventLog();
        internal static readonly LineBuffer GameLog = new LineBuffer(500);
        internal static long Frame;
        static readonly Stopwatch Uptime = Stopwatch.StartNew();
        static GameObject _host;

        [OwlcatModificationEnterPoint]
        public static void Load(OwlcatModification modification)
        {
            try
            {
                var dir = BridgeConfig.DefaultDir;
                var config = BridgeConfig.Load(dir);
                var token = Token.LoadOrCreate(dir);

                Owlcat.Runtime.Core.Logging.Logger.Instance.AddLogger(new BridgeLogSink(), populateWithExistingMessages: false);
                ConsoleCapture.Bind(msg => Log.Log(msg));
                BlueprintIndex.TryLoadCache();
                SaveGuard.Install(new HarmonyLib.Harmony("wotr.bridge.saveguard"));

                _host = new GameObject("WotrBridge");
                UnityEngine.Object.DontDestroyOnLoad(_host);
                var behaviour = _host.AddComponent<BridgeBehaviour>();
                behaviour.Config = config;

                var api = new BridgeApi(new GameApi(behaviour), Queue, EventLog, token, config,
                                        () => System.Threading.Interlocked.Read(ref Frame),
                                        () => Uptime.Elapsed.TotalSeconds);
                Server = new HttpServer(api.Handle, msg => Log.Log(msg));
                Server.Start(config.Port);

                EventLog.Record("bridge_started", new { port = Server.Port, version = BridgeApi.Version });
                Log.Log("WotrBridge " + BridgeApi.Version + " listening on 127.0.0.1:" + Server.Port);
            }
            catch (Exception e)
            {
                Log.Exception(e, "WotrBridge failed to start");
            }
        }
    }

    /// <summary>Copies every Owlcat log message into the bridge's buffers (for /state log and /console output).</summary>
    internal sealed class BridgeLogSink : ILogSink
    {
        public void Log(LogInfo info)
        {
            var channel = info.Channel?.Name ?? "?";
            var line = "[" + channel + "/" + info.Severity + "] " + info.Message;
            Main.GameLog.Add(line);
            ConsoleCapture.OnLog(channel, info.Message);
        }

        public void Destroy() { }
    }

    /// <summary>Hidden GameObject: drains the queue each frame, watches for state changes, runs coroutines.</summary>
    internal sealed class BridgeBehaviour : MonoBehaviour
    {
        internal BridgeConfig Config;
        readonly StateWatcher _watcher = new StateWatcher();

        bool _registered;

        void Update()
        {
            if (!_registered && Kingmaker.Game.HasInstance)
            {
                _registered = true;
                ConsoleCapture.RegisterLegacyCommands(msg => Main.Log.Log(msg));
                TestCommands.Register();
                TestCommands.FixCheatDefaults();
            }
            System.Threading.Interlocked.Increment(ref Main.Frame);
            Main.Queue.Drain(Config?.FrameBudgetMs ?? 8);
            TestCommands.Tick();
            try { _watcher.Tick(Main.EventLog); }
            catch (Exception e) { _watcher.Disable(e); }
        }
    }
}
