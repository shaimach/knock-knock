using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

[assembly: System.Reflection.AssemblyTitle("Knock Knock Antigravity Hook")]
[assembly: System.Reflection.AssemblyProduct("Knock Knock")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace KnockKnock.AntigravityHook
{
    [DataContract]
    internal sealed class HookToolCall
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }
    }

    [DataContract]
    internal sealed class HookInput
    {
        [DataMember(Name = "hookEventName")]
        public string HookEventName { get; set; }

        [DataMember(Name = "conversationId")]
        public string ConversationId { get; set; }

        [DataMember(Name = "invocationNum")]
        public int InvocationNum { get; set; }

        [DataMember(Name = "terminationReason")]
        public string TerminationReason { get; set; }

        [DataMember(Name = "cwd")]
        public string Cwd { get; set; }

        [DataMember(Name = "workspacePaths")]
        public string[] WorkspacePaths { get; set; }

        [DataMember(Name = "toolCall")]
        public HookToolCall ToolCall { get; set; }
    }

    [DataContract]
    internal sealed class ActivateTarget
    {
        [DataMember(Name = "processNames", EmitDefaultValue = false)]
        public string[] ProcessNames { get; set; }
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

        [DataMember(Name = "priority", EmitDefaultValue = false)]
        public int Priority { get; set; }

        [DataMember(Name = "updatedAtUtc", EmitDefaultValue = false)]
        public string UpdatedAtUtc { get; set; }
    }

    internal static class Program
    {
        private const uint MoveFileReplaceExisting = 0x1;
        private static readonly Regex UnsafeChars = new Regex("[^A-Za-z0-9._-]+", RegexOptions.Compiled);
        private static readonly DataContractJsonSerializer InputSerializer = new DataContractJsonSerializer(typeof(HookInput));
        private static readonly DataContractJsonSerializer AlertSerializer = new DataContractJsonSerializer(typeof(AlertItem));

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

        private static int Main(string[] args)
        {
            string eventOverride = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--event") eventOverride = args[i + 1];
            }

            string response = "{}";
            try
            {
                string raw = Console.In.ReadToEnd();
                HookInput input = DeserializeInput(raw);
                string evt = !String.IsNullOrWhiteSpace(eventOverride)
                    ? eventOverride
                    : (input != null ? input.HookEventName : null);

                if (String.Equals(evt, "Stop", StringComparison.OrdinalIgnoreCase))
                    response = "{\"decision\":\"allow\"}";

                if (input != null && !String.IsNullOrWhiteSpace(evt))
                    HandleEvent(evt, input);
            }
            catch (Exception)
            {
                // Hooks must fail open and never disrupt Antigravity execution.
            }

            Console.Out.WriteLine(response);
            return 0;
        }

        private static void HandleEvent(string evt, HookInput input)
        {
            string id = BuildAlertId(input.ConversationId);
            string workspace = ExtractWorkspaceName(input);

            if (String.Equals(evt, "PreInvocation", StringComparison.OrdinalIgnoreCase))
            {
                if (input.InvocationNum == 0)
                    DeleteAlert(id);
                return;
            }

            if (String.Equals(evt, "PreToolUse", StringComparison.OrdinalIgnoreCase))
            {
                string tool = input.ToolCall != null ? input.ToolCall.Name : null;
                if (!String.Equals(tool, "ask_question", StringComparison.OrdinalIgnoreCase))
                    return;

                WriteAlert(new AlertItem
                {
                    Id = id,
                    Source = "antigravity",
                    Title = "Antigravity has a question",
                    Detail = workspace != null ? "Waiting in " + workspace : "Waiting for your answer",
                    ActionLabel = "Open Antigravity",
                    Activate = new ActivateTarget { ProcessNames = new[] { "Antigravity" } },
                    ClearOnFocus = false,
                    ClearOnClick = false,
                    Priority = 8,
                    UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                });
                return;
            }

            if (String.Equals(evt, "PostToolUse", StringComparison.OrdinalIgnoreCase))
            {
                string tool = input.ToolCall != null ? input.ToolCall.Name : null;
                if (String.Equals(tool, "ask_question", StringComparison.OrdinalIgnoreCase))
                    DeleteAlert(id);
                return;
            }

            if (String.Equals(evt, "Stop", StringComparison.OrdinalIgnoreCase))
            {
                if (String.Equals(input.TerminationReason, "USER_CANCELED", StringComparison.OrdinalIgnoreCase))
                {
                    DeleteAlert(id);
                    return;
                }

                bool isError = String.Equals(input.TerminationReason, "ERROR", StringComparison.OrdinalIgnoreCase);
                string title = isError ? "Antigravity hit an error" : "Antigravity has a message";
                string detail = isError
                    ? (workspace != null ? "Error in " + workspace : "Run stopped with an error")
                    : (workspace != null ? "Ready in " + workspace : "Turn finished");

                WriteAlert(new AlertItem
                {
                    Id = id,
                    Source = "antigravity",
                    Title = title,
                    Detail = detail,
                    ActionLabel = "Open Antigravity",
                    Activate = new ActivateTarget { ProcessNames = new[] { "Antigravity" } },
                    ClearOnFocus = true,
                    ClearOnClick = true,
                    Priority = 5,
                    UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                });
            }
        }

        private static string BuildAlertId(string conversationId)
        {
            if (String.IsNullOrWhiteSpace(conversationId)) return "antigravity";
            string safe = UnsafeChars.Replace(conversationId.Trim(), "-").Trim('-');
            if (safe.Length == 0) return "antigravity";
            if (safe.Length > 100) safe = safe.Substring(0, 100);
            return "antigravity-" + safe;
        }

        private static string ExtractWorkspaceName(HookInput input)
        {
            string candidate = null;
            if (input.WorkspacePaths != null && input.WorkspacePaths.Length > 0 &&
                !String.IsNullOrWhiteSpace(input.WorkspacePaths[0]))
            {
                candidate = input.WorkspacePaths[0];
            }
            else if (!String.IsNullOrWhiteSpace(input.Cwd))
            {
                candidate = input.Cwd;
            }
            if (candidate == null) return null;
            string trimmed = candidate.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            if (String.IsNullOrWhiteSpace(name)) return null;
            return name.Length > 36 ? name.Substring(0, 33) + "..." : name;
        }

        private static string ResolveAlertsDir()
        {
            string env = Environment.GetEnvironmentVariable("KNOCK_KNOCK_ALERTS_DIR");
            if (!String.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KnockKnock",
                "alerts");
        }

        private static HookInput DeserializeInput(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return null;
            byte[] bytes = Encoding.UTF8.GetBytes(raw);
            using (var ms = new MemoryStream(bytes))
            {
                return (HookInput)InputSerializer.ReadObject(ms);
            }
        }

        private static void WriteAlert(AlertItem item)
        {
            string dir = ResolveAlertsDir();
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string target = Path.Combine(dir, item.Id + ".json");
            string temp = Path.Combine(dir,
                item.Id + ".json." + Process.GetCurrentProcess().Id + "." + Guid.NewGuid().ToString("N") + ".tmp");

            byte[] payload;
            using (var ms = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, false, true, "  "))
                {
                    AlertSerializer.WriteObject(writer, item);
                    writer.Flush();
                }
                payload = ms.ToArray();
            }

            try
            {
                File.WriteAllBytes(temp, payload);
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    if (MoveFileEx(temp, target, MoveFileReplaceExisting)) return;
                    Thread.Sleep(20);
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void DeleteAlert(string id)
        {
            string path = Path.Combine(ResolveAlertsDir(), id + ".json");
            if (!File.Exists(path)) return;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    File.Delete(path);
                    return;
                }
                catch (FileNotFoundException) { return; }
                catch (DirectoryNotFoundException) { return; }
                catch (IOException) { Thread.Sleep(15); }
                catch (UnauthorizedAccessException) { return; }
            }
        }
    }
}
