using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace WotrBridge.Core
{
    public sealed class HttpRequest
    {
        public string Method;
        public string Path;
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = "";

        public string Q(string key, string fallback = null) => Query.TryGetValue(key, out var v) ? v : fallback;
    }

    public sealed class HttpResponse
    {
        public int Status = 200;
        public string ContentType = "application/json";
        public byte[] Body = new byte[0];

        public static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Include,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        };

        public static HttpResponse Json(object value, int status = 200) => new HttpResponse
        {
            Status = status,
            Body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, JsonSettings)),
        };

        public static HttpResponse Error(int status, string message) => Json(new { error = message }, status);

        public static HttpResponse Png(byte[] png) => new HttpResponse { ContentType = "image/png", Body = png };
    }

    /// <summary>Thrown by handlers to produce a specific HTTP error.</summary>
    public sealed class BridgeException : Exception
    {
        public readonly int Status;
        public BridgeException(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>
    /// Minimal HTTP/1.1 server on a raw TcpListener, bound to loopback only.
    /// Used instead of HttpListener because the game's Mono profile may not ship a working one.
    /// One request per connection (Connection: close); requests are handled on thread-pool threads.
    /// </summary>
    public sealed class HttpServer : IDisposable
    {
        const int MaxHeaderBytes = 16 * 1024;
        const int MaxBodyBytes = 1024 * 1024;

        readonly Func<HttpRequest, HttpResponse> _handler;
        readonly Action<string> _log;
        TcpListener _listener;
        Thread _acceptThread;
        volatile bool _running;

        public int Port { get; private set; }

        public HttpServer(Func<HttpRequest, HttpResponse> handler, Action<string> log = null)
        {
            _handler = handler;
            _log = log ?? (_ => { });
        }

        /// <param name="port">0 picks a free port (used by tests).</param>
        public void Start(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "WotrBridge.Accept" };
            _acceptThread.Start();
        }

        void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception) { if (_running) continue; return; }
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 30000;
                    var stream = client.GetStream();
                    HttpResponse response;
                    HttpRequest request = null;
                    try
                    {
                        request = Read(stream);
                        response = request == null ? HttpResponse.Error(400, "malformed request") : _handler(request);
                    }
                    catch (BridgeException e) { response = HttpResponse.Error(e.Status, e.Message); }
                    catch (Exception e)
                    {
                        _log("handler error: " + e);
                        response = HttpResponse.Error(500, e.GetType().Name + ": " + e.Message);
                    }
                    Write(stream, response);
                }
                catch (Exception e) { _log("connection error: " + e.Message); }
            }
        }

        static HttpRequest Read(Stream stream)
        {
            // Read header block byte-by-byte up to CRLFCRLF (requests are tiny; simplicity wins).
            var header = new MemoryStream();
            int matched = 0;
            while (matched < 4)
            {
                int b = stream.ReadByte();
                if (b < 0) return null;
                header.WriteByte((byte)b);
                if (header.Length > MaxHeaderBytes) throw new BridgeException(431, "headers too large");
                matched = (b == (matched % 2 == 0 ? '\r' : '\n')) ? matched + 1 : (b == '\r' ? 1 : 0);
            }

            var lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return null;

            var req = new HttpRequest { Method = parts[0].ToUpperInvariant() };
            var target = parts[1];
            int q = target.IndexOf('?');
            req.Path = Uri.UnescapeDataString(q < 0 ? target : target.Substring(0, q));
            if (q >= 0)
            {
                foreach (var pair in target.Substring(q + 1).Split('&'))
                {
                    if (pair.Length == 0) continue;
                    int eq = pair.IndexOf('=');
                    var k = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                    var v = eq < 0 ? "" : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                    req.Query[k] = v;
                }
            }

            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c > 0) req.Headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
            }

            if (req.Headers.TryGetValue("Content-Length", out var lenStr) && int.TryParse(lenStr, out var len) && len > 0)
            {
                if (len > MaxBodyBytes) throw new BridgeException(413, "body too large");
                var buf = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n = stream.Read(buf, read, len - read);
                    if (n <= 0) return null;
                    read += n;
                }
                req.Body = Encoding.UTF8.GetString(buf);
            }
            return req;
        }

        static void Write(Stream stream, HttpResponse r)
        {
            var head = "HTTP/1.1 " + r.Status + " " + Reason(r.Status) + "\r\n" +
                       "Content-Type: " + r.ContentType + "\r\n" +
                       "Content-Length: " + r.Body.Length + "\r\n" +
                       "Connection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(r.Body, 0, r.Body.Length);
            stream.Flush();
        }

        static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                case 422: return "Unprocessable Entity";
                case 431: return "Request Header Fields Too Large";
                case 503: return "Service Unavailable";
                case 504: return "Gateway Timeout";
                default: return status >= 500 ? "Server Error" : "Error";
            }
        }

        public void Dispose()
        {
            _running = false;
            try { _listener?.Stop(); } catch { }
        }
    }
}
