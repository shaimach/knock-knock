using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace KnockKnock
{
    internal static class Tests
    {
        private static int checks;

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAIL: " + message);
            checks++;
        }

        private static void StoreAndJson()
        {
            string dir = Path.Combine(Path.GetTempPath(), "kk-store-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new AlertStore(dir);
                Check(AlertStore.IsValidId("codex"), "Simple id should be valid");
                Check(AlertStore.IsValidId("antigravity-conv_1.2"), "Punctuated id should be valid");
                Check(!AlertStore.IsValidId("../evil"), "Path traversal must be rejected");
                Check(!AlertStore.IsValidId("a/b"), "Slash in id must be rejected");
                Check(!AlertStore.IsValidId("."), "Dot id must be rejected");
                Check(!AlertStore.IsValidId(".."), "Double-dot id must be rejected");
                Check(!AlertStore.IsValidId(""), "Empty id must be rejected");

                var now = DateTimeOffset.UtcNow;
                var codex = new AlertItem
                {
                    Id = "codex",
                    Source = "codex",
                    Title = "Codex needs your permission",
                    Detail = "2 approvals pending",
                    ActionLabel = "Open Codex",
                    Priority = 10,
                    OwnerPid = Process.GetCurrentProcess().Id,
                    UpdatedAtUtc = now.ToString("O", CultureInfo.InvariantCulture),
                    Activate = new ActivateTarget
                    {
                        PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0",
                        Aumid = "OpenAI.Codex_2p2nqsd0c76g0!App",
                        ProcessNames = new[] { "ChatGPT", "Codex" }
                    }
                };
                store.Set(codex);

                var agy = new AlertItem
                {
                    Id = "antigravity-chat1",
                    Source = "antigravity",
                    Title = "Antigravity is waiting",
                    Detail = "Turn finished",
                    ActionLabel = "Open Antigravity",
                    ClearOnFocus = true,
                    Priority = 5,
                    UpdatedAtUtc = now.AddSeconds(-5).ToString("O", CultureInfo.InvariantCulture)
                };
                store.Set(agy);

                // Write a corrupt JSON file to ensure resilience.
                File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not valid json");

                List<AlertItem> loaded = store.LoadActive(now, AlertStore.IsProcessAlive, true);
                Check(loaded.Count == 2, "Expected 2 valid alerts, got " + loaded.Count);
                Check(loaded[0].Id == "codex", "Higher priority alert must come first");
                Check(loaded[1].Id == "antigravity-chat1", "Second alert should be antigravity");
                Check(loaded[0].Activate != null && loaded[0].Activate.Aumid == "OpenAI.Codex_2p2nqsd0c76g0!App",
                    "Activate target did not round-trip");

                // Test TTL expiration & pruning.
                var expiring = new AlertItem
                {
                    Id = "temp-ttl",
                    Source = "script",
                    Title = "Short lived",
                    TtlSeconds = 10,
                    UpdatedAtUtc = now.AddSeconds(-20).ToString("O", CultureInfo.InvariantCulture)
                };
                store.Set(expiring);
                loaded = store.LoadActive(now, AlertStore.IsProcessAlive, true);
                Check(loaded.Count == 2, "Expired alert should have been filtered");
                Check(!File.Exists(store.PathForId("temp-ttl")), "Expired alert file should have been pruned");

                // Test dead ownerPid pruning.
                var deadOwner = new AlertItem
                {
                    Id = "orphan",
                    Source = "watcher",
                    Title = "Orphan alert",
                    OwnerPid = 999999,
                    UpdatedAtUtc = now.ToString("O", CultureInfo.InvariantCulture)
                };
                store.Set(deadOwner);
                loaded = store.LoadActive(now, pid => pid == Process.GetCurrentProcess().Id, true);
                Check(loaded.Count == 2, "Alert with dead ownerPid should have been filtered");
                Check(!File.Exists(store.PathForId("orphan")), "Orphan alert file should have been pruned");

                // Test deferred alerts (delayMs / notBeforeUtc).
                var deferred = new AlertItem
                {
                    Id = "deferred-1",
                    Source = "antigravity",
                    Title = "Maybe waiting",
                    DelayMs = 5000,
                    UpdatedAtUtc = now.ToString("O", CultureInfo.InvariantCulture)
                };
                store.Set(deferred);
                Check(store.LoadActive(now, AlertStore.IsProcessAlive, false, false).Count == 2,
                    "Deferred alert should be hidden before notBeforeUtc");
                Check(store.LoadActive(now, AlertStore.IsProcessAlive, false, true).Count == 3,
                    "Deferred alert should be visible when includeDeferred=true");
                Check(store.LoadActive(now.AddSeconds(6), AlertStore.IsProcessAlive, false, false).Count == 3,
                    "Deferred alert should become active after notBeforeUtc");
                Check(store.ClearById("deferred-1"), "Deferred alert should be clearable before showing");

                // Test clear by source and clear all.
                Check(store.ClearBySource("antigravity") == 1, "ClearBySource should remove 1 antigravity alert");
                Check(store.LoadActive(now, AlertStore.IsProcessAlive, false).Count == 1, "Only codex should remain");
                Check(store.ClearAll() >= 1, "ClearAll should remove remaining json files");
                Check(store.LoadActive(now, AlertStore.IsProcessAlive, false).Count == 0, "Store should be empty after ClearAll");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static void CliCommands()
        {
            string dir = Path.Combine(Path.GetTempPath(), "kk-cli-" + Guid.NewGuid().ToString("N"));
            try
            {
                var stdout = new StringWriter();
                var stderr = new StringWriter();

                int code = Cli.Run(new[]
                {
                    "set", "--dir", dir,
                    "--id", "codex",
                    "--source", "codex",
                    "--title", "Codex needs your permission",
                    "--detail", "1 approval pending",
                    "--action", "Open Codex",
                    "--package-family", "OpenAI.Codex_2p2nqsd0c76g0",
                    "--aumid", "OpenAI.Codex_2p2nqsd0c76g0!App",
                    "--process", "ChatGPT,Codex",
                    "--priority", "10"
                }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI set failed: " + stderr.ToString());

                // Stdin JSON mode
                string jsonInput = "{\"id\":\"agy-1\",\"source\":\"antigravity\",\"title\":\"Antigravity needs input\",\"detail\":\"Question pending\",\"clearOnFocus\":true}";
                code = Cli.Run(new[] { "set", "--dir", dir, "--stdin-json" }, new StringReader(jsonInput), stdout, stderr);
                Check(code == 0, "CLI set --stdin-json failed: " + stderr.ToString());

                stdout = new StringWriter();
                code = Cli.Run(new[] { "list", "--dir", dir }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI list failed");
                string listed = stdout.ToString();
                Check(listed.Contains("Codex needs your permission") && listed.Contains("Antigravity needs input"),
                    "CLI list did not include both alerts");

                // Invalid id fails cleanly
                stderr = new StringWriter();
                code = Cli.Run(new[] { "set", "--dir", dir, "--id", "../bad", "--title", "Bad" }, TextReader.Null, stdout, stderr);
                Check(code != 0, "CLI set should fail for invalid id");

                // Clear by id
                code = Cli.Run(new[] { "clear", "--dir", dir, "--id", "codex" }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI clear --id failed");

                stdout = new StringWriter();
                Cli.Run(new[] { "list", "--dir", dir }, TextReader.Null, stdout, stderr);
                Check(!stdout.ToString().Contains("Codex needs your permission"), "Codex alert should be cleared");
                Check(stdout.ToString().Contains("Antigravity needs input"), "Antigravity alert should remain");

                // Clear by source
                code = Cli.Run(new[] { "clear", "--dir", dir, "--source", "antigravity" }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI clear --source failed");
                stdout = new StringWriter();
                Cli.Run(new[] { "list", "--dir", dir }, TextReader.Null, stdout, stderr);
                Check(!stdout.ToString().Contains("Antigravity"), "Antigravity alert should be cleared by source");

                // Bridge config CLI commands
                string cfgPath = Path.Combine(dir, "bridge.json");
                stdout = new StringWriter();
                stderr = new StringWriter();
                code = Cli.Run(new[] { "bridge", "init", "--config", cfgPath, "--port", "47629" }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI bridge init failed: " + stderr.ToString());
                Check(File.Exists(cfgPath), "bridge.json should exist after bridge init");

                stdout = new StringWriter();
                code = Cli.Run(new[] { "bridge", "token", "--config", cfgPath }, TextReader.Null, stdout, stderr);
                Check(code == 0 && stdout.ToString().Trim().Length >= 32, "CLI bridge token should output generated token");

                stdout = new StringWriter();
                code = Cli.Run(new[] { "bridge", "disable", "--config", cfgPath }, TextReader.Null, stdout, stderr);
                Check(code == 0, "CLI bridge disable failed");
                BridgeConfig disabledCfg = BridgeConfigStore.Load(cfgPath);
                Check(disabledCfg != null && !disabledCfg.Enabled && disabledCfg.Port == 47629,
                    "Bridge config should persist disabled state and port");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static HttpWebResponse SendHttp(string url, string method, string token, string jsonBody, out int statusCode, out string responseBody)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 3000;
            req.ReadWriteTimeout = 3000;
            req.KeepAlive = false;
            if (!String.IsNullOrEmpty(token))
                req.Headers["Authorization"] = "Bearer " + token;
            if (jsonBody != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream())
                {
                    s.Write(data, 0, data.Length);
                }
            }
            try
            {
                var resp = (HttpWebResponse)req.GetResponse();
                statusCode = (int)resp.StatusCode;
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    responseBody = reader.ReadToEnd();
                }
                return resp;
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp == null) throw;
                statusCode = (int)resp.StatusCode;
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    responseBody = reader.ReadToEnd();
                }
                return resp;
            }
        }

        private static int SendRawHttpStatus(int port, string method, string rawTarget, string token, string jsonBody, out string responseBody)
        {
            byte[] bodyBytes = jsonBody != null ? Encoding.UTF8.GetBytes(jsonBody) : new byte[0];
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} {1} HTTP/1.1\r\n", method, rawTarget);
            sb.Append("Host: 127.0.0.1\r\n");
            if (!String.IsNullOrEmpty(token))
                sb.AppendFormat(CultureInfo.InvariantCulture, "Authorization: Bearer {0}\r\n", token);
            if (jsonBody != null)
            {
                sb.Append("Content-Type: application/json; charset=utf-8\r\n");
                sb.AppendFormat(CultureInfo.InvariantCulture, "Content-Length: {0}\r\n", bodyBytes.Length);
            }
            sb.Append("Connection: close\r\n\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());

            using (var client = new TcpClient())
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                client.Connect(IPAddress.Loopback, port);
                using (NetworkStream stream = client.GetStream())
                {
                    stream.Write(headBytes, 0, headBytes.Length);
                    if (bodyBytes.Length > 0) stream.Write(bodyBytes, 0, bodyBytes.Length);
                    stream.Flush();
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string raw = reader.ReadToEnd();
                        int sep = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        responseBody = sep >= 0 ? raw.Substring(sep + 4) : String.Empty;
                        int firstLineEnd = raw.IndexOf("\r\n", StringComparison.Ordinal);
                        string statusLine = firstLineEnd >= 0 ? raw.Substring(0, firstLineEnd) : raw;
                        string[] parts = statusLine.Split(' ');
                        int code;
                        if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out code))
                            return code;
                        return 0;
                    }
                }
            }
        }

        private static void BridgeHttp()
        {
            string dir = Path.Combine(Path.GetTempPath(), "kk-bridge-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new AlertStore(dir);
                int notifications = 0;
                const string token = "test-secret-token-1234567890abcdef";
                using (var server = new BridgeServer(store, "127.0.0.1", 0, token, delegate { Interlocked.Increment(ref notifications); }))
                {
                    Check(server.TryStart(), "BridgeServer failed to start: " + server.LastError);
                    Check(server.ListeningPort > 0, "BridgeServer must bind an ephemeral port");
                    string baseUrl = "http://127.0.0.1:" + server.ListeningPort.ToString(CultureInfo.InvariantCulture);

                    int status;
                    string body;

                    // Health endpoint works without auth
                    using (SendHttp(baseUrl + "/health", "GET", null, null, out status, out body))
                    {
                        Check(status == 200 && body.Contains("\"ok\""), "GET /health should return 200 ok");
                    }

                    // Alerts require bearer token
                    using (SendHttp(baseUrl + "/alerts", "GET", null, null, out status, out body))
                    {
                        Check(status == 401, "GET /alerts without token must return 401, got " + status);
                    }
                    using (SendHttp(baseUrl + "/alerts", "GET", "wrong-token", null, out status, out body))
                    {
                        Check(status == 401, "GET /alerts with wrong token must return 401, got " + status);
                    }

                    // PUT remote alert
                    string payload = "{\"id\":\"remote-1\",\"source\":\"antigravity-remote\",\"title\":\"Remote ready\",\"detail\":\"my-vps\",\"delayMs\":0,\"priority\":5}";
                    using (SendHttp(baseUrl + "/alerts/remote-1", "PUT", token, payload, out status, out body))
                    {
                        Check(status == 200 && body.Contains("remote-1"), "PUT /alerts/remote-1 failed: " + status + " " + body);
                    }
                    Check(notifications >= 1, "Bridge PUT should trigger change callback");

                    // PUT deferred alert
                    string deferredPayload = "{\"id\":\"remote-delay\",\"source\":\"antigravity-remote\",\"title\":\"Pending approval\",\"delayMs\":60000,\"priority\":9}";
                    using (SendHttp(baseUrl + "/alerts", "POST", token, deferredPayload, out status, out body))
                    {
                        Check(status == 200, "POST /alerts deferred failed: " + status + " " + body);
                    }

                    // GET active excludes deferred by default, includes with includeDeferred=1
                    using (SendHttp(baseUrl + "/alerts", "GET", token, null, out status, out body))
                    {
                        Check(status == 200 && body.Contains("remote-1") && !body.Contains("remote-delay"),
                            "GET /alerts should return immediate alert only");
                    }
                    using (SendHttp(baseUrl + "/alerts?includeDeferred=1", "GET", token, null, out status, out body))
                    {
                        Check(status == 200 && body.Contains("remote-1") && body.Contains("remote-delay"),
                            "GET /alerts?includeDeferred=1 should include deferred alert");
                    }

                    // Path traversal rejected (sent raw so .NET Uri does not collapse ..%2F client-side)
                    status = SendRawHttpStatus(server.ListeningPort, "PUT", "/alerts/..%2Fevil", token, "{\"title\":\"Bad\"}", out body);
                    Check(status == 400, "Path traversal alert id must return 400, got " + status);

                    // DELETE by id clears deferred alert
                    using (SendHttp(baseUrl + "/alerts/remote-delay", "DELETE", token, null, out status, out body))
                    {
                        Check(status == 200 && body.Contains("\"removed\":true"), "DELETE deferred alert failed: " + body);
                    }

                    // DELETE by source clears remaining remote alert
                    using (SendHttp(baseUrl + "/alerts?source=antigravity-remote", "DELETE", token, null, out status, out body))
                    {
                        Check(status == 200 && body.Contains("\"removed\":1"), "DELETE by source failed: " + body);
                    }
                    Check(store.LoadActive(DateTimeOffset.UtcNow, AlertStore.IsProcessAlive, false, true).Count == 0,
                        "Store should be empty after bridge DELETE by source");
                }
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void SaveBitmap(Form form, string dir, string filename)
        {
            if (String.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(Path.Combine(dir, filename), ImageFormat.Png);
            }
        }

        private static void WindowUi(string screenshotDir)
        {
            SetProcessDPIAware();
            using (var indicator = new IndicatorForm())
            {
                string activatedId = null;
                string dismissedId = null;
                indicator.AlertActivated += delegate(object s, AlertEventArgs e) { activatedId = e.Alert.Id; };
                indicator.AlertDismissed += delegate(object s, AlertEventArgs e) { dismissedId = e.Alert.Id; };

                IntPtr before = GetForegroundWindow();
                var codex = new AlertItem
                {
                    Id = "codex",
                    Source = "codex",
                    Title = "Codex needs your permission",
                    Detail = "2 approvals pending",
                    ActionLabel = "Open Codex",
                    Priority = 10
                };
                var agy = new AlertItem
                {
                    Id = "antigravity-1",
                    Source = "antigravity",
                    Title = "Antigravity has a message",
                    Detail = "1 question waiting",
                    ActionLabel = "Open Antigravity",
                    Priority = 5
                };

                // 1. Single alert display & non-activating topmost flags
                indicator.SetAlerts(new[] { codex });
                Application.DoEvents();

                int exStyle = GetWindowLong(indicator.Handle, -20);
                Check(indicator.Visible, "Indicator must be visible with 1 alert");
                Check((exStyle & 0x00000008) != 0, "Window must have WS_EX_TOPMOST");
                Check((exStyle & 0x08000000) != 0, "Window must have WS_EX_NOACTIVATE");
                Check((exStyle & 0x00000080) != 0, "Window must have WS_EX_TOOLWINDOW");
                Check(GetForegroundWindow() == before, "Showing indicator must not steal foreground focus");

                SaveBitmap(indicator, screenshotDir, "01-single-alert-orange.png");

                // 2. Verify background pulses from orange to yellow while border stays steady
                int probeX = indicator.Width - indicator.BorderThicknessForTest - 6;
                int probeY = indicator.Height - indicator.BorderThicknessForTest - 6;
                using (var pixels = new Bitmap(indicator.Width, indicator.Height))
                {
                    indicator.DrawToBitmap(pixels, indicator.ClientRectangle);
                    Color start = pixels.GetPixel(probeX, probeY);
                    Color edge = pixels.GetPixel(1, 1);

                    Thread.Sleep(1400);
                    Application.DoEvents();

                    indicator.DrawToBitmap(pixels, indicator.ClientRectangle);
                    Color peak = pixels.GetPixel(probeX, probeY);
                    SaveBitmap(indicator, screenshotDir, "02-single-alert-yellow.png");

                    Check(peak.G > start.G + 80,
                        String.Format("Background did not pulse orange->yellow (start G={0}, peak G={1})", start.G, peak.G));
                    Check(pixels.GetPixel(1, 1) == edge, "Border must remain steady during pulse");
                }

                // 3. Multi-alert stacked display (Codex + Antigravity)
                int singleHeight = indicator.Height;
                indicator.SetAlerts(new[] { codex, agy });
                Application.DoEvents();
                Check(indicator.Height > singleHeight + 40, "Two alerts should grow window height");
                SaveBitmap(indicator, screenshotDir, "03-multi-alert.png");

                // Verify row click activates the right alert, and X click dismisses the right alert
                Rectangle row1 = indicator.GetRowBoundsForTest(1);
                Rectangle dismiss0 = indicator.GetDismissBoundsForTest(0);
                Check(!row1.IsEmpty && !dismiss0.IsEmpty, "Row and dismiss bounds must be computed");

                indicator.HandleClickAt(new Point(row1.Left + 20, row1.Top + row1.Height / 2));
                Check(activatedId == "antigravity-1", "Clicking second row should activate antigravity-1");

                indicator.HandleClickAt(new Point(dismiss0.Left + dismiss0.Width / 2, dismiss0.Top + dismiss0.Height / 2));
                Check(dismissedId == "codex", "Clicking first dismiss X should dismiss codex");

                // 4. Overflow indicator when >5 alerts
                var many = new List<AlertItem>();
                for (int i = 1; i <= 7; i++)
                {
                    many.Add(new AlertItem
                    {
                        Id = "a" + i,
                        Title = "Alert #" + i,
                        Detail = "Waiting on input",
                        ActionLabel = "Open App"
                    });
                }
                indicator.SetAlerts(many);
                Application.DoEvents();
                SaveBitmap(indicator, screenshotDir, "04-overflow-alerts.png");

                // 5. Clearing all hides indicator
                indicator.SetAlerts(new AlertItem[0]);
                Application.DoEvents();
                Check(!indicator.Visible, "Clearing all alerts must hide indicator");
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string screenshotDir = null;
            bool runWindow = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--window") runWindow = true;
                else if (args[i] == "--screenshots" && i + 1 < args.Length) screenshotDir = args[++i];
            }

            StoreAndJson();
            CliCommands();
            BridgeHttp();
            if (runWindow) WindowUi(screenshotDir);

            Console.WriteLine("Passed " + checks + " checks.");
            return 0;
        }
    }
}
