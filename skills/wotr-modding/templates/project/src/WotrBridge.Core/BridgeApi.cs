using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace WotrBridge.Core
{
    /// <summary>
    /// Everything the bridge needs from the game. Every method is called on Unity's main thread.
    /// The real implementation is GameApi in src/WotrBridge; tests use a fake.
    /// Throw BridgeException for expected failures (e.g. 409 "no dialog open").
    /// </summary>
    public interface IGame
    {
        /// <summary>Snapshot object serialised as the /state response (contract: the wotr-modding skill, references/testing.md).</summary>
        object GetState(int logLines);

        /// <summary>Runs one developer-console line and returns what the console printed.</summary>
        List<string> RunConsole(string command);

        /// <summary>Start (or rebuild) the blueprint name index; returns status.</summary>
        object BlueprintIndexStart(bool rebuild);

        /// <summary>Index build status.</summary>
        object BlueprintIndexStatus();

        /// <summary>Search the index by name terms and/or exact type name.</summary>
        object SearchBlueprints(string q, string type, int limit);

        /// <summary>Units in the loaded area: [{id, name, blueprint, position, dialogs:[{id,name}]}].</summary>
        object ListUnits(bool all);
        /// <summary>Move the camera: focus a unit (UniqueId or name substring), set zoom (0..1, 0 = closest) and rotation (degrees).</summary>
        object Camera(string unit, double? zoom, double? rotation);

        /// <summary>All saves: [{name, file, type, area}].</summary>
        object ListSaves();

        /// <summary>Starts loading a save matched by exact file name or save name. Returns at once; poll /state.</summary>
        object LoadSave(string fileOrName);

        /// <summary>Creates a NEW save with this name (BridgeApi enforces the wotr_test_ prefix).</summary>
        object SaveAs(string name);

        /// <summary>Names of the console commands currently registered.</summary>
        List<string> ConsoleCommands();

        /// <summary>
        /// Selects an answer by index or id. Calls done with the new dialog state (null if it closed)
        /// once the game has moved on, which can be a few frames later.
        /// </summary>
        void Answer(int? index, string id, Action<object> done, Action<Exception> fail);

        /// <summary>Starts a dialog by blueprint guid, optionally with a unit uid. Calls done once it is open.</summary>
        void StartDialog(string dialogGuid, string unitId, Action<object> done, Action<Exception> fail);

        /// <summary>Captures the next rendered frame as PNG and calls done (possibly a frame later).</summary>
        void CaptureScreenshot(float scale, Action<byte[]> done, Action<Exception> fail);
    }

    /// <summary>Routes authenticated HTTP requests to IGame via the main-thread queue.</summary>
    public sealed class BridgeApi
    {
        public const string Version = "0.2.0";
        public const string TestSavePrefix = "wotr_test_";

        readonly IGame _game;
        readonly MainThreadQueue _queue;
        readonly EventLog _events;
        readonly string _token;
        readonly BridgeConfig _config;
        readonly Func<long> _frame;
        readonly Func<double> _uptime;

        public BridgeApi(IGame game, MainThreadQueue queue, EventLog events, string token, BridgeConfig config,
                         Func<long> frame, Func<double> uptime)
        {
            _game = game; _queue = queue; _events = events; _token = token; _config = config;
            _frame = frame; _uptime = uptime;
        }

        public HttpResponse Handle(HttpRequest req)
        {
            req.Headers.TryGetValue("Authorization", out var auth);
            if (!Token.Matches(_token, auth)) return HttpResponse.Error(401, "missing or bad token");

            int timeout = _config.MainThreadTimeoutMs;
            switch (req.Method + " " + req.Path.TrimEnd('/'))
            {
                case "GET /health":
                    return HttpResponse.Json(new { bridge = Version, frame = _frame(), uptimeSec = Math.Round(_uptime(), 1), pending = _queue.Pending });

                case "GET /events":
                    return HttpResponse.Json(_events.Since(ParseLong(req.Q("since"), 0)));

                case "GET /state":
                {
                    int n = (int)Math.Max(0, Math.Min(200, ParseLong(req.Q("log"), 20)));
                    return HttpResponse.Json(_queue.Run(() => _game.GetState(n), timeout));
                }

                case "POST /console":
                {
                    var cmd = (string)Body(req)["command"];
                    if (string.IsNullOrWhiteSpace(cmd)) throw new BridgeException(400, "body needs {\"command\": \"...\"}");
                    var output = _queue.Run(() => _game.RunConsole(cmd), timeout);
                    _events.Record("console", new { command = cmd });
                    return HttpResponse.Json(new { command = cmd, output });
                }

                case "POST /blueprints/index":
                    return HttpResponse.Json(_queue.Run(() => _game.BlueprintIndexStart(req.Q("rebuild") == "1"), timeout));

                case "GET /blueprints/index":
                    return HttpResponse.Json(_queue.Run(() => _game.BlueprintIndexStatus(), timeout));

                case "GET /blueprints":
                {
                    int limit = (int)Math.Max(1, Math.Min(5000, ParseLong(req.Q("limit"), 50)));
                    var q = req.Q("q"); var type = req.Q("type");
                    // Search touches only our own index, not game state: fine off the main thread.
                    return HttpResponse.Json(_game.SearchBlueprints(q, type, limit));
                }

                case "GET /units":
                    return HttpResponse.Json(new { units = _queue.Run(() => _game.ListUnits(req.Q("all") == "1"), timeout) });

                case "POST /camera":
                {
                    var b = Body(req);
                    var r = _queue.Run(() => _game.Camera((string)b["unit"], (double?)b["zoom"], (double?)b["rotation"]), timeout);
                    return HttpResponse.Json(r);
                }

                case "GET /saves":
                    return HttpResponse.Json(new { saves = _queue.Run(() => _game.ListSaves(), timeout) });

                case "POST /load":
                {
                    var b = Body(req);
                    var key = (string)b["file"] ?? (string)b["name"];
                    if (string.IsNullOrEmpty(key)) throw new BridgeException(400, "body needs {\"file\": \"Manual_5_....zks\"} or {\"name\": \"...\"}");
                    var r = _queue.Run(() => _game.LoadSave(key), timeout);
                    _events.Record("load_requested", new { save = key });
                    return HttpResponse.Json(r);
                }

                case "POST /save":
                {
                    var name = (string)Body(req)["name"];
                    if (string.IsNullOrEmpty(name) || !name.StartsWith(TestSavePrefix, StringComparison.Ordinal))
                        throw new BridgeException(400, "save name must start with \"" + TestSavePrefix + "\" (never touch real saves)");
                    var r = _queue.Run(() => _game.SaveAs(name), timeout);
                    _events.Record("save_requested", new { name });
                    return HttpResponse.Json(r);
                }

                case "GET /console/commands":
                    return HttpResponse.Json(new { commands = _queue.Run(() => _game.ConsoleCommands(), timeout) });

                case "POST /dialog/answer":
                {
                    var b = Body(req);
                    int? index = b["index"] != null && b["index"].Type == JTokenType.Integer ? (int?)(int)b["index"] : null;
                    var id = (string)b["id"];
                    if (index == null && string.IsNullOrEmpty(id)) throw new BridgeException(400, "body needs {\"index\": n} or {\"id\": \"guid\"}");
                    return HttpResponse.Json(new { dialog = _queue.RunAsync(item => _game.Answer(index, id, item.Complete, item.Fail), timeout) });
                }

                case "POST /dialog/start":
                {
                    var b = Body(req);
                    var dialog = (string)b["dialog"];
                    if (string.IsNullOrEmpty(dialog)) throw new BridgeException(400, "body needs {\"dialog\": \"guid\", \"unit\"?: \"uid\"}");
                    var unit = (string)b["unit"];
                    return HttpResponse.Json(new { dialog = _queue.RunAsync(item => _game.StartDialog(dialog, unit, item.Complete, item.Fail), timeout) });
                }

                case "GET /screenshot":
                {
                    float scale = 1f;
                    if (req.Q("scale") != null && !float.TryParse(req.Q("scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out scale))
                        throw new BridgeException(400, "scale must be a number");
                    scale = Math.Max(0.05f, Math.Min(1f, scale));
                    var png = (byte[])_queue.RunAsync(item => _game.CaptureScreenshot(scale, item.Complete, item.Fail), timeout);
                    return HttpResponse.Png(png);
                }
            }

            return KnownPath(req.Path)
                ? HttpResponse.Error(405, "wrong method for " + req.Path)
                : HttpResponse.Error(404, "unknown endpoint " + req.Path);
        }

        static readonly HashSet<string> Paths = new HashSet<string>
            { "/health", "/events", "/state", "/console", "/console/commands", "/saves", "/load", "/save", "/units", "/blueprints", "/blueprints/index", "/dialog/answer", "/dialog/start", "/screenshot", "/camera" };

        static bool KnownPath(string p) => Paths.Contains(p.TrimEnd('/'));

        static JObject Body(HttpRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Body)) return new JObject();
            try { return JObject.Parse(req.Body); }
            catch (Exception) { throw new BridgeException(400, "body is not a JSON object"); }
        }

        static long ParseLong(string s, long fallback) =>
            long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }
}
