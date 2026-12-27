using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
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
            if (runWindow) WindowUi(screenshotDir);

            Console.WriteLine("Passed " + checks + " checks.");
            return 0;
        }
    }
}
