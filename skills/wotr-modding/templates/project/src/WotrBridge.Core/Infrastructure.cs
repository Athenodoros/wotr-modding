using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace WotrBridge.Core
{
    public sealed class BridgeConfig
    {
        public int Port = 27183;
        public int MainThreadTimeoutMs = 10000;
        public double FrameBudgetMs = 8;

        /// <summary>~/.wotr-bridge (the user's home folder on every platform; Personal is Documents on Windows).
        /// The WOTR_BRIDGE_DIR environment variable overrides it.</summary>
        public static string DefaultDir
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("WOTR_BRIDGE_DIR");
                if (!string.IsNullOrEmpty(env)) return env;
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                return Path.Combine(home, ".wotr-bridge");
            }
        }

        public static BridgeConfig Load(string dir)
        {
            var path = Path.Combine(dir, "config.json");
            if (!File.Exists(path)) return new BridgeConfig();
            return JsonConvert.DeserializeObject<BridgeConfig>(File.ReadAllText(path)) ?? new BridgeConfig();
        }
    }

    public static class Token
    {
        /// <summary>Reads dir/token, creating it (32 random bytes, hex) if missing.</summary>
        public static string LoadOrCreate(string dir)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "token");
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (existing.Length >= 32) return existing;
            }
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(64);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            var token = sb.ToString();
            File.WriteAllText(path, token + "\n");
            TryRestrictPermissions(path);
            return token;
        }

        static void TryRestrictPermissions(string path)
        {
            // chmod 600 on macOS/Linux; harmless no-op elsewhere.
            try
            {
                if (Path.DirectorySeparatorChar != '/') return;
                using (var p = Process.Start(new ProcessStartInfo("/bin/chmod", "600 \"" + path + "\"")
                       { UseShellExecute = false, CreateNoWindow = true }))
                    p?.WaitForExit(2000);
            }
            catch { }
        }

        public static bool Matches(string expected, string authorizationHeader)
        {
            if (string.IsNullOrEmpty(expected) || authorizationHeader == null) return false;
            const string prefix = "Bearer ";
            if (!authorizationHeader.StartsWith(prefix, StringComparison.Ordinal)) return false;
            var given = authorizationHeader.Substring(prefix.Length).Trim();
            if (given.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < given.Length; i++) diff |= given[i] ^ expected[i];
            return diff == 0;
        }
    }

    /// <summary>
    /// Work handed from the listener thread to Unity's main thread.
    /// A work item may finish synchronously (the common case) or later, e.g. a screenshot that
    /// completes after WaitForEndOfFrame; either way it must call Complete or Fail exactly once.
    /// </summary>
    public sealed class MainThreadQueue
    {
        public sealed class Item
        {
            internal readonly Action<Item> Work;
            readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
            object _result;
            Exception _error;
            int _finished;

            internal Item(Action<Item> work) { Work = work; }

            /// <summary>True once completed, failed or timed out. Timed-out items are skipped, never run late.</summary>
            internal bool Finished => Volatile.Read(ref _finished) == 1;

            public void Complete(object result) { if (Interlocked.Exchange(ref _finished, 1) == 0) { _result = result; _done.Set(); } }
            public void Fail(Exception e) { if (Interlocked.Exchange(ref _finished, 1) == 0) { _error = e; _done.Set(); } }

            internal object Wait(int timeoutMs)
            {
                if (!_done.Wait(timeoutMs))
                {
                    Fail(new BridgeException(504, "main thread did not respond within " + timeoutMs + " ms (loading or hung?)"));
                }
                if (_error != null)
                {
                    if (_error is BridgeException) throw _error;
                    throw new Exception(_error.GetType().Name + ": " + _error.Message, _error);
                }
                return _result;
            }
        }

        readonly Queue<Item> _queue = new Queue<Item>();
        readonly object _lock = new object();

        public int Pending { get { lock (_lock) return _queue.Count; } }

        /// <summary>Called from any thread. Blocks until the main thread has run fn.</summary>
        public T Run<T>(Func<T> fn, int timeoutMs) => (T)RunAsync(item => item.Complete(fn()), timeoutMs);

        /// <summary>Called from any thread. work receives the item and must Complete/Fail it (possibly later).</summary>
        public object RunAsync(Action<Item> work, int timeoutMs)
        {
            var item = new Item(work);
            lock (_lock) _queue.Enqueue(item);
            return item.Wait(timeoutMs);
        }

        /// <summary>Called on the main thread every frame. Runs queued work until the budget is spent.</summary>
        public int Drain(double budgetMs)
        {
            var sw = Stopwatch.StartNew();
            int ran = 0;
            while (true)
            {
                Item item;
                lock (_lock)
                {
                    if (_queue.Count == 0) break;
                    item = _queue.Dequeue();
                }
                if (item.Finished) continue; // caller already gave up (timeout)
                try { item.Work(item); }
                catch (Exception e) { item.Fail(e); }
                ran++;
                if (sw.Elapsed.TotalMilliseconds >= budgetMs) break;
            }
            return ran;
        }
    }

    public sealed class BridgeEvent
    {
        public long seq;
        public double t;
        public string type;
        public object data;
    }

    /// <summary>Thread-safe ring buffer of events with monotonically increasing sequence numbers.</summary>
    public sealed class EventLog
    {
        readonly BridgeEvent[] _ring;
        readonly object _lock = new object();
        readonly Func<double> _clock;
        long _next; // seq of the next event to be recorded

        public EventLog(int capacity = 2000, Func<double> clock = null)
        {
            _ring = new BridgeEvent[capacity];
            var sw = Stopwatch.StartNew();
            _clock = clock ?? (() => sw.Elapsed.TotalSeconds);
        }

        public long Next { get { lock (_lock) return _next; } }

        public long Record(string type, object data = null)
        {
            lock (_lock)
            {
                var e = new BridgeEvent { seq = _next, t = Math.Round(_clock(), 3), type = type, data = data };
                _ring[_next % _ring.Length] = e;
                return _next++;
            }
        }

        public object Since(long since)
        {
            lock (_lock)
            {
                long oldest = Math.Max(0, _next - _ring.Length);
                bool truncated = since < oldest;
                long from = Math.Max(Math.Max(since, oldest), 0);
                var list = new List<BridgeEvent>();
                for (long s = from; s < _next; s++) list.Add(_ring[s % _ring.Length]);
                if (truncated) return new { next = _next, truncated = true, events = list };
                return new { next = _next, events = list };
            }
        }
    }

    /// <summary>Thread-safe ring buffer of recent log lines (Unity log, console output, etc.).</summary>
    public sealed class LineBuffer
    {
        readonly string[] _ring;
        readonly object _lock = new object();
        long _count;

        public LineBuffer(int capacity = 500) { _ring = new string[capacity]; }

        public void Add(string line)
        {
            lock (_lock) { _ring[_count % _ring.Length] = line; _count++; }
        }

        public List<string> Last(int n)
        {
            lock (_lock)
            {
                n = (int)Math.Min(Math.Min(n, _ring.Length), _count);
                var list = new List<string>(n);
                for (long i = _count - n; i < _count; i++) list.Add(_ring[i % _ring.Length]);
                return list;
            }
        }
    }
}
