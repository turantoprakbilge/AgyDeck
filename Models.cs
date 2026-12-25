using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace AgyDeck
{
    public class QuickSnippet
    {
        public string Label { get; set; }
        public string Prompt { get; set; }

        public QuickSnippet() { Label = ""; Prompt = ""; }
        public QuickSnippet(string label, string prompt) { Label = label; Prompt = prompt; }
    }

    public class AppSettings
    {
        public string Theme { get; set; }
        public string Persona { get; set; }
        public bool AlwaysOnTop { get; set; }
        public bool AutoHideFullscreen { get; set; }
        public bool AutoHideOnBlur { get; set; }
        public bool StartWithWindows { get; set; }
        public bool QuietMode { get; set; }
        public double Scale { get; set; }
        public double IdleOpacity { get; set; }
        public int BubbleSeconds { get; set; }
        public string BubbleVerbosity { get; set; }
        public string OsToastMode { get; set; }
        public string SoundMode { get; set; }
        public string Hotkey { get; set; }
        public string QuickCaptureHotkey { get; set; }
        public string DefaultModel { get; set; }
        public string DefaultMode { get; set; }
        public string DefaultWorkDir { get; set; }
        public int MaxParallel { get; set; }
        public int TimeoutSeconds { get; set; }
        public bool HasCustomPos { get; set; }
        public double PosX { get; set; }
        public double PosY { get; set; }
        public bool DrawerWide { get; set; }
        public double DrawerWidth { get; set; }
        public double DrawerHeight { get; set; }
        public bool CompanionVisible { get; set; }
        public bool AutoStartServer { get; set; }
        public List<string> RecentDirs { get; set; }
        public List<QuickSnippet> QuickSnippets { get; set; }
        // 0 = legacy (<= v1.0.1) settings file; bumped by Normalize() after one-time migrations
        public int SettingsVersion { get; set; }

        public const int CurrentSettingsVersion = 3;

        public AppSettings()
        {
            Theme = "paper";
            Persona = "clip98";
            AlwaysOnTop = true;
            AutoHideFullscreen = true;
            AutoHideOnBlur = false;
            StartWithWindows = false;
            QuietMode = false;
            Scale = 1.0;
            IdleOpacity = 0.88;
            BubbleSeconds = 6;
            BubbleVerbosity = "balanced";
            OsToastMode = "when_closed";
            SoundMode = "chime";
            Hotkey = "Ctrl+Alt+Space";
            QuickCaptureHotkey = "Ctrl+Alt+S";
            DefaultModel = GeminiApiClient.AgyModelId;
            DefaultMode = "auto";
            DefaultWorkDir = StoragePaths.GetDefaultScratchDir();
            MaxParallel = 3;
            TimeoutSeconds = 600;
            HasCustomPos = false;
            PosX = 0;
            PosY = 0;
            DrawerWide = false;
            DrawerWidth = 0;
            DrawerHeight = 0;
            CompanionVisible = true;
            AutoStartServer = true;
            RecentDirs = new List<string>();
            QuickSnippets = DefaultQuickSnippets();
        }

        public static List<QuickSnippet> DefaultQuickSnippets()
        {
            return new List<QuickSnippet>
            {
                new QuickSnippet("/plan", "/plan "),
                new QuickSnippet("/goal", "/goal "),
                new QuickSnippet("Research", "Research and summarize: "),
                new QuickSnippet("Debug", "Inspect this folder and diagnose: ")
            };
        }

        public void Normalize()
        {
            if (Theme != "paper" && Theme != "carbon" && Theme != "classic98") Theme = "paper";
            if (Persona != "clip98" && Persona != "spark" && Persona != "bytebot" && Persona != "orb") Persona = "clip98";
            if (Scale < 0.72) Scale = 0.72;
            if (Scale > 1.50) Scale = 1.50;
            if (IdleOpacity < 0.40) IdleOpacity = 0.40;
            if (IdleOpacity > 1.00) IdleOpacity = 1.00;
            if (BubbleSeconds < 2) BubbleSeconds = 2;
            if (BubbleSeconds > 15) BubbleSeconds = 15;
            if (BubbleVerbosity != "off" && BubbleVerbosity != "whisper" && BubbleVerbosity != "balanced" && BubbleVerbosity != "live")
                BubbleVerbosity = "balanced";
            if (OsToastMode != "always" && OsToastMode != "when_closed" && OsToastMode != "off")
                OsToastMode = "when_closed";
            if (SoundMode != "chime" && SoundMode != "blip" && SoundMode != "off")
                SoundMode = "chime";
            if (DefaultMode != "default" && DefaultMode != "auto" && DefaultMode != "accept-edits" && DefaultMode != "plan" && DefaultMode != "sandbox")
                DefaultMode = "auto";
            if (MaxParallel < 1) MaxParallel = 1;
            if (MaxParallel > 6) MaxParallel = 6;
            if (TimeoutSeconds < 60) TimeoutSeconds = 60;
            if (TimeoutSeconds > 3600) TimeoutSeconds = 3600;
            DefaultModel = GeminiApiClient.NormalizeModel(DefaultModel);
            if (SettingsVersion < 2)
            {
                // v1.0.0 persisted gemini-helium-medium as the only/implicit default. The local-Antigravity
                // standard is gemini-helium-low, so migrate that legacy implicit default once
                // (users can still pick Medium/XHigh afterwards and it will stick).
                if (DefaultModel == GeminiApiClient.AgyMediumModelId)
                    DefaultModel = GeminiApiClient.AgyModelId;
                SettingsVersion = 2;
            }
            if (SettingsVersion < 3)
            {
                if (QuickCaptureHotkey == null) QuickCaptureHotkey = "Ctrl+Alt+S";
                if (QuickSnippets == null || QuickSnippets.Count == 0) QuickSnippets = DefaultQuickSnippets();
                SettingsVersion = CurrentSettingsVersion;
            }
            if (QuickCaptureHotkey == null) QuickCaptureHotkey = "Ctrl+Alt+S";
            if (DrawerWidth < 0) DrawerWidth = 0;
            if (DrawerWidth > 0 && DrawerWidth < 360) DrawerWidth = 360;
            if (DrawerWidth > 1100) DrawerWidth = 1100;
            if (DrawerHeight < 0) DrawerHeight = 0;
            if (DrawerHeight > 0 && DrawerHeight < 420) DrawerHeight = 420;
            if (DrawerHeight > 1200) DrawerHeight = 1200;
            if (string.IsNullOrEmpty(DefaultWorkDir)) DefaultWorkDir = StoragePaths.GetDefaultScratchDir();
            if (RecentDirs == null) RecentDirs = new List<string>();
            if (QuickSnippets == null) QuickSnippets = DefaultQuickSnippets();
            QuickSnippets.RemoveAll(delegate(QuickSnippet qs) { return qs == null || string.IsNullOrWhiteSpace(qs.Label) || string.IsNullOrEmpty(qs.Prompt); });
            if (QuickSnippets.Count > 10) QuickSnippets.RemoveRange(10, QuickSnippets.Count - 10);
            if (!RecentDirs.Contains(DefaultWorkDir) && System.IO.Directory.Exists(DefaultWorkDir))
            {
                RecentDirs.Insert(0, DefaultWorkDir);
                if (RecentDirs.Count > 8) RecentDirs.RemoveAt(8);
            }
        }
    }

    public class PermissionOption
    {
        public string OptionId { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
    }

    public class PendingPermission
    {
        public string RequestKey { get; set; }
        public string ToolName { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public bool BypassSandbox { get; set; }
        public List<PermissionOption> Options { get; set; }

        public PendingPermission()
        {
            RequestKey = "";
            ToolName = "";
            Kind = "";
            Title = "";
            Detail = "";
            Options = new List<PermissionOption>();
        }
    }

    public class SlashCommandInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }

        public SlashCommandInfo() { Name = ""; Description = ""; }
        public SlashCommandInfo(string name, string desc) { Name = name; Description = desc; }
    }

    public class TaskAttachment
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public long Size { get; set; }
    }

    public class TaskTurn
    {
        public string Role { get; set; }
        public string Text { get; set; }
        public string TimestampUtc { get; set; }
        public long DurationMs { get; set; }
        public List<TaskAttachment> Attachments { get; set; }

        public TaskTurn()
        {
            Role = "user";
            Text = "";
            TimestampUtc = DateTime.UtcNow.ToString("o");
            Attachments = new List<TaskAttachment>();
        }
    }

    public class TaskItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Prompt { get; set; }
        public string Status { get; set; }
        public string ConversationId { get; set; }
        public string Model { get; set; }
        public string Mode { get; set; }
        public string WorkDir { get; set; }
        public List<TaskAttachment> Attachments { get; set; }
        public List<TaskTurn> Turns { get; set; }
        public string StreamingText { get; set; }
        public string ResponseText { get; set; }
        public string CurrentActivity { get; set; }
        public List<string> Steps { get; set; }
        public string ErrorMessage { get; set; }
        public string CreatedAtUtc { get; set; }
        public string StartedAtUtc { get; set; }
        public string FinishedAtUtc { get; set; }
        public long DurationMs { get; set; }
        public long TtftMs { get; set; }
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
        public int ThinkingTokens { get; set; }
        public int TotalTokens { get; set; }
        public bool Unread { get; set; }
        public bool Pinned { get; set; }

        [ScriptIgnore]
        public PendingPermission PendingApproval { get; set; }

        [ScriptIgnore]
        public bool AllowAllForTask { get; set; }

        public TaskItem()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            Title = "";
            Prompt = "";
            Status = "queued";
            ConversationId = "";
            Model = "";
            Mode = "auto";
            WorkDir = "";
            Attachments = new List<TaskAttachment>();
            Turns = new List<TaskTurn>();
            StreamingText = "";
            ResponseText = "";
            CurrentActivity = "Queued...";
            Steps = new List<string>();
            ErrorMessage = "";
            CreatedAtUtc = DateTime.UtcNow.ToString("o");
            StartedAtUtc = "";
            FinishedAtUtc = "";
            Unread = false;
            Pinned = false;
        }

        public bool IsActive()
        {
            return Status == "queued" || Status == "running";
        }

        public string DisplayResponse()
        {
            if (!string.IsNullOrEmpty(ResponseText)) return ResponseText;
            if (!string.IsNullOrEmpty(StreamingText)) return StreamingText;
            return "";
        }

        public DateTime CreatedLocal()
        {
            DateTime dt;
            if (DateTime.TryParse(CreatedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                return dt.ToLocalTime();
            return DateTime.Now;
        }

        public DateTime StartedUtcDate()
        {
            DateTime dt;
            if (DateTime.TryParse(StartedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                return dt.ToUniversalTime();
            return DateTime.UtcNow;
        }
    }

    public class ModelInfo
    {
        public string Id { get; set; }
        public string Label { get; set; }

        public ModelInfo() { Id = ""; Label = ""; }
        public ModelInfo(string id, string label) { Id = id; Label = label; }
        public override string ToString() { return string.IsNullOrEmpty(Label) ? Id : Label; }
    }

    public class QuotaEntry
    {
        public string Group { get; set; }
        public string Window { get; set; }
        public int PercentRemaining { get; set; }
        public string ResetIso { get; set; }

        public QuotaEntry()
        {
            Group = "";
            Window = "";
            PercentRemaining = 0;
            ResetIso = "";
        }

        public string ShortReset()
        {
            if (string.IsNullOrEmpty(ResetIso)) return "Rolling";
            DateTime dt;
            if (!DateTime.TryParse(ResetIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                return ResetIso;
            TimeSpan diff = dt.ToUniversalTime() - DateTime.UtcNow;
            if (diff.TotalMinutes <= 1) return "Soon";
            if (diff.TotalHours < 1) return string.Format("in {0}m", (int)Math.Ceiling(diff.TotalMinutes));
            if (diff.TotalHours < 24) return string.Format("in {0}h {1}m", (int)diff.TotalHours, diff.Minutes);
            return dt.ToLocalTime().ToString("MMM d, HH:mm");
        }
    }

    public class SavedConversation
    {
        public string Id { get; set; }
        public string SizeText { get; set; }
        public string ModifiedText { get; set; }
        public string Status { get; set; }
        public string Title { get; set; }
    }

    public static class JsonUtil
    {
        public static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = 64 * 1024 * 1024;
            return s;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            return CreateSerializer().Deserialize<T>(json);
        }

        public static Dictionary<string, object> DeserializeDict(string json)
        {
            try
            {
                return CreateSerializer().Deserialize<Dictionary<string, object>>(json);
            }
            catch
            {
                return null;
            }
        }

        public static string GetStr(Dictionary<string, object> d, string key, string fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
                return v.ToString();
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
                catch
                {
                    int n;
                    if (int.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out n))
                        return n;
                }
            }
            return fallback;
        }

        public static double GetDouble(Dictionary<string, object> d, string key, double fallback)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch
                {
                    double n;
                    if (double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out n))
                        return n;
                }
            }
            return fallback;
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v))
                return v as Dictionary<string, object>;
            return null;
        }

        public static string MakeTitle(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return "Untitled Task";
            string s = prompt.Replace("\r", " ").Replace("\n", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            if (s.Length <= 54) return s;
            int cut = s.LastIndexOf(' ', 54);
            if (cut < 24) cut = 54;
            return s.Substring(0, cut).TrimEnd(',', ';', '.', ':', '-', ' ') + "...";
        }

        public static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= maxLen) return s;
            return s.Substring(0, Math.Max(0, maxLen - 1)).TrimEnd() + "\u2026";
        }

        public static string FormatDuration(long ms)
        {
            if (ms < 0) ms = 0;
            double sec = ms / 1000.0;
            if (sec < 60.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.#}s", sec);
            int totalSec = (int)Math.Round(sec);
            int min = totalSec / 60;
            int rem = totalSec % 60;
            if (min < 60) return string.Format("{0}m {1:00}s", min, rem);
            return string.Format("{0}h {1:00}m", min / 60, min % 60);
        }

        public static string FormatElapsedShort(TimeSpan ts)
        {
            if (ts.TotalSeconds < 0) ts = TimeSpan.Zero;
            if (ts.TotalMinutes < 60) return string.Format("{0}:{1:00}", (int)ts.TotalMinutes, ts.Seconds);
            return string.Format("{0}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
        }

        public static string FormatTokens(int count)
        {
            if (count <= 0) return "";
            if (count < 1000) return count + " tok";
            return string.Format(CultureInfo.InvariantCulture, "{0:0.#}k tok", count / 1000.0);
        }
    }
}
