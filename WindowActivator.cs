using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace KnockKnock
{
    internal static class WindowActivator
    {
        private static readonly Regex SafeAumidPattern =
            new Regex(@"^[A-Za-z0-9._-]+![A-Za-z0-9._-]+$", RegexOptions.Compiled);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder name);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

        private const int SwRestore = 9;

        public static bool Activate(ActivateTarget target)
        {
            if (target == null || !target.HasTarget) return false;

            if (target.Hwnd != 0)
            {
                var hwnd = new IntPtr(target.Hwnd);
                if (IsWindow(hwnd) && FocusWindow(hwnd)) return true;
            }

            IntPtr found = FindWindow(target);
            if (found != IntPtr.Zero && FocusWindow(found)) return true;

            if (!String.IsNullOrWhiteSpace(target.Aumid) && SafeAumidPattern.IsMatch(target.Aumid))
            {
                try
                {
                    using (Process p = Process.Start("explorer.exe", @"shell:AppsFolder\" + target.Aumid))
                    {
                        return p != null;
                    }
                }
                catch (Win32Exception) { return false; }
                catch (InvalidOperationException) { return false; }
            }

            return false;
        }

        public static bool IsTargetForeground(ActivateTarget target)
        {
            if (target == null || !target.HasTarget) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            if (target.Hwnd != 0 && fg == new IntPtr(target.Hwnd)) return true;

            if (!String.IsNullOrWhiteSpace(target.WindowTitleContains))
            {
                string title = ReadWindowTitle(fg);
                if (title.IndexOf(target.WindowTitleContains, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
                if (String.IsNullOrWhiteSpace(target.PackageFamily) &&
                    (target.ProcessNames == null || target.ProcessNames.Length == 0))
                    return true;
            }

            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            if (pid == 0) return false;

            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (!String.IsNullOrWhiteSpace(target.PackageFamily))
                    {
                        string fam = TryGetPackageFamily(p);
                        if (!target.PackageFamily.Equals(fam, StringComparison.OrdinalIgnoreCase))
                            return false;
                        if (target.ProcessNames == null || target.ProcessNames.Length == 0)
                            return true;
                    }

                    if (target.ProcessNames != null && target.ProcessNames.Length > 0)
                    {
                        foreach (string name in target.ProcessNames)
                        {
                            if (!String.IsNullOrWhiteSpace(name) &&
                                String.Equals(p.ProcessName, NormalizeProcessName(name), StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }

            return false;
        }

        private static IntPtr FindWindow(ActivateTarget target)
        {
            string[] names = target.ProcessNames;
            if (names == null || names.Length == 0) return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            foreach (string rawName in names)
            {
                if (String.IsNullOrWhiteSpace(rawName)) continue;
                string name = NormalizeProcessName(rawName);
                Process[] procs;
                try { procs = Process.GetProcessesByName(name); }
                catch (InvalidOperationException) { continue; }
                catch (Win32Exception) { continue; }

                foreach (Process p in procs)
                using (p)
                {
                    try
                    {
                        if (!String.IsNullOrWhiteSpace(target.PackageFamily))
                        {
                            string fam = TryGetPackageFamily(p);
                            if (!target.PackageFamily.Equals(fam, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        IntPtr main = p.MainWindowHandle;
                        if (main == IntPtr.Zero) continue;
                        if (!String.IsNullOrWhiteSpace(target.WindowTitleContains))
                        {
                            string title = ReadWindowTitle(main);
                            if (title.IndexOf(target.WindowTitleContains, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                        }
                        found = main;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            return found;
        }

        private static bool FocusWindow(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SwRestore);
            return SetForegroundWindow(hwnd);
        }

        private static string TryGetPackageFamily(Process p)
        {
            try
            {
                int length = 128;
                var family = new StringBuilder(length);
                if (GetPackageFamilyName(p.Handle, ref length, family) == 0)
                    return family.ToString();
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (EntryPointNotFoundException) { }
            return null;
        }

        private static string ReadWindowTitle(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString(0, len) : String.Empty;
        }

        private static string NormalizeProcessName(string name)
        {
            string trimmed = name.Trim();
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return trimmed.Substring(0, trimmed.Length - 4);
            return trimmed;
        }
    }
}
