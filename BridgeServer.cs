using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KnockKnock
{
    [DataContract]
    internal sealed class BridgeConfig
    {
        public const int DefaultPort = 47621;
        public const string DefaultBindHost = "127.0.0.1";

        [DataMember(Name = "enabled")]
        public bool Enabled { get; set; }

        [DataMember(Name = "bindHost", EmitDefaultValue = false)]
        public string BindHost { get; set; }

        [DataMember(Name = "port")]
        public int Port { get; set; }

        [DataMember(Name = "token", EmitDefaultValue = false)]
        public string Token { get; set; }

        public string EffectiveBindHost()
        {
            return String.IsNullOrWhiteSpace(BindHost) ? DefaultBindHost : BindHost.Trim();
        }

        public int EffectivePort()
        {
            return Port > 0 && Port <= 65535 ? Port : DefaultPort;
        }
    }

    internal static class BridgeConfigStore
    {
        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(BridgeConfig));

        public static string ResolveConfigPath(string cliOverride)
        {
            if (!String.IsNullOrWhiteSpace(cliOverride))
                return Path.GetFullPath(cliOverride);
            string env = Environment.GetEnvironmentVariable("KNOCK_KNOCK_BRIDGE_CONFIG");
            if (!String.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env);
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KnockKnock",
                "bridge.json");
        }

        public static BridgeConfig Load(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0) return null;
                using (var ms = new MemoryStream(bytes))
                {
                    return (BridgeConfig)Serializer.ReadObject(ms);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SerializationException) { return null; }
            catch (InvalidDataContractException) { return null; }
        }

        public static void Save(string path, BridgeConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");
            string fullPath = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(fullPath);
            if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            byte[] payload;
            using (var ms = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                {
                    Serializer.WriteObject(writer, config);
                    writer.Flush();
                }
                payload = ms.ToArray();
            }

            string temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, payload);
                if (File.Exists(fullPath)) File.Delete(fullPath);
                File.Move(temp, fullPath);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static string GenerateToken()
        {
            byte[] bytes = new byte[32];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    internal sealed class BridgeServer : IDisposable
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 64 * 1024;
        private const int ClientTimeoutMs = 3000;

        private readonly AlertStore store;
        private readonly IPAddress bindAddress;
        private readonly int requestedPort;
        private readonly string token;
        private readonly Action onStoreChanged;

        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool stopping;

        public int ListeningPort { get; private set; }
        public string BindHost { get; private set; }
        public bool IsRunning { get; private set; }
        public string LastError { get; private set; }

        public BridgeServer(AlertStore store, string bindHost, int port, string token, Action onStoreChanged)
        {
            if (store == null) throw new ArgumentNullException("store");
            if (String.IsNullOrWhiteSpace(token))
                throw new ArgumentException("Bridge token is required.", "token");
            if (port < 0 || port > 65535)
                throw new ArgumentOutOfRangeException("port", "Port must be between 0 and 65535.");

            IPAddress addr;
            string host = String.IsNullOrWhiteSpace(bindHost) ? BridgeConfig.DefaultBindHost : bindHost.Trim();
            if (String.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                addr = IPAddress.Loopback;
            else if (!IPAddress.TryParse(host, out addr))
                throw new ArgumentException("Invalid bind host IP address: " + host, "bindHost");

            this.store = store;
            this.bindAddress = addr;
            this.BindHost = addr.ToString();
            this.requestedPort = port;
            this.token = token.Trim();
            this.onStoreChanged = onStoreChanged;
        }

        public bool TryStart()
        {
            try
            {
                listener = new TcpListener(bindAddress, requestedPort);
                listener.Start(32);
                ListeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                IsRunning = true;
                LastError = null;

                acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "KnockKnock.BridgeAccept"
                };
                acceptThread.Start();
                return true;
            }
            catch (SocketException ex)
            {
                LastError = ex.Message;
                IsRunning = false;
                return false;
            }
            catch (ObjectDisposedException ex)
            {
                LastError = ex.Message;
                IsRunning = false;
                return false;
            }
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (stopping) break;
                    Thread.Sleep(50);
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (client != null)
                {
                    ThreadPool.QueueUserWorkItem(HandleClientWork, client);
                }
            }
        }

        private void HandleClientWork(object state)
        {
            var client = (TcpClient)state;
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = ClientTimeoutMs;
                    client.SendTimeout = ClientTimeoutMs;
                    using (NetworkStream stream = client.GetStream())
                    {
                        HandleHttpRequest(stream);
                    }
                }
            }
            catch (Exception)
            {
                // Keep bridge resilient against aborted/malformed client sockets.
            }
        }

        private void HandleHttpRequest(NetworkStream stream)
        {
            byte[] headerBytes;
            byte[] bodyPrefix;
            int headerStatus = ReadHeaders(stream, out headerBytes, out bodyPrefix);
            if (headerStatus != 200)
            {
                if (headerStatus == 431) WriteJsonResponse(stream, 431, "Request Header Fields Too Large", "{\"error\":\"headers too large\"}");
                else if (headerStatus == 400) WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"malformed request\"}");
                return;
            }

            string headerText = Encoding.ASCII.GetString(headerBytes);
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || String.IsNullOrWhiteSpace(lines[0]))
            {
                WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"empty request line\"}");
                return;
            }

            string[] parts = lines[0].Split(' ');
            if (parts.Length < 2)
            {
                WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid request line\"}");
                return;
            }

            string method = parts[0].ToUpperInvariant();
            string rawTarget = parts[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (String.IsNullOrEmpty(line)) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                headers[name] = value;
            }

            string path = rawTarget;
            string query = String.Empty;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0)
            {
                path = rawTarget.Substring(0, qIdx);
                query = rawTarget.Substring(qIdx + 1);
            }

            if (method == "GET" && path == "/health")
            {
                WriteJsonResponse(stream, 200, "OK", "{\"status\":\"ok\",\"version\":\"1.1.0\"}");
                return;
            }

            string authHeader;
            if (!headers.TryGetValue("Authorization", out authHeader) || !IsAuthorized(authHeader))
            {
                WriteJsonResponse(stream, 401, "Unauthorized", "{\"error\":\"unauthorized\"}");
                return;
            }

            int contentLength = 0;
            string clHeader;
            if (headers.TryGetValue("Content-Length", out clHeader))
            {
                if (!Int32.TryParse(clHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid Content-Length\"}");
                    return;
                }
                if (contentLength > MaxBodyBytes)
                {
                    WriteJsonResponse(stream, 413, "Payload Too Large", "{\"error\":\"body exceeds 64 KiB limit\"}");
                    return;
                }
            }

            byte[] body = new byte[0];
            if (contentLength > 0)
            {
                body = ReadBody(stream, bodyPrefix, contentLength);
                if (body == null)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"incomplete request body\"}");
                    return;
                }
            }

            Dictionary<string, string> queryParams = ParseQuery(query);

            if (method == "GET" && (path == "/alerts" || path == "/alerts/"))
            {
                string incDef;
                bool includeDeferred = queryParams.TryGetValue("includeDeferred", out incDef) &&
                    (incDef == "1" || String.Equals(incDef, "true", StringComparison.OrdinalIgnoreCase));
                List<AlertItem> active = store.LoadActive(DateTimeOffset.UtcNow, AlertStore.IsProcessAlive, false, includeDeferred);
                WriteJsonResponse(stream, 200, "OK", AlertJson.SerializeList(active.ToArray()));
                return;
            }

            if ((method == "POST" || method == "PUT") && (path == "/alerts" || path == "/alerts/" || path.StartsWith("/alerts/", StringComparison.Ordinal)))
            {
                string pathId = null;
                if (path.Length > "/alerts/".Length)
                {
                    pathId = Uri.UnescapeDataString(path.Substring("/alerts/".Length));
                    if (!AlertStore.IsValidId(pathId))
                    {
                        WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid alert id\"}");
                        return;
                    }
                }

                if (body.Length == 0)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"empty JSON body\"}");
                    return;
                }

                AlertItem item;
                try
                {
                    item = AlertJson.Deserialize(body);
                }
                catch (Exception)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid alert JSON\"}");
                    return;
                }

                if (item == null)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"empty alert payload\"}");
                    return;
                }

                if (!String.IsNullOrEmpty(pathId))
                {
                    if (!String.IsNullOrEmpty(item.Id) && !String.Equals(item.Id, pathId, StringComparison.Ordinal))
                    {
                        WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"path id does not match body id\"}");
                        return;
                    }
                    item.Id = pathId;
                }

                if (!AlertStore.IsValidId(item.Id))
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid alert id\"}");
                    return;
                }
                if (String.IsNullOrWhiteSpace(item.Title))
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"title is required\"}");
                    return;
                }

                // Remote producers do not share Windows PID space with this machine.
                item.OwnerPid = 0;
                item.UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

                try
                {
                    store.Set(item);
                }
                catch (ArgumentException ex)
                {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"" + EscapeJson(ex.Message) + "\"}");
                    return;
                }

                NotifyStoreChanged();
                WriteJsonResponse(stream, 200, "OK", "{\"ok\":true,\"id\":\"" + EscapeJson(item.Id) + "\"}");
                return;
            }

            if (method == "DELETE" && (path == "/alerts" || path == "/alerts/" || path.StartsWith("/alerts/", StringComparison.Ordinal)))
            {
                if (path.Length > "/alerts/".Length)
                {
                    string id = Uri.UnescapeDataString(path.Substring("/alerts/".Length));
                    if (!AlertStore.IsValidId(id))
                    {
                        WriteJsonResponse(stream, 400, "Bad Request", "{\"error\":\"invalid alert id\"}");
                        return;
                    }
                    bool removed = store.ClearById(id);
                    if (removed) NotifyStoreChanged();
                    WriteJsonResponse(stream, 200, "OK", "{\"ok\":true,\"removed\":" + (removed ? "true" : "false") + "}");
                    return;
                }

                string source;
                if (queryParams.TryGetValue("source", out source) && !String.IsNullOrWhiteSpace(source))
                {
                    int removedCount = store.ClearBySource(source);
                    if (removedCount > 0) NotifyStoreChanged();
                    WriteJsonResponse(stream, 200, "OK", "{\"ok\":true,\"removed\":" + removedCount.ToString(CultureInfo.InvariantCulture) + "}");
                    return;
                }

                int allRemoved = store.ClearAll();
                if (allRemoved > 0) NotifyStoreChanged();
                WriteJsonResponse(stream, 200, "OK", "{\"ok\":true,\"removed\":" + allRemoved.ToString(CultureInfo.InvariantCulture) + "}");
                return;
            }

            WriteJsonResponse(stream, 404, "Not Found", "{\"error\":\"not found\"}");
        }

        private void NotifyStoreChanged()
        {
            if (onStoreChanged != null)
            {
                try { onStoreChanged(); }
                catch (Exception) { }
            }
        }

        private bool IsAuthorized(string authHeader)
        {
            if (String.IsNullOrEmpty(authHeader)) return false;
            const string prefix = "Bearer ";
            if (!authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string supplied = authHeader.Substring(prefix.Length).Trim();
            return ConstantTimeEquals(supplied, token);
        }

        private static bool ConstantTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            int diff = ba.Length ^ bb.Length;
            int min = ba.Length < bb.Length ? ba.Length : bb.Length;
            for (int i = 0; i < min; i++)
                diff |= ba[i] ^ bb[i];
            return diff == 0;
        }

        private static int ReadHeaders(NetworkStream stream, out byte[] headerBytes, out byte[] bodyPrefix)
        {
            headerBytes = null;
            bodyPrefix = new byte[0];
            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[1024];
                while (ms.Length <= MaxHeaderBytes)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) return ms.Length == 0 ? 0 : 400;
                    ms.Write(buf, 0, n);

                    byte[] all = ms.ToArray();
                    int endIdx = FindHeaderEnd(all);
                    if (endIdx >= 0)
                    {
                        headerBytes = new byte[endIdx];
                        Buffer.BlockCopy(all, 0, headerBytes, 0, endIdx);
                        int prefixStart = endIdx + 4;
                        int prefixLen = all.Length - prefixStart;
                        if (prefixLen > 0)
                        {
                            bodyPrefix = new byte[prefixLen];
                            Buffer.BlockCopy(all, prefixStart, bodyPrefix, 0, prefixLen);
                        }
                        return 200;
                    }
                }
                return 431;
            }
        }

        private static int FindHeaderEnd(byte[] data)
        {
            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private static byte[] ReadBody(NetworkStream stream, byte[] prefix, int contentLength)
        {
            byte[] body = new byte[contentLength];
            int copied = prefix.Length < contentLength ? prefix.Length : contentLength;
            if (copied > 0) Buffer.BlockCopy(prefix, 0, body, 0, copied);

            while (copied < contentLength)
            {
                int n = stream.Read(body, copied, contentLength - copied);
                if (n <= 0) return null;
                copied += n;
            }
            return body;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (String.IsNullOrEmpty(query)) return result;
            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (String.IsNullOrEmpty(pair)) continue;
                int eq = pair.IndexOf('=');
                if (eq < 0)
                {
                    result[Uri.UnescapeDataString(pair.Replace('+', ' '))] = String.Empty;
                }
                else
                {
                    string k = Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '));
                    string v = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                    result[k] = v;
                }
            }
            return result;
        }

        private static void WriteJsonResponse(NetworkStream stream, int statusCode, string reason, string jsonBody)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
            string head = String.Format(
                CultureInfo.InvariantCulture,
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                statusCode, reason, bodyBytes.Length);
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private static string EscapeJson(string s)
        {
            if (String.IsNullOrEmpty(s)) return String.Empty;
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            stopping = true;
            IsRunning = false;
            if (listener != null)
            {
                try { listener.Stop(); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                listener = null;
            }
        }
    }
}
