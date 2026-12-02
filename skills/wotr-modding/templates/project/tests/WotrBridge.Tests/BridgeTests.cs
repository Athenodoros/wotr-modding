using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using WotrBridge.Core;
using Xunit;

namespace WotrBridge.Tests
{
    /// <summary>Stands in for the game. Records what it was asked to do.</summary>
    sealed class FakeGame : IGame
    {
        public bool DialogOpen = true;
        public readonly List<string> Commands = new List<string>();
        public int MainThreadId;
        public int? LastCallThread;

        void Mark() => LastCallThread = Thread.CurrentThread.ManagedThreadId;

        public object GetState(int logLines) { Mark(); return new { mode = "exploring", loading = false, logLines }; }

        public List<string> RunConsole(string command) { Mark(); Commands.Add(command); return new List<string> { "ran " + command }; }

        public List<string> ConsoleCommands() { Mark(); return new List<string> { "load", "save" }; }
        public object BlueprintIndexStart(bool rebuild) { Mark(); return new { running = true, rebuild }; }
        public object BlueprintIndexStatus() { Mark(); return new { running = false }; }
        public object SearchBlueprints(string q, string type, int limit) => new { q, type, limit };
        public object ListUnits(bool all) { Mark(); return new[] { new { id = "u1", all } }; }
        public object Camera(string unit, double? zoom, double? rotation) { Mark(); return new { unit, zoom, rotation }; }
        public object ListSaves() { Mark(); return new[] { new { name = "s1", file = "Manual_1.zks" } }; }
        public object LoadSave(string key) { Mark(); return new { loading = key }; }
        public readonly List<string> Saved = new List<string>();
        public object SaveAs(string name) { Mark(); Saved.Add(name); return new { saving = name }; }

        public void Answer(int? index, string id, Action<object> done, Action<Exception> fail)
        {
            Mark();
            if (!DialogOpen) throw new BridgeException(409, "no dialog open");
            if (index == 9) throw new BridgeException(422, "no such answer");
            // Like the game: the new cue arrives a frame later.
            Pending = () => done(new { picked = index?.ToString() ?? id });
        }

        public void StartDialog(string dialogGuid, string unitId, Action<object> done, Action<Exception> fail)
        {
            Mark();
            Pending = () => done(new { started = dialogGuid, unit = unitId });
        }

        public void CaptureScreenshot(float scale, Action<byte[]> done, Action<Exception> fail)
        {
            Mark();
            // Complete "a frame later", like the real end-of-frame coroutine.
            Pending = () => done(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' });
        }

        public Action Pending;
    }

    /// <summary>Spins up the real HTTP server with a fake game and a simulated main thread.</summary>
    sealed class Harness : IDisposable
    {
        public readonly FakeGame Game = new FakeGame();
        public readonly MainThreadQueue Queue = new MainThreadQueue();
        public readonly EventLog Events = new EventLog(capacity: 5);
        public readonly HttpServer Server;
        public readonly HttpClient Client = new HttpClient();
        public readonly string Token = new string('a', 64);
        readonly Thread _main;
        volatile bool _run = true;
        long _frame;

        public Harness(int timeoutMs = 2000, bool pumpMainThread = true)
        {
            var config = new BridgeConfig { MainThreadTimeoutMs = timeoutMs };
            var api = new BridgeApi(Game, Queue, Events, Token, config, () => Interlocked.Read(ref _frame), () => 1.0);
            Server = new HttpServer(api.Handle);
            Server.Start(0);
            Client.BaseAddress = new Uri("http://127.0.0.1:" + Server.Port);
            Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);

            _main = new Thread(() =>
            {
                Game.MainThreadId = Thread.CurrentThread.ManagedThreadId;
                while (_run)
                {
                    if (pumpMainThread)
                    {
                        Interlocked.Increment(ref _frame);
                        Queue.Drain(8);
                        var p = Game.Pending; Game.Pending = null; p?.Invoke();
                    }
                    Thread.Sleep(5);
                }
            }) { IsBackground = true };
            _main.Start();
        }

        public async Task<(int status, JObject json)> Get(string path)
        {
            var r = await Client.GetAsync(path);
            return ((int)r.StatusCode, JObject.Parse(await r.Content.ReadAsStringAsync()));
        }

        public async Task<(int status, JObject json)> Post(string path, string body)
        {
            var r = await Client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
            return ((int)r.StatusCode, JObject.Parse(await r.Content.ReadAsStringAsync()));
        }

        public void Dispose() { _run = false; Server.Dispose(); Client.Dispose(); }
    }

    public class AuthTests
    {
        [Fact]
        public async Task MissingTokenIs401()
        {
            using var h = new Harness();
            using var anon = new HttpClient { BaseAddress = h.Client.BaseAddress };
            var r = await anon.GetAsync("/health");
            Assert.Equal(401, (int)r.StatusCode);
        }

