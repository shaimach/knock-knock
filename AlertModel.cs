using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KnockKnock
{
    [DataContract]
    internal sealed class ActivateTarget
    {
        [DataMember(Name = "aumid", EmitDefaultValue = false)]
        public string Aumid { get; set; }

        [DataMember(Name = "packageFamily", EmitDefaultValue = false)]
        public string PackageFamily { get; set; }

        [DataMember(Name = "processNames", EmitDefaultValue = false)]
        public string[] ProcessNames { get; set; }

        [DataMember(Name = "windowTitleContains", EmitDefaultValue = false)]
        public string WindowTitleContains { get; set; }

        [DataMember(Name = "hwnd", EmitDefaultValue = false)]
        public long Hwnd { get; set; }

        public bool HasTarget
        {
            get
            {
                return Hwnd != 0 ||
                    !String.IsNullOrWhiteSpace(Aumid) ||
                    !String.IsNullOrWhiteSpace(PackageFamily) ||
                    (ProcessNames != null && ProcessNames.Length > 0);
            }
        }
    }

    [DataContract]
    internal sealed class AlertItem
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "source", EmitDefaultValue = false)]
        public string Source { get; set; }

        [DataMember(Name = "title")]
        public string Title { get; set; }

        [DataMember(Name = "detail", EmitDefaultValue = false)]
        public string Detail { get; set; }

        [DataMember(Name = "actionLabel", EmitDefaultValue = false)]
        public string ActionLabel { get; set; }

        [DataMember(Name = "activate", EmitDefaultValue = false)]
        public ActivateTarget Activate { get; set; }

        [DataMember(Name = "clearOnFocus", EmitDefaultValue = false)]
        public bool ClearOnFocus { get; set; }

        [DataMember(Name = "clearOnClick", EmitDefaultValue = false)]
        public bool ClearOnClick { get; set; }

        [DataMember(Name = "ownerPid", EmitDefaultValue = false)]
        public int OwnerPid { get; set; }

        [DataMember(Name = "ttlSeconds", EmitDefaultValue = false)]
        public int TtlSeconds { get; set; }

        [DataMember(Name = "delayMs", EmitDefaultValue = false)]
        public int DelayMs { get; set; }

        [DataMember(Name = "notBeforeUtc", EmitDefaultValue = false)]
        public string NotBeforeUtc { get; set; }

        [DataMember(Name = "priority", EmitDefaultValue = false)]
        public int Priority { get; set; }

        [DataMember(Name = "updatedAtUtc", EmitDefaultValue = false)]
        public string UpdatedAtUtc { get; set; }

        public string BuildSubtitle()
        {
            string d = String.IsNullOrWhiteSpace(Detail) ? null : Detail.Trim();
            string a = String.IsNullOrWhiteSpace(ActionLabel) ? null : ActionLabel.Trim();
            if (d != null && a != null) return d + "  \u00b7  " + a;
            if (d != null) return d;
            if (a != null) return a;
            return String.Empty;
        }

        public DateTimeOffset ParsedUpdatedAtUtc()
        {
            DateTimeOffset dt;
            if (!String.IsNullOrEmpty(UpdatedAtUtc) &&
                DateTimeOffset.TryParse(UpdatedAtUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
            {
                return dt;
            }
            return DateTimeOffset.MinValue;
        }

        public DateTimeOffset ParsedNotBeforeUtc()
        {
            DateTimeOffset dt;
            if (!String.IsNullOrEmpty(NotBeforeUtc) &&
                DateTimeOffset.TryParse(NotBeforeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
            {
                return dt;
            }
            return DateTimeOffset.MinValue;
        }

        public string ContentSignature()
        {
            string aumid = Activate != null ? Activate.Aumid : null;
            string fam = Activate != null ? Activate.PackageFamily : null;
            string procs = Activate != null && Activate.ProcessNames != null
                ? String.Join(",", Activate.ProcessNames)
                : null;
            string wtitle = Activate != null ? Activate.WindowTitleContains : null;
            long hwnd = Activate != null ? Activate.Hwnd : 0;
            return String.Join("\u001f", new[]
            {
                Id ?? "",
                Source ?? "",
                Title ?? "",
                Detail ?? "",
                ActionLabel ?? "",
                aumid ?? "",
                fam ?? "",
                procs ?? "",
                wtitle ?? "",
                hwnd.ToString(CultureInfo.InvariantCulture),
                ClearOnFocus ? "1" : "0",
                ClearOnClick ? "1" : "0",
                Priority.ToString(CultureInfo.InvariantCulture)
            });
        }
    }

    internal static class AlertJson
    {
        private static readonly DataContractJsonSerializer ItemSerializer =
            new DataContractJsonSerializer(typeof(AlertItem));
        private static readonly DataContractJsonSerializer ListSerializer =
            new DataContractJsonSerializer(typeof(AlertItem[]));

        public static byte[] Serialize(AlertItem item)
        {
            using (var ms = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                {
                    ItemSerializer.WriteObject(writer, item);
                    writer.Flush();
                }
                return ms.ToArray();
            }
        }

        public static string SerializeList(AlertItem[] items)
        {
            using (var ms = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                {
                    ListSerializer.WriteObject(writer, items ?? new AlertItem[0]);
                    writer.Flush();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static AlertItem Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            {
                return (AlertItem)ItemSerializer.ReadObject(ms);
            }
        }
    }

    internal sealed class AlertStore
    {
        private static readonly Regex ValidIdPattern = new Regex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.Compiled);
        private const uint MoveFileReplaceExisting = 0x1;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

        public string AlertsDirectory { get; private set; }

        public AlertStore(string alertsDirectory)
        {
            if (String.IsNullOrWhiteSpace(alertsDirectory))
                throw new ArgumentException("Alerts directory cannot be empty.", "alertsDirectory");
            AlertsDirectory = Path.GetFullPath(alertsDirectory);
        }

        public static string ResolveAlertsDirectory(string cliOverride)
        {
            if (!String.IsNullOrWhiteSpace(cliOverride))
                return Path.GetFullPath(cliOverride);
            string env = Environment.GetEnvironmentVariable("KNOCK_KNOCK_ALERTS_DIR");
            if (!String.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env);
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KnockKnock",
                "alerts");
        }

        public static bool IsValidId(string id)
        {
            return !String.IsNullOrEmpty(id) &&
                id != "." && id != ".." &&
                ValidIdPattern.IsMatch(id);
        }

        public string PathForId(string id)
        {
            if (!IsValidId(id))
                throw new ArgumentException("Invalid alert id '" + id + "'. Use 1-128 chars of [A-Za-z0-9._-].", "id");
            return Path.Combine(AlertsDirectory, id + ".json");
        }

        public void EnsureDirectory()
        {
            if (!Directory.Exists(AlertsDirectory))
                Directory.CreateDirectory(AlertsDirectory);
        }

        public void Set(AlertItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (!IsValidId(item.Id))
                throw new ArgumentException("Invalid alert id '" + item.Id + "'. Use 1-128 chars of [A-Za-z0-9._-].", "item");
            if (String.IsNullOrWhiteSpace(item.Title))
                throw new ArgumentException("Alert title is required.", "item");

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            if (String.IsNullOrWhiteSpace(item.UpdatedAtUtc))
                item.UpdatedAtUtc = nowUtc.ToString("O", CultureInfo.InvariantCulture);

            if (item.DelayMs > 0 && String.IsNullOrWhiteSpace(item.NotBeforeUtc))
            {
                DateTimeOffset anchor = item.ParsedUpdatedAtUtc();
                if (anchor == DateTimeOffset.MinValue) anchor = nowUtc;
                item.NotBeforeUtc = anchor.AddMilliseconds(item.DelayMs).ToString("O", CultureInfo.InvariantCulture);
            }
            item.DelayMs = 0;

            EnsureDirectory();
            string target = PathForId(item.Id);
            string temp = Path.Combine(AlertsDirectory,
                item.Id + ".json." + Process.GetCurrentProcess().Id + "." + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] payload = AlertJson.Serialize(item);

            try
            {
                File.WriteAllBytes(temp, payload);
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    if (MoveFileEx(temp, target, MoveFileReplaceExisting))
                        return;
                    Thread.Sleep(25);
                }
                int err = Marshal.GetLastWin32Error();
                throw new IOException("Failed to atomically replace alert file '" + target + "' (Win32 error " + err + ").");
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public bool ClearById(string id)
        {
            string path = PathForId(id);
            if (!File.Exists(path)) return false;
            return TryDeleteFile(path);
        }

        public int ClearBySource(string source)
        {
            if (String.IsNullOrWhiteSpace(source) || !Directory.Exists(AlertsDirectory)) return 0;
            int removed = 0;
            foreach (string path in SafeEnumerateJsonFiles())
            {
                AlertItem item = TryReadAlert(path);
                if (item != null && String.Equals(item.Source, source, StringComparison.OrdinalIgnoreCase))
                {
                    if (TryDeleteFile(path)) removed++;
                }
            }
            return removed;
        }

        public int ClearAll()
        {
            if (!Directory.Exists(AlertsDirectory)) return 0;
            int removed = 0;
            foreach (string path in SafeEnumerateJsonFiles())
            {
                if (TryDeleteFile(path)) removed++;
            }
            return removed;
        }

        public List<AlertItem> LoadActive(DateTimeOffset nowUtc, Func<int, bool> isPidAlive, bool pruneStale)
        {
            return LoadActive(nowUtc, isPidAlive, pruneStale, false);
        }

        public List<AlertItem> LoadActive(DateTimeOffset nowUtc, Func<int, bool> isPidAlive, bool pruneStale, bool includeDeferred)
        {
            var result = new List<AlertItem>();
            if (!Directory.Exists(AlertsDirectory)) return result;

            foreach (string path in SafeEnumerateJsonFiles())
            {
                AlertItem item = TryReadAlert(path);
                if (item == null || !IsValidId(item.Id) || String.IsNullOrWhiteSpace(item.Title))
                    continue;

                bool expired = false;
                if (item.TtlSeconds > 0)
                {
                    DateTimeOffset updated = item.ParsedUpdatedAtUtc();
                    if (updated == DateTimeOffset.MinValue)
                    {
                        try { updated = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero); }
                        catch (IOException) { updated = nowUtc; }
                    }
                    if (updated.AddSeconds(item.TtlSeconds) <= nowUtc)
                        expired = true;
                }

                bool ownerDead = false;
                if (!expired && item.OwnerPid > 0 && isPidAlive != null && !isPidAlive(item.OwnerPid))
                    ownerDead = true;

                if (expired || ownerDead)
                {
                    if (pruneStale) TryDeleteFile(path);
                    continue;
                }

                if (!includeDeferred)
                {
                    DateTimeOffset notBefore = item.ParsedNotBeforeUtc();
                    if (notBefore != DateTimeOffset.MinValue && notBefore > nowUtc)
                        continue;
                }

                result.Add(item);
            }

            result.Sort(delegate(AlertItem a, AlertItem b)
            {
                int p = b.Priority.CompareTo(a.Priority);
                if (p != 0) return p;
                int t = a.ParsedUpdatedAtUtc().CompareTo(b.ParsedUpdatedAtUtc());
                if (t != 0) return t;
                return String.CompareOrdinal(a.Id, b.Id);
            });
            return result;
        }

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return !p.HasExited;
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; } // Access denied => process exists.
        }

        private string[] SafeEnumerateJsonFiles()
        {
            try { return Directory.GetFiles(AlertsDirectory, "*.json"); }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        private static AlertItem TryReadAlert(string path)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    byte[] bytes;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    using (var ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        bytes = ms.ToArray();
                    }
                    if (bytes.Length == 0) return null;
                    return AlertJson.Deserialize(bytes);
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (SerializationException) { return null; }
                catch (InvalidDataContractException) { return null; }
                catch (IOException) { Thread.Sleep(15); }
                catch (UnauthorizedAccessException) { return null; }
            }
            return null;
        }

        private static bool TryDeleteFile(string path)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return false;
                    File.Delete(path);
                    return true;
                }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                catch (IOException) { Thread.Sleep(20); }
                catch (UnauthorizedAccessException) { return false; }
            }
            return false;
        }
    }
}
