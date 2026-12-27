using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Knock Knock")]
[assembly: System.Reflection.AssemblyProduct("Knock Knock")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace KnockKnock
{
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly AlertStore store;
        private readonly IndicatorForm indicator = new IndicatorForm();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly NotifyIcon tray;
        private readonly Icon appIcon;
        private readonly System.Windows.Forms.Timer reconcile = new System.Windows.Forms.Timer { Interval = 500 };
        private readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 40 };
        private FileSystemWatcher watcher;
        private List<AlertItem> active = new List<AlertItem>();
        private string lastMenuSignature = null;
        private bool exiting;

        public TrayContext(AlertStore store)
        {
            this.store = store;
            store.EnsureDirectory();

            indicator.AlertActivated += OnAlertActivated;
            indicator.AlertDismissed += OnAlertDismissed;

            appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            indicator.Icon = appIcon;

            tray = new NotifyIcon
            {
                Icon = appIcon,
                ContextMenuStrip = menu,
                Text = "Knock Knock: watching",
                Visible = true
            };

            debounce.Tick += delegate
            {
                debounce.Stop();
                RefreshAlerts();
            };

            reconcile.Tick += delegate { RefreshAlerts(); };

            SetupWatcher();
            RefreshAlerts();
            reconcile.Start();
        }

        private void SetupWatcher()
        {
            try
            {
                watcher = new FileSystemWatcher(store.AlertsDirectory, "*.json")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler trigger = delegate { ScheduleRefresh(); };
                RenamedEventHandler renamed = delegate { ScheduleRefresh(); };
                watcher.Created += trigger;
                watcher.Changed += trigger;
                watcher.Deleted += trigger;
                watcher.Renamed += renamed;
                watcher.Error += delegate { ScheduleRefresh(); };
            }
            catch (IOException) { watcher = null; }
            catch (UnauthorizedAccessException) { watcher = null; }
        }

        private void ScheduleRefresh()
        {
            if (exiting) return;
            try
            {
                if (indicator.IsHandleCreated)
                {
                    indicator.BeginInvoke((MethodInvoker)delegate
                    {
                        if (exiting) return;
                        debounce.Stop();
                        debounce.Start();
                    });
                }
            }
            catch (InvalidOperationException) { }
        }

        private void RefreshAlerts()
        {
            if (exiting) return;
            try
            {
                if (!Directory.Exists(store.AlertsDirectory))
                    store.EnsureDirectory();

                List<AlertItem> loaded = store.LoadActive(DateTimeOffset.UtcNow, AlertStore.IsProcessAlive, true);
                var visible = new List<AlertItem>(loaded.Count);

                foreach (AlertItem item in loaded)
                {
                    if (item.ClearOnFocus && item.Activate != null && item.Activate.HasTarget &&
                        WindowActivator.IsTargetForeground(item.Activate))
                    {
                        store.ClearById(item.Id);
                        continue;
                    }
                    visible.Add(item);
                }

                active = visible;
                indicator.SetAlerts(active);
                UpdateTray();
            }
            catch (Exception)
            {
                if (!exiting) SetTrayText("Knock Knock: waiting for alerts folder");
            }
        }

        private void OnAlertActivated(object sender, AlertEventArgs e)
        {
            if (exiting || e == null || e.Alert == null) return;
            AlertItem item = e.Alert;
            if (item.Activate != null && item.Activate.HasTarget)
                WindowActivator.Activate(item.Activate);
            if (item.ClearOnClick)
            {
                store.ClearById(item.Id);
                RefreshAlerts();
            }
        }

        private void OnAlertDismissed(object sender, AlertEventArgs e)
        {
            if (exiting || e == null || e.Alert == null) return;
            store.ClearById(e.Alert.Id);
            RefreshAlerts();
        }

        private void UpdateTray()
        {
            if (active.Count == 0)
                SetTrayText("Knock Knock: watching");
            else if (active.Count == 1)
                SetTrayText("Knock Knock: 1 alert active");
            else
                SetTrayText(String.Format("Knock Knock: {0} alerts active", active.Count));

            string sig = String.Join("\u001e", active.Select(a => a.Id + "|" + a.Title).ToArray());
            if (sig == lastMenuSignature) return;
            lastMenuSignature = sig;

            menu.Items.Clear();
            if (active.Count == 0)
            {
                var empty = new ToolStripMenuItem("No active alerts") { Enabled = false };
                menu.Items.Add(empty);
            }
            else
            {
                foreach (AlertItem item in active)
                {
                    AlertItem captured = item;
                    string label = captured.Title;
                    if (label.Length > 48) label = label.Substring(0, 45) + "...";
                    menu.Items.Add(label, null, delegate
                    {
                        if (captured.Activate != null && captured.Activate.HasTarget)
                            WindowActivator.Activate(captured.Activate);
                        if (captured.ClearOnClick)
                        {
                            store.ClearById(captured.Id);
                            RefreshAlerts();
                        }
                    });
                }
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Dismiss all alerts", null, delegate
                {
                    store.ClearAll();
                    RefreshAlerts();
                });
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open alerts folder", null, delegate
            {
                try
                {
                    store.EnsureDirectory();
                    using (Process.Start("explorer.exe", store.AlertsDirectory)) { }
                }
                catch (Exception) { }
            });
            menu.Items.Add("Exit Knock Knock", null, delegate
            {
                exiting = true;
                ExitThread();
            });
        }

        private void SetTrayText(string text)
        {
            if (text == null) text = "Knock Knock";
            if (text.Length > 63) text = text.Substring(0, 63);
            if (tray.Text != text) tray.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                exiting = true;
                reconcile.Dispose();
                debounce.Dispose();
                if (watcher != null) watcher.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                indicator.Dispose();
                if (appIcon != null) appIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Cli
    {
        public static bool IsCliInvocation(string[] args)
        {
            if (args == null || args.Length == 0) return false;
            string first = args[0];
            return String.Equals(first, "set", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "clear", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "list", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "version", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "--version", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "help", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "--help", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(first, "-h", StringComparison.OrdinalIgnoreCase);
        }

        public static string ExtractDaemonDir(string[] args)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (String.Equals(args[i], "--dir", StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return null;
        }

        public static int Run(string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr)
        {
            string cmd = args[0].ToLowerInvariant();
            try
            {
                switch (cmd)
                {
                    case "set": return RunSet(args, stdin, stderr);
                    case "clear": return RunClear(args, stderr);
                    case "list": return RunList(args, stdout);
                    case "version":
                    case "--version":
                        stdout.WriteLine("KnockKnock 1.0.0");
                        return 0;
                    case "help":
                    case "--help":
                    case "-h":
                        PrintHelp(stdout);
                        return 0;
                    default:
                        stderr.WriteLine("Unknown command: " + args[0]);
                        return 1;
                }
            }
            catch (Exception ex)
            {
                stderr.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        private static int RunSet(string[] args, TextReader stdin, TextWriter stderr)
        {
            string dirOverride = null;
            bool stdinJson = false;
            var item = new AlertItem();
            var target = new ActivateTarget();

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "--dir": dirOverride = RequireValue(args, ref i, a); break;
                    case "--stdin-json": stdinJson = true; break;
                    case "--id": item.Id = RequireValue(args, ref i, a); break;
                    case "--source": item.Source = RequireValue(args, ref i, a); break;
                    case "--title": item.Title = RequireValue(args, ref i, a); break;
                    case "--detail": item.Detail = RequireValue(args, ref i, a); break;
                    case "--action": item.ActionLabel = RequireValue(args, ref i, a); break;
                    case "--aumid": target.Aumid = RequireValue(args, ref i, a); break;
                    case "--package-family": target.PackageFamily = RequireValue(args, ref i, a); break;
                    case "--process":
                        target.ProcessNames = RequireValue(args, ref i, a)
                            .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim())
                            .Where(s => s.Length > 0)
                            .ToArray();
                        break;
                    case "--window-title": target.WindowTitleContains = RequireValue(args, ref i, a); break;
                    case "--hwnd": target.Hwnd = Int64.Parse(RequireValue(args, ref i, a), CultureInfo.InvariantCulture); break;
                    case "--clear-on-focus": item.ClearOnFocus = true; break;
                    case "--clear-on-click": item.ClearOnClick = true; break;
                    case "--owner-pid": item.OwnerPid = Int32.Parse(RequireValue(args, ref i, a), CultureInfo.InvariantCulture); break;
                    case "--ttl": item.TtlSeconds = Int32.Parse(RequireValue(args, ref i, a), CultureInfo.InvariantCulture); break;
                    case "--priority": item.Priority = Int32.Parse(RequireValue(args, ref i, a), CultureInfo.InvariantCulture); break;
                    default:
                        stderr.WriteLine("Unknown option for set: " + a);
                        return 1;
                }
            }

            if (stdinJson)
            {
                string raw = stdin.ReadToEnd();
                item = AlertJson.Deserialize(Encoding.UTF8.GetBytes(raw));
                if (item == null)
                {
                    stderr.WriteLine("Empty or invalid JSON payload on stdin.");
                    return 1;
                }
            }
            else if (target.HasTarget)
            {
                item.Activate = target;
            }

            item.UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var store = new AlertStore(AlertStore.ResolveAlertsDirectory(dirOverride));
            store.Set(item);
            return 0;
        }

        private static int RunClear(string[] args, TextWriter stderr)
        {
            string dirOverride = null;
            string id = null;
            string source = null;
            bool clearAll = false;

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "--dir": dirOverride = RequireValue(args, ref i, a); break;
                    case "--id": id = RequireValue(args, ref i, a); break;
                    case "--source": source = RequireValue(args, ref i, a); break;
                    case "--all": clearAll = true; break;
                    default:
                        if (!a.StartsWith("-", StringComparison.Ordinal) && id == null)
                            id = a;
                        else
                        {
                            stderr.WriteLine("Unknown option for clear: " + a);
                            return 1;
                        }
                        break;
                }
            }

            var store = new AlertStore(AlertStore.ResolveAlertsDirectory(dirOverride));
            if (clearAll) { store.ClearAll(); return 0; }
            if (!String.IsNullOrWhiteSpace(source)) { store.ClearBySource(source); return 0; }
            if (!String.IsNullOrWhiteSpace(id)) { store.ClearById(id); return 0; }

            stderr.WriteLine("Specify --id <id>, --source <source>, or --all.");
            return 1;
        }

        private static int RunList(string[] args, TextWriter stdout)
        {
            string dirOverride = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--dir") dirOverride = RequireValue(args, ref i, args[i]);
            }
            var store = new AlertStore(AlertStore.ResolveAlertsDirectory(dirOverride));
            List<AlertItem> active = store.LoadActive(DateTimeOffset.UtcNow, AlertStore.IsProcessAlive, false);
            stdout.WriteLine(AlertJson.SerializeList(active.ToArray()));
            return 0;
        }

        private static string RequireValue(string[] args, ref int index, string flag)
        {
            if (index + 1 >= args.Length)
                throw new ArgumentException("Missing value for " + flag);
            index++;
            return args[index];
        }

        private static void PrintHelp(TextWriter stdout)
        {
            stdout.WriteLine("Knock Knock - Always-on-top pulsing alert window for Windows");
            stdout.WriteLine();
            stdout.WriteLine("Usage:");
            stdout.WriteLine("  KnockKnock.exe [--dir <alertsDir>]");
            stdout.WriteLine("      Start the tray utility.");
            stdout.WriteLine();
            stdout.WriteLine("  KnockKnock.exe set --id <id> --title <text> [options]");
            stdout.WriteLine("      Create or update an alert.");
            stdout.WriteLine("      Options: --source, --detail, --action, --aumid, --package-family,");
            stdout.WriteLine("               --process <a,b>, --window-title, --hwnd, --clear-on-focus,");
            stdout.WriteLine("               --clear-on-click, --owner-pid, --ttl, --priority, --stdin-json, --dir");
            stdout.WriteLine();
            stdout.WriteLine("  KnockKnock.exe clear (--id <id> | --source <source> | --all) [--dir <alertsDir>]");
            stdout.WriteLine("      Remove one or more alerts.");
            stdout.WriteLine();
            stdout.WriteLine("  KnockKnock.exe list [--dir <alertsDir>]");
            stdout.WriteLine("      Output active alerts as JSON.");
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("kernel32.dll")]
        private static extern bool FreeConsole();

        private static void EnableDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (IntPtr)(-4)
                if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return;
            }
            catch (EntryPointNotFoundException) { }
            SetProcessDPIAware();
        }

        private static string MutexNameForDirectory(string alertsDir)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(alertsDir.ToLowerInvariant()));
                var sb = new StringBuilder(@"Local\KnockKnock_");
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (Cli.IsCliInvocation(args))
            {
                bool attached = false;
                if (!Console.IsOutputRedirected && !Console.IsErrorRedirected)
                    attached = AttachConsole(-1);
                try
                {
                    return Cli.Run(args, Console.In, Console.Out, Console.Error);
                }
                finally
                {
                    if (attached) FreeConsole();
                }
            }

            string alertsDir = AlertStore.ResolveAlertsDirectory(Cli.ExtractDaemonDir(args));
            bool first;
            using (var instance = new Mutex(true, MutexNameForDirectory(alertsDir), out first))
            {
                if (!first) return 0;
                EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var context = new TrayContext(new AlertStore(alertsDir)))
                {
                    Application.Run(context);
                }
                return 0;
            }
        }
    }
}
