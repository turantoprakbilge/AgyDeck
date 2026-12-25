using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AgyDeck
{
    public class AgyRunner
    {
        private static readonly object _pathLock = new object();
        private static string _cachedAgyPath = null;

        private readonly object _queueLock = new object();
        private readonly Queue<PendingJob> _queue = new Queue<PendingJob>();
        private readonly Dictionary<string, Process> _runningProcs = new Dictionary<string, Process>();
        private readonly Dictionary<string, string> _runningAcpSessions = new Dictionary<string, string>();
        private readonly Dictionary<string, System.Net.HttpWebRequest> _runningWebReqs = new Dictionary<string, System.Net.HttpWebRequest>();
        private readonly HashSet<string> _cancelledIds = new HashSet<string>();
        private readonly Func<AppSettings> _getSettings;
        private readonly AcpClient _acp = new AcpClient();
        private volatile bool _shuttingDown = false;

        public bool IsAcpWarm { get { return _acp.IsAlive; } }
        public string AcpStatusSummary { get { return _acp.StatusSummary; } }

        public event Action<TaskItem> TaskUpdated;
        public event Action<TaskItem, string> TaskMilestone;
        public event Action<TaskItem, bool> TaskFinished;
        public event Action<TaskItem, PendingPermission> TaskPermissionRequested;

        private class PendingJob
        {
            public TaskItem Task;
            public string PromptText;
            public bool IsFollowUp;
            public List<TaskAttachment> Attachments;
        }

        public List<SlashCommandInfo> GetSlashCommands()
        {
            return _acp.GetSlashCommands();
        }

        public void ResolvePermission(TaskItem task, string requestKey, string optionId, bool allowAllForTask)
        {
            if (task != null)
            {
                lock (task)
                {
                    if (allowAllForTask) task.AllowAllForTask = true;
                    task.PendingApproval = null;
                    task.CurrentActivity = "Resuming...";
                }
                RaiseUpdated(task);
            }
            _acp.ResolvePermission(requestKey, optionId, allowAllForTask);
        }

        public AgyRunner(Func<AppSettings> getSettings)
        {
            _getSettings = getSettings;
        }

        public void PreWarm()
        {
            AppSettings s = _getSettings != null ? _getSettings() : null;
            string dir = s != null ? s.DefaultWorkDir : StoragePaths.GetDefaultScratchDir();
            string model = s != null && !GeminiApiClient.IsApiModel(s.DefaultModel)
                ? GeminiApiClient.NormalizeModel(s.DefaultModel)
                : GeminiApiClient.AgyModelId;
            string mode = s != null ? s.DefaultMode : "auto";
            _acp.PreWarmAsync(dir, model, mode);
        }

        public static string ResolveAgyPath()
        {
            lock (_pathLock)
            {
                if (!string.IsNullOrEmpty(_cachedAgyPath) && File.Exists(_cachedAgyPath))
                    return _cachedAgyPath;

                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local))
                {
                    string def = Path.Combine(local, "Microsoft", "WinGet", "Packages",
                        "Google.AntigravityCLI_Microsoft.Winget.Source_8wekyb3d8bbwe", "agy.exe");
                    if (File.Exists(def))
                    {
                        _cachedAgyPath = def;
                        return _cachedAgyPath;
                    }

                    try
                    {
                        string pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
                        if (Directory.Exists(pkgs))
                        {
                            string[] dirs = Directory.GetDirectories(pkgs, "Google.AntigravityCLI*");
                            for (int i = 0; i < dirs.Length; i++)
                            {
                                string cand = Path.Combine(dirs[i], "agy.exe");
                                if (File.Exists(cand))
                                {
                                    _cachedAgyPath = cand;
                                    return _cachedAgyPath;
                                }
                            }
                        }
                    }
                    catch { }
                }

                try
                {
                    string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                    string[] parts = pathEnv.Split(';');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string dir = parts[i].Trim();
                        if (string.IsNullOrEmpty(dir)) continue;
                        try
                        {
                            string cand = Path.Combine(dir, "agy.exe");
                            if (File.Exists(cand))
                            {
                                _cachedAgyPath = cand;
                                return _cachedAgyPath;
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                try
                {
                    string outText = RunSimpleCommand("where.exe", "agy", 4000);
                    string[] lines = outText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (File.Exists(line))
                        {
                            _cachedAgyPath = line;
                            return _cachedAgyPath;
                        }
                    }
                }
                catch { }

                return null;
            }
        }

        public static string RunSimpleCommand(string exe, string args, int timeoutMs)
        {
            string err;
            int code;
            return RunSimpleCommand(exe, args, timeoutMs, out err, out code);
        }

        public static string RunSimpleCommand(string exe, string args, int timeoutMs, out string stderrText, out int exitCode)
        {
            stderrText = "";
            exitCode = -1;
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            using (Process p = new Process { StartInfo = psi })
            {
                StringBuilder outSb = new StringBuilder();
                StringBuilder errSb = new StringBuilder();
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (outSb) outSb.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (errSb) errSb.AppendLine(e.Data);
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    stderrText = "Timed out";
                    exitCode = -2;
                    lock (outSb) return outSb.ToString();
                }
                p.WaitForExit();
                exitCode = p.ExitCode;
                lock (errSb) stderrText = errSb.ToString().Trim();
                lock (outSb) return outSb.ToString();
            }
        }

        public static string GetVersion()
        {
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return "Not found";
            string err; int code;
            string o = RunSimpleCommand(agy, "--version", 6000, out err, out code).Trim();
            if (!string.IsNullOrEmpty(o)) return o.Split(new[] { '\r', '\n' })[0].Trim();
            return code == 0 ? "Installed" : "Unknown";
        }

        public static string GetServerStatus()
        {
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return "agy.exe missing";
            string err; int code;
            string o = RunSimpleCommand(agy, "server status", 6000, out err, out code).Trim();
            if (!string.IsNullOrEmpty(o)) return o.Split(new[] { '\r', '\n' })[0].Trim();
            return string.IsNullOrEmpty(err) ? "Unknown" : err.Split(new[] { '\r', '\n' })[0].Trim();
        }

        public static string StartServer()
        {
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return "agy.exe not found";
            string err; int code;
            string o = RunSimpleCommand(agy, "server start", 15000, out err, out code).Trim();
            if (!string.IsNullOrEmpty(o)) return o;
            if (!string.IsNullOrEmpty(err)) return err;
            return code == 0 ? "Shared server started" : ("Exit code " + code);
        }

        public static string RestartServer()
        {
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return "agy.exe not found";
            string err; int code;
            string o = RunSimpleCommand(agy, "server restart", 15000, out err, out code).Trim();
            if (!string.IsNullOrEmpty(o)) return o;
            if (!string.IsNullOrEmpty(err)) return err;
            return code == 0 ? "Shared server restarted" : ("Exit code " + code);
        }

        public static List<ModelInfo> FetchModels()
        {
            return GeminiApiClient.GetAllowedModels();
        }

        public static List<QuotaEntry> FetchUsage()
        {
            List<QuotaEntry> list = new List<QuotaEntry>();
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return list;
            try
            {
                string o = RunSimpleCommand(agy, "usage", 15000);
                string[] lines = o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] cols = lines[i].Split('\t');
                    if (cols.Length < 3) continue;
                    string pctRaw = cols[2].Replace("%", "").Trim();
                    int pct;
                    if (!int.TryParse(pctRaw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out pct)) continue;
                    list.Add(new QuotaEntry
                    {
                        Group = cols[0].Trim(),
                        Window = cols[1].Trim(),
                        PercentRemaining = Math.Max(0, Math.Min(100, pct)),
                        ResetIso = cols.Length >= 4 ? cols[3].Trim() : ""
                    });
                }
            }
            catch (Exception ex)
            {
                Storage.Log("FetchUsage error: " + ex.Message);
            }
            return list;
        }

        public static List<SavedConversation> ListConversations(int limit)
        {
            List<SavedConversation> list = new List<SavedConversation>();
            string agy = ResolveAgyPath();
            if (string.IsNullOrEmpty(agy)) return list;
            try
            {
                // --sort age orders oldest-first before --limit, so fetch all and reverse for newest-first
                string o = RunSimpleCommand(agy, "conversations list --limit 0 --sort age", 15000);
                string[] lines = o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                // Matches: <uuid>  <size>  <YYYY-MM-DD HH:MM>  <status>  <title>
                Regex rx = new Regex(@"^([0-9a-fA-F-]{8,64})\s+([0-9.]+\s*[KMGTP]?B)\s+(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})\s+(\S+)\s+(.*)$");
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = rx.Match(lines[i].Trim());
                    if (!m.Success) continue;
                    list.Add(new SavedConversation
                    {
                        Id = m.Groups[1].Value,
                        SizeText = m.Groups[2].Value,
                        ModifiedText = m.Groups[3].Value,
                        Status = m.Groups[4].Value,
                        Title = m.Groups[5].Value.Trim()
                    });
                }
                list.Reverse();
                if (limit > 0 && list.Count > limit)
                    list.RemoveRange(limit, list.Count - limit);
            }
            catch (Exception ex)
            {
                Storage.Log("ListConversations error: " + ex.Message);
            }
            return list;
        }

        public static bool IsSafeModelId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 80) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        public static bool IsSafeConversationId(string id)
        {
            return !string.IsNullOrEmpty(id) && Regex.IsMatch(id, @"^[a-zA-Z0-9-]{8,64}$");
        }

        public int RunningCount
        {
            get
            {
                lock (_queueLock) return _runningProcs.Count;
            }
        }

        public void Enqueue(TaskItem task, string promptText, bool isFollowUp)
        {
            Enqueue(task, promptText, isFollowUp, null);
        }

        public void Enqueue(TaskItem task, string promptText, bool isFollowUp, List<TaskAttachment> turnAttachments)
        {
            if (_shuttingDown) return;
            lock (_queueLock)
            {
                _cancelledIds.Remove(task.Id);
                task.Status = "queued";
                task.ErrorMessage = "";
                task.PendingApproval = null;
                task.CurrentActivity = "Queued...";
                List<TaskAttachment> atts = turnAttachments != null
                    ? new List<TaskAttachment>(turnAttachments)
                    : (isFollowUp ? new List<TaskAttachment>() : new List<TaskAttachment>(task.Attachments ?? new List<TaskAttachment>()));
                _queue.Enqueue(new PendingJob
                {
                    Task = task,
                    PromptText = promptText,
                    IsFollowUp = isFollowUp,
                    Attachments = atts
                });
            }
            RaiseUpdated(task);
            PumpQueue();
        }

        private void PumpQueue()
        {
            while (true)
            {
                PendingJob next = null;
                AppSettings s = _getSettings();
                int maxP = s != null ? Math.Max(1, Math.Min(6, s.MaxParallel)) : 3;

                lock (_queueLock)
                {
                    if (_shuttingDown || _queue.Count == 0 || _runningProcs.Count >= maxP)
                        break;
                    next = _queue.Dequeue();
                    if (_cancelledIds.Remove(next.Task.Id))
                    {
                        lock (next.Task)
                        {
                            if (next.Task.Status == "queued")
                            {
                                next.Task.Status = "cancelled";
                                next.Task.PendingApproval = null;
                                next.Task.CurrentActivity = "Cancelled";
                                next.Task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                            }
                        }
                        RaiseUpdated(next.Task);
                        continue;
                    }
                    // Reserve slot with null placeholder until Process starts
                    _runningProcs[next.Task.Id] = null;
                }

                if (next != null)
                {
                    PendingJob captured = next;
                    ThreadPool.QueueUserWorkItem(delegate { ExecuteJob(captured); });
                }
            }
        }

        public void CancelTask(string taskId)
        {
            Process toKill = null;
            string acpSid = null;
            System.Net.HttpWebRequest toAbort = null;
            TaskItem queuedTask = null;
            lock (_queueLock)
            {
                _cancelledIds.Add(taskId);
                _runningProcs.TryGetValue(taskId, out toKill);
                _runningAcpSessions.TryGetValue(taskId, out acpSid);
                _runningWebReqs.TryGetValue(taskId, out toAbort);
                if (!_runningProcs.ContainsKey(taskId))
                {
                    foreach (PendingJob j in _queue)
                    {
                        if (j.Task != null && j.Task.Id == taskId) { queuedTask = j.Task; break; }
                    }
                }
            }
            if (queuedTask != null)
            {
                lock (queuedTask)
                {
                    queuedTask.Status = "cancelled";
                    queuedTask.PendingApproval = null;
                    queuedTask.CurrentActivity = "Cancelled";
                    queuedTask.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                }
                RaiseUpdated(queuedTask);
            }
            if (!string.IsNullOrEmpty(acpSid))
                _acp.CancelSession(acpSid);
            if (toAbort != null)
            {
                try { toAbort.Abort(); } catch { }
            }
            if (toKill != null)
                KillProcessTree(toKill);
        }

        public void Shutdown()
        {
            _shuttingDown = true;
            List<Process> procs = new List<Process>();
            List<string> sids = new List<string>();
            List<System.Net.HttpWebRequest> reqs = new List<System.Net.HttpWebRequest>();
            lock (_queueLock)
            {
                _queue.Clear();
                foreach (var kv in _runningProcs)
                {
                    _cancelledIds.Add(kv.Key);
                    if (kv.Value != null) procs.Add(kv.Value);
                }
                foreach (var kv in _runningAcpSessions)
                {
                    _cancelledIds.Add(kv.Key);
                    if (!string.IsNullOrEmpty(kv.Value)) sids.Add(kv.Value);
                }
                foreach (var kv in _runningWebReqs)
                {
                    _cancelledIds.Add(kv.Key);
                    if (kv.Value != null) reqs.Add(kv.Value);
                }
            }
            for (int i = 0; i < sids.Count; i++) _acp.CancelSession(sids[i]);
            for (int i = 0; i < reqs.Count; i++) { try { reqs[i].Abort(); } catch { } }
            _acp.Dispose();
            for (int i = 0; i < procs.Count; i++)
                KillProcessTree(procs[i]);
        }

        private static void KillProcessTree(Process proc)
        {
            try
            {
                if (proc == null || proc.HasExited) return;
                int pid = proc.Id;
                var tk = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + pid)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (tk != null) tk.WaitForExit(3000);
            }
            catch
            {
                try { proc.Kill(); } catch { }
            }
        }

        private void ExecuteJob(PendingJob job)
        {
            TaskItem task = job.Task;
            Stopwatch sw = Stopwatch.StartNew();
            AppSettings s = _getSettings();
            int timeoutSec = s != null ? Math.Max(60, s.TimeoutSeconds) : 600;
            bool ok = false;

            try
            {
                List<TaskAttachment> turnAtts = job.Attachments ?? new List<TaskAttachment>();
                string chosenModel = GeminiApiClient.NormalizeModel(task.Model);
                lock (task)
                {
                    task.Model = chosenModel;
                    task.Status = "running";
                    task.StartedAtUtc = DateTime.UtcNow.ToString("o");
                    task.StreamingText = "";
                    task.CurrentActivity = GeminiApiClient.IsApiModel(chosenModel)
                        ? "Starting Gemini API (Helium Medium)..."
                        : "Starting Antigravity...";
                }
                RaiseUpdated(task);

                if (GeminiApiClient.IsApiModel(chosenModel))
                {
                    ok = ExecuteViaGeminiApi(task, job.PromptText, turnAtts, job.IsFollowUp, timeoutSec, sw, false, "");
                    return;
                }

                string agy = ResolveAgyPath();
                if (string.IsNullOrEmpty(agy))
                {
                    if (GeminiApiClient.HasApiKey())
                    {
                        ok = ExecuteViaGeminiApi(task, job.PromptText, turnAtts, job.IsFollowUp, timeoutSec, sw, true, "agy.exe not found");
                        return;
                    }
                    throw new InvalidOperationException("Local agy.exe not found and GEMINI_API_KEY is not set.");
                }

                // ACP sends the prompt over stdin JSON-RPC, so it has no Windows command-line limit:
                // only the CLI fallback needs to spill very long prompts to a temp file.
                string acpPrompt = BuildEffectivePrompt(task, job.PromptText, turnAtts, job.IsFollowUp, false);

                // Fast path: persistent warm `agy acp` daemon (skips ~1.7s cold start + 0.9s session/new!)
                if ((task.Mode ?? "auto") != "sandbox" && TryExecuteViaAcp(task, acpPrompt, turnAtts, timeoutSec, job.IsFollowUp, sw, out ok))
                {
                    if (ok || !GeminiApiClient.HasApiKey() || IsCancelled(task.Id) || _shuttingDown)
                        return;
                    // Fall back to Gemini API on non-cancelled ACP failure (e.g. quota/error)
                    ok = ExecuteViaGeminiApi(task, job.PromptText, turnAtts, job.IsFollowUp, timeoutSec, sw, true, task.ErrorMessage);
                    return;
                }

                if ((task.Mode ?? "auto") != "sandbox")
                {
                    lock (task) AddStep(task, "Falling back to CLI print mode");
                    Storage.Log("ExecuteJob falling back to CLI print mode for task " + task.Id + " (mode=" + (task.Mode ?? "auto") + ")");
                }

                string builtPrompt = BuildEffectivePrompt(task, job.PromptText, turnAtts, job.IsFollowUp, true);
                string args = BuildArgs(task, builtPrompt, turnAtts, timeoutSec, job.IsFollowUp);

                var psi = new ProcessStartInfo(agy, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true
                };

                if (!string.IsNullOrEmpty(task.WorkDir) && Directory.Exists(task.WorkDir))
                    psi.WorkingDirectory = task.WorkDir;

                StringBuilder errSb = new StringBuilder();
                StringBuilder rawTextFallback = new StringBuilder();
                StringBuilder streamAccum = new StringBuilder();
                string finalResponse = null;
                string resultStatus = "";
                string resultError = "";
                bool sawResult = false;
                bool timedOut = false;

                using (Process proc = new Process { StartInfo = psi })
                {
                    lock (_queueLock)
                    {
                        if (_cancelledIds.Contains(task.Id) || _shuttingDown)
                            throw new OperationCanceledException("Task cancelled.");
                        _runningProcs[task.Id] = proc;
                    }

                    DateTime lastUiPush = DateTime.MinValue;
                    bool pushedFirstDelta = false;
                    bool trailingDirty = false;
                    Timer trailingTimer = null;
                    trailingTimer = new Timer(delegate
                    {
                        bool doPush = false;
                        lock (task)
                        {
                            if (trailingDirty && task.Status == "running")
                            {
                                trailingDirty = false;
                                lastUiPush = DateTime.UtcNow;
                                doPush = true;
                            }
                        }
                        if (doPush) RaiseUpdated(task);
                    }, null, Timeout.Infinite, Timeout.Infinite);
                    string lastMilestoneText = "";
                    DateTime lastMilestoneAt = DateTime.MinValue;

                    proc.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (string.IsNullOrEmpty(e.Data)) return;
                        string line = e.Data.Trim();
                        if (line.Length == 0) return;

                        if (!line.StartsWith("{"))
                        {
                            lock (rawTextFallback) rawTextFallback.AppendLine(line);
                            return;
                        }

                        Dictionary<string, object> evt = JsonUtil.DeserializeDict(line);
                        if (evt == null) return;

                        string evName = JsonUtil.GetStr(evt, "event", "");
                        if (evName == "init")
                        {
                            string cid = JsonUtil.GetStr(evt, "conversation_id", "");
                            Dictionary<string, object> initObj = JsonUtil.GetDict(evt, "init");
                            string modelUsed = initObj != null ? JsonUtil.GetStr(initObj, "model", "") : "";
                            lock (task)
                            {
                                if (IsSafeConversationId(cid)) task.ConversationId = cid;
                                if (!string.IsNullOrEmpty(modelUsed) && string.IsNullOrEmpty(task.Model))
                                    task.Model = modelUsed;
                                task.CurrentActivity = "Thinking...";
                                AddStep(task, "Session initialized" + (string.IsNullOrEmpty(modelUsed) ? "" : " (" + modelUsed + ")"));
                            }
                            RaiseUpdated(task);
                        }
                        else if (evName == "step_update")
                        {
                            Dictionary<string, object> su = JsonUtil.GetDict(evt, "step_update");
                            if (su == null) return;

                            string cid = JsonUtil.GetStr(su, "conversation_id", "");
                            string stepType = JsonUtil.GetStr(su, "step_type", "");
                            string state = JsonUtil.GetStr(su, "state", "");
                            string textDelta = JsonUtil.GetStr(su, "text_delta", "");
                            string activity = DescribeStepUpdate(su, stepType, state);
                            bool shouldPushMilestone = false;
                            bool shouldPushUi = false;

                            lock (task)
                            {
                                if (IsSafeConversationId(cid)) task.ConversationId = cid;

                                if (!string.IsNullOrEmpty(textDelta) && (stepType == "agent_response" || stepType == ""))
                                {
                                    if (!pushedFirstDelta)
                                    {
                                        task.TtftMs = sw.ElapsedMilliseconds;
                                        pushedFirstDelta = true;
                                        shouldPushUi = true;
                                    }
                                    streamAccum.Append(textDelta);
                                    task.StreamingText = streamAccum.ToString();
                                    if (state == "ACTIVE") task.CurrentActivity = "Writing response...";
                                }

                                if (!string.IsNullOrEmpty(activity))
                                {
                                    task.CurrentActivity = activity;
                                    if (activity != "Writing response..." && activity != "Input received")
                                    {
                                        AddStep(task, activity);
                                        if (activity != lastMilestoneText &&
                                            (DateTime.UtcNow - lastMilestoneAt).TotalSeconds >= 2.0)
                                        {
                                            lastMilestoneText = activity;
                                            lastMilestoneAt = DateTime.UtcNow;
                                            shouldPushMilestone = true;
                                        }
                                    }
                                }

                                Dictionary<string, object> usage = JsonUtil.GetDict(su, "usage");
                                if (usage != null) ApplyUsage(task, usage);

                                if ((DateTime.UtcNow - lastUiPush).TotalMilliseconds >= 35 || state == "DONE")
                                {
                                    lastUiPush = DateTime.UtcNow;
                                    trailingDirty = false;
                                    shouldPushUi = true;
                                }
                                else if (!string.IsNullOrEmpty(textDelta) && !trailingDirty)
                                {
                                    trailingDirty = true;
                                    try { trailingTimer.Change(38, Timeout.Infinite); } catch { }
                                }
                            }

                            if (shouldPushUi) RaiseUpdated(task);
                            if (shouldPushMilestone && TaskMilestone != null)
                                TaskMilestone(task, activity);
                        }
                        else if (evName == "result")
                        {
                            sawResult = true;
                            Dictionary<string, object> res = JsonUtil.GetDict(evt, "result");
                            if (res != null)
                            {
                                string cid = JsonUtil.GetStr(res, "conversation_id", "");
                                resultStatus = JsonUtil.GetStr(res, "status", "");
                                resultError = JsonUtil.GetStr(res, "error", "");
                                string resp = JsonUtil.GetStr(res, "response", "");
                                double durSec = JsonUtil.GetDouble(res, "duration_seconds", 0);
                                Dictionary<string, object> usage = JsonUtil.GetDict(res, "usage");
                                lock (task)
                                {
                                    if (IsSafeConversationId(cid)) task.ConversationId = cid;
                                    if (!string.IsNullOrEmpty(resp)) finalResponse = resp.Trim();
                                    if (durSec > 0) task.DurationMs = (long)Math.Round(durSec * 1000.0);
                                    if (usage != null) ApplyUsage(task, usage);
                                }
                            }
                        }
                    };

                    proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (!string.IsNullOrEmpty(e.Data))
                            lock (errSb) errSb.AppendLine(e.Data);
                    };

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    int waitMs = (timeoutSec + 20) * 1000;
                    if (!proc.WaitForExit(waitMs))
                    {
                        timedOut = true;
                        KillProcessTree(proc);
                        proc.WaitForExit(3000);
                    }
                    else
                    {
                        proc.WaitForExit();
                    }

                    trailingDirty = false;
                    if (trailingTimer != null) trailingTimer.Dispose();

                    bool cancelled;
                    lock (_queueLock) cancelled = _cancelledIds.Contains(task.Id);

                    sw.Stop();
                    if (cancelled || _shuttingDown)
                    {
                        lock (task)
                        {
                            task.Status = "cancelled";
                            task.PendingApproval = null;
                            task.CurrentActivity = "Cancelled";
                            task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                            if (task.DurationMs <= 0) task.DurationMs = sw.ElapsedMilliseconds;
                        }
                        ok = false;
                    }
                    else if (timedOut)
                    {
                        if (GeminiApiClient.HasApiKey() && !cancelled && !_shuttingDown)
                        {
                            ok = ExecuteViaGeminiApi(task, job.PromptText, turnAtts, job.IsFollowUp, timeoutSec, sw, true, "Timed out after " + timeoutSec + "s");
                            return;
                        }
                        lock (task)
                        {
                            task.Status = "failed";
                            task.ErrorMessage = "Timed out after " + timeoutSec + "s.";
                            task.CurrentActivity = "Timed out";
                            task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                            task.DurationMs = sw.ElapsedMilliseconds;
                            task.Unread = true;
                        }
                        ok = false;
                    }
                    else if (!string.IsNullOrEmpty(resultError) ||
                             (sawResult && !string.IsNullOrEmpty(resultStatus) && !resultStatus.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase)) ||
                             (proc.ExitCode != 0 && string.IsNullOrEmpty(finalResponse) && streamAccum.Length == 0))
                    {
                        string errMsg = resultError;
                        if (string.IsNullOrEmpty(errMsg))
                        {
                            lock (errSb) errMsg = errSb.ToString().Trim();
                        }
                        if (string.IsNullOrEmpty(errMsg))
                            errMsg = "agy.exe exited with code " + proc.ExitCode;

                        if (GeminiApiClient.HasApiKey() && !cancelled && !_shuttingDown)
                        {
                            ok = ExecuteViaGeminiApi(task, job.PromptText, turnAtts, job.IsFollowUp, timeoutSec, sw, true, errMsg);
                            return;
                        }

                        lock (task)
                        {
                            task.Status = "failed";
                            task.ErrorMessage = JsonUtil.Truncate(errMsg, 600);
                            task.CurrentActivity = "Failed";
                            task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                            if (task.DurationMs <= 0) task.DurationMs = sw.ElapsedMilliseconds;
                            task.Unread = true;
                        }
                        ok = false;
                    }
                    else
                    {
                        string answer = finalResponse;
                        if (string.IsNullOrEmpty(answer)) answer = streamAccum.ToString().Trim();
                        if (string.IsNullOrEmpty(answer))
                        {
                            lock (rawTextFallback) answer = rawTextFallback.ToString().Trim();
                        }
                        if (string.IsNullOrEmpty(answer))
                            answer = "(Completed with no text output.)";

                        lock (task)
                        {
                            task.Status = "done";
                            task.ResponseText = answer;
                            task.StreamingText = "";
                            task.CurrentActivity = "Completed";
                            task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                            if (task.DurationMs <= 0) task.DurationMs = sw.ElapsedMilliseconds;
                            task.Unread = true;
                            task.Turns.Add(new TaskTurn
                            {
                                Role = "assistant",
                                Text = answer,
                                TimestampUtc = DateTime.UtcNow.ToString("o"),
                                DurationMs = task.DurationMs
                            });
                            AddStep(task, "Finished in " + JsonUtil.FormatDuration(task.DurationMs));
                        }
                        ok = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                lock (task)
                {
                    task.Status = "cancelled";
                    task.CurrentActivity = "Cancelled";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                }
                ok = false;
            }
            catch (Exception ex)
            {
                sw.Stop();
                Storage.Log("ExecuteJob error: " + ex.Message);
                lock (task)
                {
                    task.Status = "failed";
                    task.ErrorMessage = ex.Message;
                    task.CurrentActivity = "Error";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                    task.Unread = true;
                }
                ok = false;
            }
            finally
            {
                lock (_queueLock)
                {
                    _runningProcs.Remove(task.Id);
                    _runningAcpSessions.Remove(task.Id);
                    _runningWebReqs.Remove(task.Id);
                    _cancelledIds.Remove(task.Id);
                }
                RaiseUpdated(task);
                if (!_shuttingDown && TaskFinished != null && task.Status != "cancelled")
                    TaskFinished(task, ok);
                PumpQueue();
            }
        }

        private bool IsCancelled(string taskId)
        {
            lock (_queueLock) return _cancelledIds.Contains(taskId);
        }

        private bool ExecuteViaGeminiApi(TaskItem task, string promptText, List<TaskAttachment> turnAtts, bool isFollowUp, int timeoutSec, Stopwatch sw, bool isFallback, string fallbackReason)
        {
            sw.Start();
            lock (task)
            {
                task.Status = "running";
                task.ErrorMessage = "";
                task.StreamingText = "";
                task.TtftMs = 0;
                task.CurrentActivity = isFallback
                    ? "Falling back to Gemini API (Helium Medium)..."
                    : "Calling Gemini API (Helium Medium)...";
                if (isFallback)
                {
                    string reason = string.IsNullOrEmpty(fallbackReason) ? "" : (" (" + JsonUtil.Truncate(fallbackReason, 90) + ")");
                    AddStep(task, "Falling back to Gemini API (Helium Medium)" + reason);
                }
                else
                {
                    AddStep(task, "Using Gemini API Backup (Helium Medium)");
                }
            }
            RaiseUpdated(task);

            StringBuilder streamSb = new StringBuilder();
            bool gotFirst = false;
            DateTime lastUiPush = DateTime.MinValue;
            bool trailingDirty = false;
            Timer trailingTimer = null;
            trailingTimer = new Timer(delegate
            {
                bool doPush = false;
                lock (task)
                {
                    if (trailingDirty && task.Status == "running")
                    {
                        trailingDirty = false;
                        lastUiPush = DateTime.UtcNow;
                        doPush = true;
                    }
                }
                if (doPush) RaiseUpdated(task);
            }, null, Timeout.Infinite, Timeout.Infinite);

            GeminiApiResult res = GeminiApiClient.StreamGenerate(
                task,
                promptText,
                turnAtts,
                isFollowUp,
                timeoutSec,
                delegate(System.Net.HttpWebRequest req)
                {
                    lock (_queueLock)
                    {
                        if (req != null) _runningWebReqs[task.Id] = req;
                        else _runningWebReqs.Remove(task.Id);
                    }
                },
                delegate { return _shuttingDown || IsCancelled(task.Id); },
                delegate(string delta)
                {
                    bool pushNow = false;
                    lock (task)
                    {
                        if (!gotFirst)
                        {
                            gotFirst = true;
                            task.TtftMs = sw.ElapsedMilliseconds;
                            pushNow = true;
                        }
                        streamSb.Append(delta);
                        task.StreamingText = streamSb.ToString();
                        task.CurrentActivity = "Writing response (API)...";
                        if (!pushNow && (DateTime.UtcNow - lastUiPush).TotalMilliseconds >= 30)
                            pushNow = true;
                        if (pushNow)
                        {
                            lastUiPush = DateTime.UtcNow;
                            trailingDirty = false;
                        }
                        else if (!trailingDirty)
                        {
                            trailingDirty = true;
                            try { trailingTimer.Change(36, Timeout.Infinite); } catch { }
                        }
                    }
                    if (pushNow) RaiseUpdated(task);
                });

            trailingDirty = false;
            if (trailingTimer != null) trailingTimer.Dispose();
            sw.Stop();
            if (res.Cancelled || _shuttingDown || IsCancelled(task.Id))
            {
                lock (task)
                {
                    task.Status = "cancelled";
                    task.CurrentActivity = "Cancelled";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                }
                return false;
            }
            if (!res.Ok)
            {
                lock (task)
                {
                    task.Status = "failed";
                    task.ErrorMessage = JsonUtil.Truncate(res.Error, 600);
                    task.CurrentActivity = "API Failed";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                    task.Unread = true;
                }
                return false;
            }

            lock (task)
            {
                if (res.InputTokens > task.InputTokens) task.InputTokens = res.InputTokens;
                if (res.OutputTokens > task.OutputTokens) task.OutputTokens = res.OutputTokens;
                if (res.ThinkingTokens > task.ThinkingTokens) task.ThinkingTokens = res.ThinkingTokens;
                if (res.TotalTokens > task.TotalTokens) task.TotalTokens = res.TotalTokens;
                task.Status = "done";
                task.ResponseText = res.Text;
                task.StreamingText = "";
                task.CurrentActivity = isFallback ? "Completed (API Backup)" : "Completed (API)";
                task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                task.DurationMs = sw.ElapsedMilliseconds;
                task.Unread = true;
                task.Turns.Add(new TaskTurn
                {
                    Role = "assistant",
                    Text = res.Text,
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    DurationMs = task.DurationMs
                });
                string ttftNote = task.TtftMs > 0 ? (" (1st token " + JsonUtil.FormatDuration(task.TtftMs) + ")") : "";
                AddStep(task, "Finished via Gemini API (Helium Medium) in " + JsonUtil.FormatDuration(task.DurationMs) + ttftNote);
            }
            return true;
        }

        private bool TryExecuteViaAcp(TaskItem task, string promptText, List<TaskAttachment> turnAttachments, int timeoutSec, bool isFollowUp, Stopwatch sw, out bool ok)
        {
            ok = false;
            string existing = isFollowUp ? task.ConversationId : "";
            string sid = _acp.AcquireSession(existing, task.WorkDir, task.Model, task.Mode, turnAttachments);
            if (string.IsNullOrEmpty(sid))
                return false;

            lock (_queueLock)
            {
                if (_cancelledIds.Contains(task.Id) || _shuttingDown)
                {
                    lock (task)
                    {
                        task.Status = "cancelled";
                        task.CurrentActivity = "Cancelled";
                        task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    }
                    return true;
                }
                _runningAcpSessions[task.Id] = sid;
            }

            lock (task)
            {
                task.ConversationId = sid;
                task.CurrentActivity = "Thinking...";
                task.TtftMs = 0;
                task.PendingApproval = null;
                AddStep(task, isFollowUp ? "Resumed warm ACP session" : "Fast warm ACP session ready");
            }
            RaiseUpdated(task);

            StringBuilder streamSb = new StringBuilder();
            bool gotFirstToken = false;
            DateTime lastUiPush = DateTime.MinValue;
            bool trailingDirty = false;
            Timer trailingTimer = null;
            trailingTimer = new Timer(delegate
            {
                bool doPush = false;
                lock (task)
                {
                    if (trailingDirty && task.Status == "running")
                    {
                        trailingDirty = false;
                        lastUiPush = DateTime.UtcNow;
                        doPush = true;
                    }
                }
                if (doPush) RaiseUpdated(task);
            }, null, Timeout.Infinite, Timeout.Infinite);
            string lastMilestone = "";
            DateTime lastMilestoneAt = DateTime.MinValue;

            AcpTurnCallbacks cb = new AcpTurnCallbacks
            {
                TaskId = task.Id,
                Mode = task.Mode,
                IsAllowAllForTask = delegate { lock (task) return task.AllowAllForTask; },
                OnTextChunk = delegate(string chunk)
                {
                    bool pushNow = false;
                    lock (task)
                    {
                        if (!gotFirstToken)
                        {
                            gotFirstToken = true;
                            task.TtftMs = sw.ElapsedMilliseconds;
                            pushNow = true;
                        }
                        streamSb.Append(chunk);
                        task.StreamingText = streamSb.ToString();
                        task.CurrentActivity = "Writing response...";
                        if (!pushNow && (DateTime.UtcNow - lastUiPush).TotalMilliseconds >= 30)
                        {
                            pushNow = true;
                        }
                        if (pushNow)
                        {
                            lastUiPush = DateTime.UtcNow;
                            trailingDirty = false;
                        }
                        else if (!trailingDirty)
                        {
                            trailingDirty = true;
                            try { trailingTimer.Change(36, Timeout.Infinite); } catch { }
                        }
                    }
                    if (pushNow) RaiseUpdated(task);
                },
                OnThoughtChunk = delegate
                {
                    bool push = false;
                    lock (task)
                    {
                        if (!gotFirstToken && task.CurrentActivity != "Thinking...")
                        {
                            task.CurrentActivity = "Thinking...";
                            push = true;
                        }
                    }
                    if (push) RaiseUpdated(task);
                },
                OnToolActivity = delegate(string activity)
                {
                    bool pushMilestone = false;
                    lock (task)
                    {
                        task.CurrentActivity = activity;
                        AddStep(task, activity);
                        if (activity != lastMilestone && (DateTime.UtcNow - lastMilestoneAt).TotalSeconds >= 2.0)
                        {
                            lastMilestone = activity;
                            lastMilestoneAt = DateTime.UtcNow;
                            pushMilestone = true;
                        }
                    }
                    RaiseUpdated(task);
                    if (pushMilestone && TaskMilestone != null) TaskMilestone(task, activity);
                },
                OnLogStep = delegate(string stepText)
                {
                    lock (task) AddStep(task, stepText);
                    RaiseUpdated(task);
                },
                OnPermissionRequested = delegate(PendingPermission perm)
                {
                    lock (task)
                    {
                        task.PendingApproval = perm;
                        task.CurrentActivity = "Approval needed: " + JsonUtil.Truncate(perm.Title, 44);
                    }
                    RaiseUpdated(task);
                    if (TaskPermissionRequested != null) TaskPermissionRequested(task, perm);
                },
                OnPermissionCleared = delegate
                {
                    lock (task) task.PendingApproval = null;
                    RaiseUpdated(task);
                },
                OnUsage = delegate(Dictionary<string, object> usage)
                {
                    lock (task) ApplyAcpUsage(task, usage);
                }
            };

            AcpTurnResult res = _acp.RunPrompt(sid, promptText, turnAttachments, timeoutSec, cb);
            trailingDirty = false;
            if (trailingTimer != null) trailingTimer.Dispose();
            sw.Stop();

            bool cancelled;
            lock (_queueLock) cancelled = _cancelledIds.Contains(task.Id);

            if (cancelled || res.Cancelled || _shuttingDown)
            {
                lock (task)
                {
                    task.Status = "cancelled";
                    task.PendingApproval = null;
                    task.CurrentActivity = "Cancelled";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                }
                ok = false;
                return true;
            }

            if (!res.Ok)
            {
                // If ACP dropped unexpectedly before emitting any text, fall back transparently to CLI!
                if (streamSb.Length == 0 && res.Error != null &&
                    (res.Error.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     res.Error.IndexOf("unavailable", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    lock (_queueLock) _runningAcpSessions.Remove(task.Id);
                    sw.Start();
                    return false;
                }

                lock (task)
                {
                    task.Status = "failed";
                    task.ErrorMessage = JsonUtil.Truncate(res.Error, 600);
                    task.CurrentActivity = "Failed";
                    task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                    task.DurationMs = sw.ElapsedMilliseconds;
                    task.Unread = true;
                }
                ok = false;
                return true;
            }

            string answer = !string.IsNullOrEmpty(res.ResponseText) ? res.ResponseText : "(Completed with no text output.)";
            lock (task)
            {
                if (res.Usage != null) ApplyAcpUsage(task, res.Usage);
                task.Status = "done";
                task.ResponseText = answer;
                task.StreamingText = "";
                task.CurrentActivity = "Completed";
                task.FinishedAtUtc = DateTime.UtcNow.ToString("o");
                task.DurationMs = sw.ElapsedMilliseconds;
                task.Unread = true;
                task.Turns.Add(new TaskTurn
                {
                    Role = "assistant",
                    Text = answer,
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    DurationMs = task.DurationMs
                });
                string ttftNote = task.TtftMs > 0 ? (" (1st token " + JsonUtil.FormatDuration(task.TtftMs) + ")") : "";
                AddStep(task, "Finished in " + JsonUtil.FormatDuration(task.DurationMs) + ttftNote);
            }
            ok = true;
            return true;
        }

        private static void ApplyAcpUsage(TaskItem task, Dictionary<string, object> usage)
        {
            int inp = JsonUtil.GetInt(usage, "inputTokens", 0);
            int outp = JsonUtil.GetInt(usage, "outputTokens", 0);
            int think = JsonUtil.GetInt(usage, "thoughtTokens", 0);
            int tot = JsonUtil.GetInt(usage, "totalTokens", 0);
            if (inp > task.InputTokens) task.InputTokens = inp;
            if (outp > task.OutputTokens) task.OutputTokens = outp;
            if (think > task.ThinkingTokens) task.ThinkingTokens = think;
            if (tot > task.TotalTokens) task.TotalTokens = tot;
        }

        private static string BuildEffectivePrompt(TaskItem task, string userPrompt, List<TaskAttachment> turnAttachments, bool isFollowUp, bool forCommandLine)
        {
            StringBuilder sb = new StringBuilder();
            string cleanPrompt = (userPrompt ?? "").Trim();
            if (string.IsNullOrEmpty(cleanPrompt)) cleanPrompt = "Please review the attached file(s).";

            // If continuing a session that has no ACP conversation ID yet (e.g. started on API Backup),
            // carry over recent turns so the mini-chat keeps context seamlessly.
            if (isFollowUp && task != null && string.IsNullOrEmpty(task.ConversationId) && task.Turns != null && task.Turns.Count > 1)
            {
                int end = task.Turns.Count;
                if (end > 0 && string.Equals(task.Turns[end - 1].Role, "user", StringComparison.OrdinalIgnoreCase))
                    end--;
                int start = Math.Max(0, end - 8);
                if (start < end)
                {
                    sb.AppendLine("Previous conversation context:");
                    for (int i = start; i < end; i++)
                    {
                        TaskTurn t = task.Turns[i];
                        if (t == null || string.IsNullOrEmpty(t.Text)) continue;
                        string role = string.Equals(t.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "Assistant" : "User";
                        sb.AppendLine(role + ": " + t.Text.Trim());
                    }
                    sb.AppendLine();
                    sb.AppendLine("Follow-up message:");
                }
            }

            sb.Append(cleanPrompt);

            if (turnAttachments != null && turnAttachments.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("Attached files (images/audio are also attached inline in ACP when supported; use read_file on these paths if needed):");
                for (int i = 0; i < turnAttachments.Count; i++)
                {
                    TaskAttachment a = turnAttachments[i];
                    if (a != null && !string.IsNullOrEmpty(a.Path) && File.Exists(a.Path))
                        sb.AppendLine("- " + a.Name + ": " + a.Path);
                }
            }

            string full = sb.ToString();
            if (forCommandLine && full.Length > 20000)
            {
                string promptFile = Path.Combine(StoragePaths.GetAttachmentsDir(),
                    "prompt-" + task.Id + "-" + DateTime.UtcNow.Ticks.ToString("x") + ".txt");
                File.WriteAllText(promptFile, full, new UTF8Encoding(false));
                return "Read and fulfill the full task instructions stored in: " + promptFile;
            }
            return full;
        }

        private static string BuildArgs(TaskItem task, string prompt, List<TaskAttachment> turnAttachments, int timeoutSec, bool isFollowUp)
        {
            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrEmpty(task.Model) && IsSafeModelId(task.Model))
                AppendArg(sb, "--model", task.Model);

            string mode = task.Mode ?? "auto";
            if (mode == "sandbox")
            {
                sb.Append(QuoteArg("--sandbox")).Append(' ');
                AppendArg(sb, "--mode", "auto");
            }
            else if (mode == "accept-edits" || mode == "plan" || mode == "auto")
            {
                AppendArg(sb, "--mode", mode);
            }

            AppendArg(sb, "--output-format", "stream-json");
            // Headless print mode: never interpret a prompt starting with "/" as an interactive slash command
            sb.Append("--disable-slash-commands ");
            AppendArg(sb, "--print-timeout", timeoutSec + "s");

            HashSet<string> addedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> tryAddDir = delegate(string d)
            {
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && addedDirs.Add(d.TrimEnd('\\', '/')))
                    AppendArg(sb, "--add-dir", d);
            };
            tryAddDir(task.WorkDir);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            tryAddDir(Path.Combine(home, ".gemini", "antigravity", "scratch"));
            tryAddDir(Path.Combine(home, ".gemini", "antigravity", "brain"));
            tryAddDir(Path.Combine(home, "Downloads"));
            tryAddDir(StoragePaths.GetAttachmentsDir());

            if (turnAttachments != null)
            {
                for (int i = 0; i < turnAttachments.Count; i++)
                {
                    string p = turnAttachments[i] != null ? turnAttachments[i].Path : "";
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                        tryAddDir(Path.GetDirectoryName(p));
                }
            }

            if (IsSafeConversationId(task.ConversationId))
                AppendArg(sb, "--conversation", task.ConversationId);

            // Keep -p <prompt> LAST
            AppendArg(sb, "-p", prompt);
            return sb.ToString();
        }

        private static void AppendArg(StringBuilder sb, string flag, string value)
        {
            sb.Append(QuoteArg(flag)).Append(' ').Append(QuoteArg(value)).Append(' ');
        }

        public static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\r', '\v', '"' }) == -1)
                return arg;

            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int i = 0;
            while (i < arg.Length)
            {
                int bs = 0;
                while (i < arg.Length && arg[i] == '\\') { bs++; i++; }
                if (i == arg.Length) { sb.Append('\\', bs * 2); break; }
                if (arg[i] == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', bs); sb.Append(arg[i]); }
                i++;
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string DescribeStepUpdate(Dictionary<string, object> su, string stepType, string state)
        {
            if (stepType == "user_input") return "Input received";
            if (stepType == "agent_response") return state == "ACTIVE" ? "Writing response..." : "";
            if (stepType == "thinking" || stepType == "reasoning") return "Thinking...";

            string toolName = JsonUtil.GetStr(su, "tool_name", "");
            if (string.IsNullOrEmpty(toolName)) toolName = JsonUtil.GetStr(su, "tool", "");
            if (string.IsNullOrEmpty(toolName)) toolName = JsonUtil.GetStr(su, "name", "");
            string summary = JsonUtil.GetStr(su, "summary", "");
            if (string.IsNullOrEmpty(summary)) summary = JsonUtil.GetStr(su, "description", "");
            if (string.IsNullOrEmpty(summary)) summary = JsonUtil.GetStr(su, "title", "");
            if (string.IsNullOrEmpty(summary))
            {
                string query = JsonUtil.GetStr(su, "query", "");
                if (!string.IsNullOrEmpty(query)) summary = "\"" + JsonUtil.Truncate(query, 44) + "\"";
            }
            if (string.IsNullOrEmpty(summary))
            {
                string cmd = JsonUtil.GetStr(su, "command", "");
                if (!string.IsNullOrEmpty(cmd)) summary = JsonUtil.Truncate(cmd, 44);
            }
            if (string.IsNullOrEmpty(summary))
            {
                string path = JsonUtil.GetStr(su, "file_path", "");
                if (string.IsNullOrEmpty(path)) path = JsonUtil.GetStr(su, "path", "");
                if (!string.IsNullOrEmpty(path)) summary = Path.GetFileName(path);
            }

            if (!string.IsNullOrEmpty(toolName))
            {
                string verb = FriendlyToolVerb(toolName);
                if (!string.IsNullOrEmpty(summary)) return verb + ": " + JsonUtil.Truncate(summary, 52);
                return verb + "...";
            }
            if (!string.IsNullOrEmpty(summary))
                return JsonUtil.Truncate(summary, 60);
            if (!string.IsNullOrEmpty(stepType) && stepType != "agent_response")
                return stepType.Replace('_', ' ') + (state == "DONE" ? " done" : "...");
            return "";
        }

        public static string FriendlyToolVerb(string toolName)
        {
            string t = (toolName ?? "").ToLowerInvariant();
            if (t.Contains("search_web") || t.Contains("web_search")) return "Searching web";
            if (t.Contains("read_url") || t.Contains("open_browser") || t.Contains("browser")) return "Browsing";
            if (t.Contains("read_file") || t.Contains("view_file")) return "Reading";
            if (t.Contains("write_file") || t.Contains("write_to_file")) return "Writing";
            if (t.Contains("edit_file") || t.Contains("replace_file")) return "Editing";
            if (t.Contains("run_command") || t.Contains("command")) return "Running";
            if (t.Contains("grep") || t.Contains("find_by_name") || t.Contains("list_dir")) return "Scanning files";
            if (t.Contains("subagent")) return "Delegating";
            if (t.Contains("mcp_")) return "Using tool";
            if (t.Contains("ask_question")) return "Asking";
            if (t.Contains("workflow")) return "Running workflow";
            if (t.Contains("image")) return "Generating image";
            return toolName.Replace('_', ' ');
        }

        private static void AddStep(TaskItem task, string step)
        {
            if (string.IsNullOrWhiteSpace(step)) return;
            if (task.Steps.Count > 0 && task.Steps[task.Steps.Count - 1] == step) return;
            task.Steps.Add(step);
            if (task.Steps.Count > 40) task.Steps.RemoveAt(0);
        }

        private static void ApplyUsage(TaskItem task, Dictionary<string, object> usage)
        {
            int inp = JsonUtil.GetInt(usage, "input_tokens", 0);
            int outp = JsonUtil.GetInt(usage, "output_tokens", 0);
            int think = JsonUtil.GetInt(usage, "thinking_tokens", 0);
            int tot = JsonUtil.GetInt(usage, "total_tokens", 0);
            if (inp > task.InputTokens) task.InputTokens = inp;
            if (outp > task.OutputTokens) task.OutputTokens = outp;
            if (think > task.ThinkingTokens) task.ThinkingTokens = think;
            if (tot > task.TotalTokens) task.TotalTokens = tot;
        }

        private void RaiseUpdated(TaskItem task)
        {
            if (TaskUpdated != null) TaskUpdated(task);
        }
    }
}