        [Fact]
        public async Task WrongTokenIs401()
        {
            using var h = new Harness();
            using var c = new HttpClient { BaseAddress = h.Client.BaseAddress };
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new string('b', 64));
            Assert.Equal(401, (int)(await c.GetAsync("/state")).StatusCode);
        }

        [Fact]
        public void TokenComparison()
        {
            var t = new string('x', 64);
            Assert.True(Token.Matches(t, "Bearer " + t));
            Assert.False(Token.Matches(t, t));
            Assert.False(Token.Matches(t, "Bearer " + t.Substring(1)));
            Assert.False(Token.Matches(t, null));
            Assert.False(Token.Matches("", "Bearer "));
        }

        [Fact]
        public void TokenIsCreatedOnceAndReused()
        {
            var dir = Path.Combine(Path.GetTempPath(), "wotr-bridge-test-" + Guid.NewGuid());
            try
            {
                var a = Token.LoadOrCreate(dir);
                var b = Token.LoadOrCreate(dir);
                Assert.Equal(64, a.Length);
                Assert.Equal(a, b);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void ListensOnLoopbackOnly()
        {
            using var h = new Harness();
            // Connecting via a non-loopback local address must fail.
            // Enumerate interfaces directly: the machine's hostname may not resolve in DNS.
            IPAddress lan = null;
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (lan == null && ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        lan = ua.Address;
            Assert.NotNull(lan); // this dev machine has a LAN interface; if not, the check is meaningless
            using var tcp = new TcpClient();
            Assert.ThrowsAny<SocketException>(() => tcp.Connect(lan, h.Server.Port));
        }
    }

    public class EndpointTests
    {
        [Fact]
        public async Task HealthAnswersWithoutMainThread()
        {
            using var h = new Harness(pumpMainThread: false);
            var (status, json) = await h.Get("/health");
            Assert.Equal(200, status);
            Assert.Equal(BridgeApi.Version, (string)json["bridge"]);
        }

        [Fact]
        public async Task StateRunsOnMainThread()
        {
            using var h = new Harness();
            var (status, json) = await h.Get("/state?log=7");
            Assert.Equal(200, status);
            Assert.Equal("exploring", (string)json["mode"]);
            Assert.Equal(7, (int)json["logLines"]);
            Assert.Equal(h.Game.MainThreadId, h.Game.LastCallThread);
        }

        [Fact]
        public async Task StateTimesOutWhenMainThreadStalls()
        {
            using var h = new Harness(timeoutMs: 200, pumpMainThread: false);
            var (status, json) = await h.Get("/state");
            Assert.Equal(504, status);
            Assert.Contains("main thread", (string)json["error"]);
        }

        [Fact]
        public async Task TimedOutWorkIsNotRunLate()
        {
            using var h = new Harness(timeoutMs: 100, pumpMainThread: false);
            await h.Post("/console", "{\"command\":\"late\"}");
            h.Queue.Drain(100); // main thread wakes up after the caller gave up
            Assert.Empty(h.Game.Commands);
        }

        [Fact]
        public async Task ConsoleRunsAndIsLogged()
        {
            using var h = new Harness();
            var (status, json) = await h.Post("/console", "{\"command\":\"load test_save\"}");
            Assert.Equal(200, status);
            Assert.Equal("ran load test_save", (string)json["output"][0]);
            var (_, ev) = await h.Get("/events?since=0");
            Assert.Equal("console", (string)ev["events"][0]["type"]);
        }

        [Fact]
        public async Task ConsoleCommandsAreListed()
        {
            using var h = new Harness();
            var (status, json) = await h.Get("/console/commands");
            Assert.Equal(200, status);
            Assert.Equal("load", (string)json["commands"][0]);
        }

        [Fact]
        public async Task SaveRequiresTestPrefix()
        {
            using var h = new Harness();
            Assert.Equal(400, (await h.Post("/save", "{\"name\":\"Quicksave1\"}")).status);
            Assert.Equal(400, (await h.Post("/save", "{}")).status);
            Assert.Empty(h.Game.Saved);
            Assert.Equal(200, (await h.Post("/save", "{\"name\":\"wotr_test_drezen\"}")).status);
            Assert.Equal(new[] { "wotr_test_drezen" }, h.Game.Saved);
        }

        [Fact]
        public async Task UnitsPassesAllFlag()
        {
            using var h = new Harness();
            Assert.False((bool)(await h.Get("/units")).json["units"][0]["all"]);
            Assert.True((bool)(await h.Get("/units?all=1")).json["units"][0]["all"]);
        }

        [Fact]
        public async Task BlueprintSearchPassesQuery()
        {
            using var h = new Harness();
            var (status, json) = await h.Get("/blueprints?q=seelah+companion&type=BlueprintUnit&limit=9999");
            Assert.Equal(200, status);
            Assert.Equal("seelah companion", (string)json["q"]);
            Assert.Equal(5000, (int)json["limit"]);
            Assert.True((bool)(await h.Post("/blueprints/index?rebuild=1", "")).json["rebuild"]);
        }

        [Fact]
        public async Task LoadAndListSaves()
        {
            using var h = new Harness();
            Assert.Equal("Manual_1.zks", (string)(await h.Get("/saves")).json["saves"][0]["file"]);
            Assert.Equal("Manual_1.zks", (string)(await h.Post("/load", "{\"file\":\"Manual_1.zks\"}")).json["loading"]);
            Assert.Equal(400, (await h.Post("/load", "{}")).status);
        }

        [Fact]
        public async Task ConsoleNeedsCommand()
        {
            using var h = new Harness();
            Assert.Equal(400, (await h.Post("/console", "{}")).status);
            Assert.Equal(400, (await h.Post("/console", "not json")).status);
        }

        [Fact]
        public async Task AnswerErrorsMapToStatusCodes()
        {
            using var h = new Harness();
            Assert.Equal(200, (await h.Post("/dialog/answer", "{\"index\":1}")).status);
            Assert.Equal(422, (await h.Post("/dialog/answer", "{\"index\":9}")).status);
            Assert.Equal(400, (await h.Post("/dialog/answer", "{}")).status);
            h.Game.DialogOpen = false;
            Assert.Equal(409, (await h.Post("/dialog/answer", "{\"id\":\"abc\"}")).status);
        }

        [Fact]
        public async Task StartDialogPassesUnit()
        {
            using var h = new Harness();
            var (status, json) = await h.Post("/dialog/start", "{\"dialog\":\"d1\",\"unit\":\"u1\"}");
            Assert.Equal(200, status);
            Assert.Equal("u1", (string)json["dialog"]["unit"]);
        }

        [Fact]
        public async Task ScreenshotCompletesAsynchronously()
        {
            using var h = new Harness();
            var r = await h.Client.GetAsync("/screenshot?scale=0.5");
            Assert.Equal(200, (int)r.StatusCode);
            Assert.Equal("image/png", r.Content.Headers.ContentType.MediaType);
            Assert.Equal(4, (await r.Content.ReadAsByteArrayAsync()).Length);
        }

        [Fact]
        public async Task UnknownPathAndWrongMethod()
        {
            using var h = new Harness();
            Assert.Equal(404, (await h.Get("/nope")).status);
            Assert.Equal(405, (await h.Get("/console")).status);
        }

        [Fact]
        public async Task ConcurrentRequestsAllSucceed()
        {
            using var h = new Harness();
            var tasks = new List<Task<(int, JObject)>>();
            for (int i = 0; i < 20; i++) tasks.Add(h.Post("/console", "{\"command\":\"c" + i + "\"}"));
            foreach (var (status, _) in await Task.WhenAll(tasks)) Assert.Equal(200, status);
            Assert.Equal(20, h.Game.Commands.Count);
        }
    }

    public class EventLogTests
    {
        [Fact]
        public void SinceReturnsNewEventsAndNext()
        {
            var log = new EventLog(capacity: 10, clock: () => 0);
            log.Record("a"); log.Record("b"); log.Record("c");
            var j = JObject.FromObject(log.Since(1));
            Assert.Equal(3, (long)j["next"]);
            Assert.Equal(new[] { "b", "c" }, j["events"].Select(e => (string)e["type"]));
            Assert.Null(j["truncated"]);
        }

        [Fact]
        public void RingBufferFlagsTruncation()
        {
            var log = new EventLog(capacity: 3, clock: () => 0);
            for (int i = 0; i < 5; i++) log.Record("e" + i);
            var j = JObject.FromObject(log.Since(0));
            Assert.True((bool)j["truncated"]);
            Assert.Equal(new[] { "e2", "e3", "e4" }, j["events"].Select(e => (string)e["type"]));
        }

        [Fact]
        public void LineBufferKeepsLastN()
        {
            var b = new LineBuffer(3);
            foreach (var s in new[] { "1", "2", "3", "4" }) b.Add(s);
            Assert.Equal(new[] { "3", "4" }, b.Last(2));
            Assert.Equal(new[] { "2", "3", "4" }, b.Last(50));
        }
    }

    static class Ext
    {
        public static IEnumerable<T> Select<T>(this JToken t, Func<JToken, T> f) { foreach (var x in t) yield return f(x); }
    }
}
