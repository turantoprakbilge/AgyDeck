using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AgyDeck
{
    public class AcpTurnCallbacks
    {
        public string TaskId { get; set; }
        public string Mode { get; set; }
        public Func<bool> IsAllowAllForTask { get; set; }
        public Action<string> OnTextChunk { get; set; }
        public Action OnThoughtChunk { get; set; }
        public Action<string> OnToolActivity { get; set; }
        public Action<string> OnLogStep { get; set; }
        public Action<PendingPermission> OnPermissionRequested { get; set; }
        public Action OnPermissionCleared { get; set; }
        public Action<Dictionary<string, object>> OnUsage { get; set; }
    }

    public class AcpTurnResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public string StopReason { get; set; }
        public string Error { get; set; }
        public string ResponseText { get; set; }
        public Dictionary<string, object> Usage { get; set; }
    }

    public class AcpClient : IDisposable
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private const string AgyDeckSystemPromptAppend =
            "You are running inside AgyDeck, the user's floating Windows desktop companion app (non-terminal GUI drawer; Markdown, tables, code blocks, clickable http(s) and file:/// links, and multi-turn follow-up replies with attachments are all supported).\n" +
            "- Available capabilities match the Antigravity ecosystem: MCP servers (windows-mcp, chrome-devtools, playwright-brave-ext, playwright-brave, playwright-chrome, gemini-api_gemini-api-docs, levels-fyi_levels-fyi, google-home-developer_HomeDevelopers, local-ai, parachuting), plugin CLIs (gmail, gdrive), installed skills, and subagents (self, research, image-generator, firestore-rules-author).\n" +
            "- The built-in desktop `browser` webview subagent is not present in ACP sessions. For live web/browser tasks, use `playwright-brave-ext` (primary for the user's logged-in Brave session) or `chrome-devtools` MCP (`upload_file` for file uploads, `--autoConnect` on the same Brave) directly instead of saying you cannot browse.\n" +
            "- Speed policy: Playwright MCP runs with `--snapshot-mode none --codegen none --timeout-settle 100 --no-webmcp`; call `browser_snapshot` (or compact `C:\\Users\\turan\\AppData\\Local\\AgentIntegrations\\fast-browser.mjs`) explicitly only when inspecting state, batch form scan/fill in 1 call via `browser_run_code_unsafe` / `evaluate_script` (never 1-field-per-turn loops), and prefer `windows-mcp` `Screenshot` over `Snapshot` when no UI tree is needed.\n" +
            "- For Windows host/OS/desktop/registry/process/theme/wallpaper/service actions (e.g., HKCU registry, Lively Wallpaper, launching desktop apps), pass `BypassSandbox: true` on `run_command` right away when available instead of failing inside the terminal sandbox first.\n" +
            "- Command runners may clean up child processes when a command finishes. To start a persistent GUI app (such as Lively.exe or explorer/theme files), launch it detached (e.g., via `Invoke-CimMethod Win32_Process Create` or `cmd /c start`), wait briefly, and ALWAYS verify the actual OS state (registry value, running process, or exit/stderr output) before reporting success.\n" +
            "- PowerShell cmdlets like `Set-ItemProperty` can throw non-terminating SecurityException while exiting with code 0; always inspect stderr/errors or verify the updated value.\n" +
            "- If you need clarification or a user choice, present concise options clearly in your reply so the user can answer in the follow-up box.";

        private readonly object _procLock = new object();
        private readonly object _initLock = new object();
        private readonly object _writeLock = new object();
        private readonly object _spareLock = new object();
        private readonly object _permLock = new object();
        private readonly object _cmdLock = new object();

        private readonly ConcurrentDictionary<int, RpcWaiter> _pending = new ConcurrentDictionary<int, RpcWaiter>();
        private readonly ConcurrentDictionary<string, AcpTurnCallbacks> _activeTurns = new ConcurrentDictionary<string, AcpTurnCallbacks>();
        private readonly ConcurrentDictionary<string, SessionMeta> _sessions = new ConcurrentDictionary<string, SessionMeta>();
        private readonly Dictionary<string, PermissionWaiter> _pendingPerms = new Dictionary<string, PermissionWaiter>();
        private readonly ConcurrentDictionary<string, string> _toolNamesByCallId = new ConcurrentDictionary<string, string>();
        private readonly ConcurrentDictionary<string, bool> _toolBypassByCallId = new ConcurrentDictionary<string, bool>();

        private List<SlashCommandInfo> _slashCommands = new List<SlashCommandInfo>();
        private Process _proc;
        private Thread _readerThread;
        private int _nextId = 1;
        private volatile bool _initialized = false;
        private volatile bool _disposed = false;
        private volatile bool _warmingSpare = false;
        private DateTime _startedUtc = DateTime.MinValue;

        // Pre-warmed spare session so brand-new tasks start with ZERO session/new latency!
        private string _spareSessionId = null;
        private string _spareWorkDir = null;
        private string _spareModel = null;
        private string _spareMode = null;

        public event Action<List<SlashCommandInfo>> SlashCommandsUpdated;

        private class RpcWaiter
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public Dictionary<string, object> Response;
        }

        private class PermissionWaiter
        {
            public string SessionId;
            public string TaskId;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public string ChosenOptionId;
            public bool AllowAllForTask;
            public bool Cancelled;
        }

        private class SessionMeta
        {
            public string WorkDir;
            public string Model;
            public string Mode;
            public string AddDirsKey;
        }

        public bool IsAlive
        {
            get
            {
                lock (_procLock)
                {
                    return _initialized && _proc != null && !_proc.HasExited;
                }
            }
        }

        public string StatusSummary
        {
            get
            {
                lock (_procLock)
                {
                    if (!_initialized || _proc == null || _proc.HasExited) return "cold";
                }
                lock (_spareLock)
                {
                    string spare = !string.IsNullOrEmpty(_spareSessionId) ? "spare ready" : (_warmingSpare ? "warming spare" : "no spare");
                    int active = _activeTurns.Count;
                    return active > 0 ? ("warm (" + active + " active, " + spare + ")") : ("warm (" + spare + ")");
                }
            }
        }

        public List<SlashCommandInfo> GetSlashCommands()
        {
            lock (_cmdLock) return new List<SlashCommandInfo>(_slashCommands);
        }

        public void PreWarmAsync(string workDir, string model, string mode)
        {
            if (_disposed) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (!EnsureStarted()) return;
                    EnsureSpareSession(workDir, model, mode);
                }
                catch (Exception ex)
                {
                    Storage.Log("AcpClient PreWarm error: " + ex.Message);
                }
            });
        }

        public bool EnsureStarted()
        {
            if (_disposed) return false;
            lock (_initLock)
            {
                lock (_procLock)
                {
                    if (_initialized && _proc != null && !_proc.HasExited) return true;
                    StopInternalNoLock();

                    string agy = AgyRunner.ResolveAgyPath();
                    if (string.IsNullOrEmpty(agy)) return false;

                    // Prevent .NET 4.8 Process.StandardInput from emitting a UTF-8 BOM (\ufeff) preamble!
                    try { Console.InputEncoding = Utf8NoBom; } catch { }

                    string geminiDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");
                    string acpArgs = Directory.Exists(geminiDir)
                        ? ("acp --gemini-dir " + AgyRunner.QuoteArg(geminiDir))
                        : "acp";

                    try
                    {
                        var psi = new ProcessStartInfo(agy, acpArgs)
                        {
                            UseShellExecute = false,
                            RedirectStandardInput = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = Utf8NoBom,
                            StandardErrorEncoding = Utf8NoBom,
                            CreateNoWindow = true
                        };
                        Process p = new Process { StartInfo = psi };
                        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                        {
                            if (!string.IsNullOrEmpty(e.Data))
                                Storage.Log("acp stderr: " + JsonUtil.Truncate(e.Data, 240));
                        };
                        p.Start();
                        p.BeginErrorReadLine();
                        _proc = p;
                        _initialized = false;
                        _startedUtc = DateTime.UtcNow;

                        _readerThread = new Thread(new ThreadStart(delegate { ReaderLoop(p); }))
                        {
                            IsBackground = true,
                            Name = "AgyDeck-AcpReader"
                        };
                        _readerThread.Start();
                        Storage.Log("AcpClient started PID " + p.Id + " (" + acpArgs + ")");
                    }
                    catch (Exception ex)
                    {
                        Storage.Log("AcpClient start error: " + ex.Message);
                        return false;
                    }
                }

                var initParams = new Dictionary<string, object>
                {
                    { "protocolVersion", 1 },
                    { "clientCapabilities", new Dictionary<string, object>() }
                };
                var resp = SendRpc("initialize", initParams, 15000);
                if (resp == null || JsonUtil.GetDict(resp, "error") != null)
                {
                    Storage.Log("AcpClient initialize failed: " + (resp == null ? "null" : JsonUtil.Truncate(JsonUtil.Serialize(resp), 240)));
                    lock (_procLock) StopInternalNoLock();
                    return false;
                }

                lock (_procLock)
                {
                    if (_proc != null && !_proc.HasExited)
                        _initialized = true;
                }
                return _initialized;
            }
        }

        private void EnsureSpareSession(string workDir, string model, string mode)
        {
            if (_disposed || !IsAlive) return;
            string cleanDir = NormalizeWorkDir(workDir);
            string cleanMode = NormalizeMode(mode);
            string cleanModel = model ?? "";
            List<string> addDirs = BuildAdditionalDirs(cleanDir, null);
            string addDirsKey = string.Join("|", addDirs.ToArray());

            lock (_spareLock)
            {
                if (_warmingSpare) return;
                if (!string.IsNullOrEmpty(_spareSessionId) &&
                    string.Equals(_spareWorkDir, cleanDir, StringComparison.OrdinalIgnoreCase))
                    return;
                _warmingSpare = true;
            }

            try
            {
                string sid = CreateNewSession(cleanDir, addDirs);
                if (string.IsNullOrEmpty(sid)) return;

                if (!string.IsNullOrEmpty(cleanMode)) SetMode(sid, cleanMode);
                if (!string.IsNullOrEmpty(cleanModel)) SetModel(sid, cleanModel);

                _sessions[sid] = new SessionMeta { WorkDir = cleanDir, Model = cleanModel, Mode = cleanMode, AddDirsKey = addDirsKey };

                string replacedSpare = null;
                lock (_spareLock)
                {
                    if (_disposed)
                    {
                        CloseSessionQuiet(sid);
                        return;
                    }
                    // Replacing a spare warmed for another working folder: release the old idle session
                    if (!string.IsNullOrEmpty(_spareSessionId) && _spareSessionId != sid)
                        replacedSpare = _spareSessionId;
                    _spareSessionId = sid;
                    _spareWorkDir = cleanDir;
                    _spareModel = cleanModel;
                    _spareMode = cleanMode;
                }
                Storage.Log("AcpClient pre-warmed spare session " + sid + " (mode=" + cleanMode + ", model=" + cleanModel + ")");
                if (!string.IsNullOrEmpty(replacedSpare))
                {
                    SessionMeta ignoredMeta;
                    _sessions.TryRemove(replacedSpare, out ignoredMeta);
                    CloseSessionQuiet(replacedSpare);
                }
            }
            finally
            {
                lock (_spareLock) _warmingSpare = false;
            }
        }

        public string AcquireSession(string existingConvId, string workDir, string model, string mode, List<TaskAttachment> attachments)
        {
            if (!EnsureStarted()) return null;

            string cleanDir = NormalizeWorkDir(workDir);
            string cleanMode = NormalizeMode(mode);
            string cleanModel = model ?? "";
            List<string> addDirs = BuildAdditionalDirs(cleanDir, attachments);
            string addDirsKey = string.Join("|", addDirs.ToArray());
            string sid = null;

            if (!string.IsNullOrEmpty(existingConvId) && AgyRunner.IsSafeConversationId(existingConvId))
            {
                SessionMeta existingMeta;
                if (_sessions.TryGetValue(existingConvId, out existingMeta))
                {
                    sid = existingConvId;
                    // If new attachment folders weren't granted yet on this session, reload with updated additionalDirectories
                    if (!string.Equals(existingMeta.AddDirsKey, addDirsKey, StringComparison.OrdinalIgnoreCase) && attachments != null && attachments.Count > 0)
                    {
                        if (LoadSession(existingConvId, cleanDir, addDirs))
                            existingMeta.AddDirsKey = addDirsKey;
                    }
                }
                else
                {
                    if (LoadSession(existingConvId, cleanDir, addDirs))
                    {
                        sid = existingConvId;
                        _sessions[sid] = new SessionMeta { WorkDir = cleanDir, Model = "", Mode = "", AddDirsKey = addDirsKey };
                    }
                    else
                    {
                        Storage.Log("AcpClient session/load failed for " + existingConvId + ", will fallback to CLI.");
                        return null;
                    }
                }
            }
            else
            {
                // Grab pre-warmed spare session in 0ms if cwd matches and no extra external attachment dirs are missing!
                lock (_spareLock)
                {
                    if (!string.IsNullOrEmpty(_spareSessionId) &&
                        string.Equals(_spareWorkDir, cleanDir, StringComparison.OrdinalIgnoreCase))
                    {
                        SessionMeta sm;
                        if (_sessions.TryGetValue(_spareSessionId, out sm) &&
                            string.Equals(sm.AddDirsKey, addDirsKey, StringComparison.OrdinalIgnoreCase))
                        {
                            sid = _spareSessionId;
                            _spareSessionId = null;
                            _spareWorkDir = null;
                            _spareModel = null;
                            _spareMode = null;
                        }
                    }
                }
                if (string.IsNullOrEmpty(sid))
                {
                    sid = CreateNewSession(cleanDir, addDirs);
                    if (string.IsNullOrEmpty(sid)) return null;
                    _sessions[sid] = new SessionMeta { WorkDir = cleanDir, Model = "", Mode = "", AddDirsKey = addDirsKey };
                }
                // Immediately warm the NEXT spare session asynchronously!
                PreWarmAsync(cleanDir, cleanModel, cleanMode);
            }

            SessionMeta meta;
            if (!_sessions.TryGetValue(sid, out meta))
            {
                meta = new SessionMeta { WorkDir = cleanDir, Model = "", Mode = "", AddDirsKey = addDirsKey };
                _sessions[sid] = meta;
            }
            if (!string.IsNullOrEmpty(cleanMode) && meta.Mode != cleanMode)
            {
                if (SetMode(sid, cleanMode)) meta.Mode = cleanMode;
            }
            if (!string.IsNullOrEmpty(cleanModel) && meta.Model != cleanModel)
            {
                if (SetModel(sid, cleanModel)) meta.Model = cleanModel;
            }
            return sid;
        }

        public AcpTurnResult RunPrompt(string sessionId, string promptText, List<TaskAttachment> attachments, int timeoutSec, AcpTurnCallbacks callbacks)
        {
            AcpTurnResult outRes = new AcpTurnResult { Ok = false, ResponseText = "", StopReason = "", Error = "" };
            if (string.IsNullOrEmpty(sessionId) || !IsAlive)
            {
                outRes.Error = "ACP daemon unavailable";
                return outRes;
            }

            StringBuilder accum = new StringBuilder();
            AcpTurnCallbacks wrapped = new AcpTurnCallbacks
            {
                TaskId = callbacks != null ? callbacks.TaskId : "",
                Mode = callbacks != null ? callbacks.Mode : "auto",
                IsAllowAllForTask = callbacks != null ? callbacks.IsAllowAllForTask : null,
                OnTextChunk = delegate(string txt)
                {
                    if (!string.IsNullOrEmpty(txt))
                    {
                        lock (accum) accum.Append(txt);
                        if (callbacks != null && callbacks.OnTextChunk != null) callbacks.OnTextChunk(txt);
                    }
                },
                OnThoughtChunk = callbacks != null ? callbacks.OnThoughtChunk : null,
                OnToolActivity = callbacks != null ? callbacks.OnToolActivity : null,
                OnLogStep = callbacks != null ? callbacks.OnLogStep : null,
                OnPermissionRequested = callbacks != null ? callbacks.OnPermissionRequested : null,
                OnPermissionCleared = callbacks != null ? callbacks.OnPermissionCleared : null,
                OnUsage = callbacks != null ? callbacks.OnUsage : null
            };

            _activeTurns[sessionId] = wrapped;
            try
            {
                List<object> blocks = BuildPromptBlocks(promptText, attachments, wrapped.OnLogStep);
                var p = new Dictionary<string, object>
                {
                    { "sessionId", sessionId },
                    { "prompt", blocks.ToArray() }
                };
                var resp = SendRpc("session/prompt", p, (timeoutSec + 15) * 1000);
                if (resp == null)
                {
                    bool alive = IsAlive;
                    outRes.Error = alive ? ("Timed out after " + timeoutSec + "s.") : "ACP connection closed.";
                    Storage.Log("AcpClient RunPrompt failed (" + sessionId + "): " + outRes.Error);
                    // Stop the agent turn inside the shared daemon so a timed-out task doesn't keep running tools/tokens
                    if (alive) CancelSession(sessionId);
                    return outRes;
                }

                Dictionary<string, object> errObj = JsonUtil.GetDict(resp, "error");
                if (errObj != null)
                {
                    outRes.Error = JsonUtil.GetStr(errObj, "message", "ACP error");
                    Storage.Log("AcpClient RunPrompt RPC error (" + sessionId + "): " + outRes.Error);
                    return outRes;
                }

                Dictionary<string, object> resObj = JsonUtil.GetDict(resp, "result");
                if (resObj != null)
                {
                    outRes.StopReason = JsonUtil.GetStr(resObj, "stopReason", "");
                    outRes.Usage = JsonUtil.GetDict(resObj, "usage");
                }
                lock (accum) outRes.ResponseText = accum.ToString().Trim();
                if (string.Equals(outRes.StopReason, "cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    outRes.Cancelled = true;
                    outRes.Ok = false;
                }
                else
                {
                    outRes.Ok = true;
                }
                return outRes;
            }
            finally
            {
                CancelPendingPermissionsForSession(sessionId);
                AcpTurnCallbacks ignored;
                _activeTurns.TryRemove(sessionId, out ignored);
            }
        }

        public void ResolvePermission(string requestKey, string optionId, bool allowAllForTask)
        {
            if (string.IsNullOrEmpty(requestKey)) return;
            PermissionWaiter w = null;
            lock (_permLock)
            {
                if (_pendingPerms.TryGetValue(requestKey, out w))
                    _pendingPerms.Remove(requestKey);
            }
            if (w != null)
            {
                w.ChosenOptionId = optionId ?? "";
                w.AllowAllForTask = allowAllForTask;
                w.Done.Set();
            }
        }

        public void CancelSession(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            CancelPendingPermissionsForSession(sessionId);
            if (!IsAlive) return;
            var msg = new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "method", "session/cancel" },
                { "params", new Dictionary<string, object> { { "sessionId", sessionId } } }
            };
            WriteJson(msg);
        }

        private void CancelPendingPermissionsForSession(string sessionId)
        {
            List<PermissionWaiter> list = new List<PermissionWaiter>();
            lock (_permLock)
            {
                List<string> keys = new List<string>();
                foreach (var kv in _pendingPerms)
                {
                    if (kv.Value.SessionId == sessionId || string.IsNullOrEmpty(sessionId))
                    {
                        keys.Add(kv.Key);
                        list.Add(kv.Value);
                    }
                }
                for (int i = 0; i < keys.Count; i++) _pendingPerms.Remove(keys[i]);
            }
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Cancelled = true;
                list[i].Done.Set();
            }
        }

        private static List<object> BuildPromptBlocks(string promptText, List<TaskAttachment> attachments, Action<string> onLogStep)
        {
            List<object> blocks = new List<object>();
            blocks.Add(new Dictionary<string, object> { { "type", "text" }, { "text", promptText ?? "" } });

            if (attachments == null || attachments.Count == 0) return blocks;

            for (int i = 0; i < attachments.Count; i++)
            {
                TaskAttachment a = attachments[i];
                if (a == null || string.IsNullOrEmpty(a.Path) || !File.Exists(a.Path)) continue;

                try
                {
                    string ext = Path.GetExtension(a.Path).ToLowerInvariant();
                    string imgMime = GetImageMimeType(ext);
                    string audMime = GetAudioMimeType(ext);
                    long len = new FileInfo(a.Path).Length;

                    if (!string.IsNullOrEmpty(imgMime) && len > 0 && len <= 10 * 1024 * 1024)
                    {
                        string b64 = Convert.ToBase64String(File.ReadAllBytes(a.Path));
                        blocks.Add(new Dictionary<string, object>
                        {
                            { "type", "image" },
                            { "mimeType", imgMime },
                            { "data", b64 }
                        });
                        if (onLogStep != null) onLogStep("Attached image: " + a.Name);
                    }
                    else if (!string.IsNullOrEmpty(audMime) && len > 0 && len <= 8 * 1024 * 1024)
                    {
                        string b64 = Convert.ToBase64String(File.ReadAllBytes(a.Path));
                        blocks.Add(new Dictionary<string, object>
                        {
                            { "type", "audio" },
                            { "mimeType", audMime },
                            { "data", b64 }
                        });
                        if (onLogStep != null) onLogStep("Attached audio: " + a.Name);
                    }
                }
                catch (Exception ex)
                {
                    Storage.Log("BuildPromptBlocks attachment error (" + a.Name + "): " + ex.Message);
                }
            }
            return blocks;
        }

        private static string GetImageMimeType(string ext)
        {
            if (ext == ".png") return "image/png";
            if (ext == ".jpg" || ext == ".jpeg") return "image/jpeg";
            if (ext == ".webp") return "image/webp";
            if (ext == ".gif") return "image/gif";
            return "";
        }

        private static string GetAudioMimeType(string ext)
        {
            if (ext == ".mp3") return "audio/mpeg";
            if (ext == ".wav") return "audio/wav";
            if (ext == ".m4a") return "audio/mp4";
            if (ext == ".aac") return "audio/aac";
            if (ext == ".ogg") return "audio/ogg";
            if (ext == ".opus") return "audio/opus";
            if (ext == ".flac") return "audio/flac";
            return "";
        }

        private static List<string> BuildAdditionalDirs(string cwd, List<TaskAttachment> attachments)
        {
            List<string> dirs = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(cwd)) seen.Add(cwd.TrimEnd('\\', '/'));

            Action<string> tryAdd = delegate(string d)
            {
                if (string.IsNullOrEmpty(d)) return;
                string norm = d.TrimEnd('\\', '/');
                if (norm.Length == 0) return;
                if (Directory.Exists(norm) && seen.Add(norm)) dirs.Add(norm);
            };

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            tryAdd(Path.Combine(home, ".gemini", "antigravity", "scratch"));
            tryAdd(Path.Combine(home, ".gemini", "antigravity", "brain"));
            tryAdd(Path.Combine(home, "Downloads"));
            tryAdd(StoragePaths.GetAttachmentsDir());

            if (attachments != null)
            {
                for (int i = 0; i < attachments.Count; i++)
                {
                    string p = attachments[i] != null ? attachments[i].Path : "";
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                        tryAdd(Path.GetDirectoryName(p));
                }
            }
            return dirs;
        }

        private string CreateNewSession(string cwd, List<string> addDirs)
        {
            var p = new Dictionary<string, object>
            {
                { "cwd", cwd },
                { "mcpServers", new object[0] },
                { "_meta", new Dictionary<string, object>
                    {
                        { "antigravity", new Dictionary<string, object>
                            {
                                { "systemPrompt", new Dictionary<string, object>
                                    {
                                        { "append", AgyDeckSystemPromptAppend }
                                    }
                                }
                            }
                        }
                    }
                }
            };
            if (addDirs != null && addDirs.Count > 0)
                p["additionalDirectories"] = addDirs.ToArray();

            var resp = SendRpc("session/new", p, 20000);
            Dictionary<string, object> res = resp != null ? JsonUtil.GetDict(resp, "result") : null;
            string sid = res != null ? JsonUtil.GetStr(res, "sessionId", "") : "";
            if (string.IsNullOrEmpty(sid))
                Storage.Log("AcpClient session/new failed: " + (resp == null ? "null" : JsonUtil.Truncate(JsonUtil.Serialize(resp), 240)));
            return sid;
        }

        private bool LoadSession(string sid, string cwd, List<string> addDirs)
        {
            var p = new Dictionary<string, object>
            {
                { "sessionId", sid },
                { "cwd", cwd },
                { "mcpServers", new object[0] }
            };
            if (addDirs != null && addDirs.Count > 0)
                p["additionalDirectories"] = addDirs.ToArray();

            var resp = SendRpc("session/load", p, 15000);
            return resp != null && JsonUtil.GetDict(resp, "error") == null;
        }

        private void CloseSessionQuiet(string sid)
        {
            if (string.IsNullOrEmpty(sid) || !IsAlive) return;
            try
            {
                SendRpc("session/close", new Dictionary<string, object> { { "sessionId", sid } }, 2000);
            }
            catch { }
        }

        private bool SetModel(string sid, string modelId)
        {
            var p = new Dictionary<string, object>
            {
                { "sessionId", sid },
                { "modelId", modelId }
            };
            var resp = SendRpc("session/set_model", p, 8000);
            bool ok = resp != null && JsonUtil.GetDict(resp, "error") == null;
            if (!ok) Storage.Log("AcpClient SetModel(" + modelId + ") failed: " + (resp == null ? "null" : JsonUtil.Truncate(JsonUtil.Serialize(resp), 200)));
            return ok;
        }

        private bool SetMode(string sid, string modeId)
        {
            var p = new Dictionary<string, object>
            {
                { "sessionId", sid },
                { "modeId", modeId }
            };
            var resp = SendRpc("session/set_mode", p, 8000);
            bool ok = resp != null && JsonUtil.GetDict(resp, "error") == null;
            if (!ok) Storage.Log("AcpClient SetMode(" + modeId + ") failed: " + (resp == null ? "null" : JsonUtil.Truncate(JsonUtil.Serialize(resp), 200)));
            return ok;
        }

        private Dictionary<string, object> SendRpc(string method, Dictionary<string, object> parameters, int timeoutMs)
        {
            int id = Interlocked.Increment(ref _nextId);
            RpcWaiter waiter = new RpcWaiter();
            _pending[id] = waiter;
            var req = new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "id", id },
                { "method", method },
                { "params", parameters }
            };
            if (!WriteJson(req))
            {
                RpcWaiter removed;
                _pending.TryRemove(id, out removed);
                return null;
            }
            bool got = waiter.Done.Wait(timeoutMs);
            RpcWaiter ignored;
            _pending.TryRemove(id, out ignored);
            return got ? waiter.Response : null;
        }

        private bool WriteJson(object obj)
        {
            try
            {
                string json = JsonUtil.Serialize(obj);
                byte[] bytes = Utf8NoBom.GetBytes(json + "\n");
                lock (_writeLock)
                {
                    Process p;
                    lock (_procLock) p = _proc;
                    if (p == null || p.HasExited) return false;
                    Stream st = p.StandardInput.BaseStream;
                    st.Write(bytes, 0, bytes.Length);
                    st.Flush();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Storage.Log("AcpClient WriteJson error: " + ex.Message);
                return false;
            }
        }

        private void ReaderLoop(Process p)
        {
            try
            {
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] != '{') continue;
                    Dictionary<string, object> msg = JsonUtil.DeserializeDict(line);
                    if (msg == null) continue;

                    string method = JsonUtil.GetStr(msg, "method", "");
                    object idObj;
                    bool hasId = msg.TryGetValue("id", out idObj) && idObj != null;

                    if (string.IsNullOrEmpty(method) && hasId)
                    {
                        int rpcId = JsonUtil.GetInt(msg, "id", -1);
                        RpcWaiter w;
                        if (_pending.TryGetValue(rpcId, out w))
                        {
                            w.Response = msg;
                            w.Done.Set();
                        }
                    }
                    else if (method == "session/update")
                    {
                        HandleSessionUpdate(JsonUtil.GetDict(msg, "params"));
                    }
                    else if (method == "session/request_permission" && hasId)
                    {
                        // Handle on ThreadPool so ReaderLoop NEVER blocks while waiting for user approval!
                        object capturedId = idObj;
                        Dictionary<string, object> capturedParams = JsonUtil.GetDict(msg, "params");
                        ThreadPool.QueueUserWorkItem(delegate { HandlePermissionRequest(capturedId, capturedParams); });
                    }
                    else if (!string.IsNullOrEmpty(method) && hasId)
                    {
                        // Never hang silently on unknown server->client RPC requests!
                        Storage.Log("AcpClient unhandled RPC method: " + method);
                        WriteJson(new Dictionary<string, object>
                        {
                            { "jsonrpc", "2.0" },
                            { "id", idObj },
                            { "error", new Dictionary<string, object>
                                {
                                    { "code", -32601 },
                                    { "message", "Method not implemented by AgyDeck client: " + method }
                                }
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_disposed) Storage.Log("AcpClient ReaderLoop error: " + ex.Message);
            }
            finally
            {
                lock (_procLock)
                {
                    if (_proc == p) _initialized = false;
                }
                _sessions.Clear();
                lock (_spareLock) { _spareSessionId = null; _spareWorkDir = null; }
                CancelPendingPermissionsForSession(null);
                foreach (var kv in _pending)
                {
                    kv.Value.Response = null;
                    kv.Value.Done.Set();
                }
                _pending.Clear();
            }
        }

        private void HandleSessionUpdate(Dictionary<string, object> prms)
        {
            if (prms == null) return;
            string sid = JsonUtil.GetStr(prms, "sessionId", "");
            Dictionary<string, object> upd = JsonUtil.GetDict(prms, "update");
            if (upd == null) return;

            string kind = JsonUtil.GetStr(upd, "sessionUpdate", "");

            if (kind == "available_commands_update")
            {
                object cmdsObj;
                if (upd.TryGetValue("availableCommands", out cmdsObj) && cmdsObj is System.Collections.IEnumerable && !(cmdsObj is string))
                {
                    List<SlashCommandInfo> parsed = new List<SlashCommandInfo>();
                    foreach (object item in (System.Collections.IEnumerable)cmdsObj)
                    {
                        Dictionary<string, object> cd = item as Dictionary<string, object>;
                        if (cd == null) continue;
                        string cname = JsonUtil.GetStr(cd, "name", "");
                        string cdesc = JsonUtil.GetStr(cd, "description", "");
                        if (!string.IsNullOrEmpty(cname))
                            parsed.Add(new SlashCommandInfo(cname, cdesc));
                    }
                    if (parsed.Count > 0)
                    {
                        lock (_cmdLock) _slashCommands = parsed;
                        if (SlashCommandsUpdated != null) SlashCommandsUpdated(new List<SlashCommandInfo>(parsed));
                    }
                }
                return;
            }

            AcpTurnCallbacks cb;
            if (!_activeTurns.TryGetValue(sid, out cb) || cb == null) return;

            if (kind == "agent_message_chunk")
            {
                Dictionary<string, object> content = JsonUtil.GetDict(upd, "content");
                string txt = content != null ? JsonUtil.GetStr(content, "text", "") : "";
                if (!string.IsNullOrEmpty(txt) && cb.OnTextChunk != null) cb.OnTextChunk(txt);
            }
            else if (kind == "agent_thought_chunk")
            {
                if (cb.OnThoughtChunk != null) cb.OnThoughtChunk();
            }
            else if (kind == "plan")
            {
                object entriesObj;
                if (upd.TryGetValue("entries", out entriesObj) && entriesObj is System.Collections.IEnumerable && !(entriesObj is string))
                {
                    foreach (object item in (System.Collections.IEnumerable)entriesObj)
                    {
                        Dictionary<string, object> ed = item as Dictionary<string, object>;
                        if (ed == null) continue;
                        string st = JsonUtil.GetStr(ed, "status", "");
                        string txt = JsonUtil.GetStr(ed, "content", "");
                        if (st == "in_progress" && !string.IsNullOrEmpty(txt))
                        {
                            if (cb.OnToolActivity != null) cb.OnToolActivity("Plan: " + JsonUtil.Truncate(txt, 54));
                            break;
                        }
                    }
                }
            }
            else if (kind == "tool_call" || kind == "tool_call_update")
            {
                string callId = JsonUtil.GetStr(upd, "toolCallId", "");
                string toolName = JsonUtil.GetStr(upd, "name", "");
                if (!string.IsNullOrEmpty(callId) && !string.IsNullOrEmpty(toolName))
                    _toolNamesByCallId[callId] = toolName;
                if (string.IsNullOrEmpty(toolName) && !string.IsNullOrEmpty(callId))
                    _toolNamesByCallId.TryGetValue(callId, out toolName);
                if (string.IsNullOrEmpty(toolName)) toolName = JsonUtil.GetStr(upd, "title", "");

                Dictionary<string, object> args = JsonUtil.GetDict(upd, "args");
                if (args == null) args = JsonUtil.GetDict(upd, "rawInput");

                bool bypass = false;
                if (args != null)
                {
                    object bv;
                    if (args.TryGetValue("BypassSandbox", out bv) && bv is bool && (bool)bv) bypass = true;
                    if (!string.IsNullOrEmpty(callId) && bypass) _toolBypassByCallId[callId] = true;
                }
                if (!bypass && !string.IsNullOrEmpty(callId))
                    _toolBypassByCallId.TryGetValue(callId, out bypass);

                string status = JsonUtil.GetStr(upd, "status", "");
                string detail = ExtractToolDetail(args, JsonUtil.GetStr(upd, "title", ""));
                string verb = AgyRunner.FriendlyToolVerb(toolName);
                if (bypass && verb == "Running") verb = "Running (host)";

                string label = !string.IsNullOrEmpty(detail) ? (verb + ": " + JsonUtil.Truncate(detail, 52)) : (verb + "...");
                if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
                {
                    label = "Tool failed: " + label;
                    Storage.Log("AcpClient tool failed (" + sid + "): " + label);
                }
                else if (string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(callId))
                {
                    string ignoredN; bool ignoredB;
                    _toolNamesByCallId.TryRemove(callId, out ignoredN);
                    _toolBypassByCallId.TryRemove(callId, out ignoredB);
                    return; // Don't spam duplicate activity line on completion
                }
                if (cb.OnToolActivity != null) cb.OnToolActivity(label);
            }
            else if (kind == "usage_update")
            {
                Dictionary<string, object> meta = JsonUtil.GetDict(upd, "_meta");
                Dictionary<string, object> agyMeta = meta != null ? JsonUtil.GetDict(meta, "antigravity") : null;
                Dictionary<string, object> turnUsage = agyMeta != null ? JsonUtil.GetDict(agyMeta, "turnUsage") : null;
                if (turnUsage != null && cb.OnUsage != null) cb.OnUsage(turnUsage);
            }
        }

        private static string ExtractToolDetail(Dictionary<string, object> args, string fallbackTitle)
        {
            string detail = "";
            if (args != null)
            {
                detail = JsonUtil.GetStr(args, "toolSummary", "");
                if (string.IsNullOrEmpty(detail)) detail = JsonUtil.GetStr(args, "query", "");
                if (string.IsNullOrEmpty(detail))
                {
                    string path = JsonUtil.GetStr(args, "Path", "");
                    if (string.IsNullOrEmpty(path)) path = JsonUtil.GetStr(args, "file_path", "");
                    if (!string.IsNullOrEmpty(path)) detail = Path.GetFileName(path);
                }
                if (string.IsNullOrEmpty(detail))
                {
                    string cmd = JsonUtil.GetStr(args, "CommandLine", "");
                    if (!string.IsNullOrEmpty(cmd)) detail = JsonUtil.Truncate(cmd.Replace("\r", " ").Replace("\n", " "), 52);
                }
                if (string.IsNullOrEmpty(detail))
                {
                    string url = JsonUtil.GetStr(args, "url", "");
                    if (!string.IsNullOrEmpty(url)) detail = JsonUtil.Truncate(url, 48);
                }
            }
            if (string.IsNullOrEmpty(detail) && !string.IsNullOrEmpty(fallbackTitle))
            {
                if (!fallbackTitle.StartsWith("Run ", StringComparison.OrdinalIgnoreCase))
                    detail = fallbackTitle;
            }
            return detail;
        }

        private void HandlePermissionRequest(object rpcId, Dictionary<string, object> prms)
        {
            string sid = prms != null ? JsonUtil.GetStr(prms, "sessionId", "") : "";
            string mode = "auto";
            AcpTurnCallbacks cb = null;
            if (_activeTurns.TryGetValue(sid, out cb) && cb != null && !string.IsNullOrEmpty(cb.Mode))
                mode = cb.Mode;

            Dictionary<string, object> toolCall = prms != null ? JsonUtil.GetDict(prms, "toolCall") : null;
            string toolName = toolCall != null ? JsonUtil.GetStr(toolCall, "name", "") : "";
            string toolKind = toolCall != null ? JsonUtil.GetStr(toolCall, "kind", "") : "";
            string toolTitle = toolCall != null ? JsonUtil.GetStr(toolCall, "title", "") : "";
            Dictionary<string, object> toolArgs = toolCall != null ? (JsonUtil.GetDict(toolCall, "args") ?? JsonUtil.GetDict(toolCall, "rawInput")) : null;

            bool bypassSandbox = false;
            if (toolArgs != null)
            {
                object bv;
                if (toolArgs.TryGetValue("BypassSandbox", out bv) && bv is bool && (bool)bv) bypassSandbox = true;
            }
            string detail = ExtractToolDetail(toolArgs, toolTitle);
            if (toolArgs != null && !string.IsNullOrEmpty(JsonUtil.GetStr(toolArgs, "CommandLine", "")))
                detail = JsonUtil.Truncate(JsonUtil.GetStr(toolArgs, "CommandLine", ""), 260);
            else if (toolArgs != null && !string.IsNullOrEmpty(JsonUtil.GetStr(toolArgs, "Path", "")))
                detail = JsonUtil.GetStr(toolArgs, "Path", "");
            else if (string.IsNullOrEmpty(detail))
                detail = toolTitle;

            List<PermissionOption> options = new List<PermissionOption>();
            object optsObj;
            if (prms != null && prms.TryGetValue("options", out optsObj) && optsObj is System.Collections.IEnumerable && !(optsObj is string))
            {
                foreach (object item in (System.Collections.IEnumerable)optsObj)
                {
                    Dictionary<string, object> od = item as Dictionary<string, object>;
                    if (od == null) continue;
                    string optId = JsonUtil.GetStr(od, "optionId", "");
                    if (string.IsNullOrEmpty(optId)) continue;
                    options.Add(new PermissionOption
                    {
                        OptionId = optId,
                        Name = JsonUtil.GetStr(od, "name", optId),
                        Kind = JsonUtil.GetStr(od, "kind", "")
                    });
                }
            }

            bool taskAllowAll = cb != null && cb.IsAllowAllForTask != null && cb.IsAllowAllForTask();
            string tk = (toolKind ?? "").ToLowerInvariant();
            string tn = (toolName ?? "").ToLowerInvariant();
            bool isReadOnly = tk == "read" || tk == "search" || tk == "think" || tn.Contains("read_file") || tn.Contains("search_web") || tn.Contains("list_resources");
            bool isFileEdit = tk == "edit" || tk == "write" || tn.Contains("write_file") || tn.Contains("edit_file");

            bool autoApprove = false;
            bool autoReject = false;

            if (taskAllowAll || mode == "auto")
                autoApprove = true;
            else if (mode == "accept-edits")
                autoApprove = (isReadOnly || isFileEdit) && !bypassSandbox;
            else if (mode == "plan")
            {
                if (isReadOnly) autoApprove = true;
                else autoReject = true;
            }

            string chosenOptionId = "";
            bool interactive = false;

            if (autoApprove)
            {
                chosenOptionId = PickOptionId(options, true);
                if (cb != null && cb.OnLogStep != null)
                {
                    string prefix = bypassSandbox ? "Approved (host): " : "Approved: ";
                    cb.OnLogStep(prefix + JsonUtil.Truncate(string.IsNullOrEmpty(toolTitle) ? toolName : toolTitle, 64));
                }
                Storage.Log("AcpClient perm AUTO-ALLOW (" + mode + ") " + toolName + " bypass=" + bypassSandbox + " -> " + chosenOptionId);
            }
            else if (autoReject)
            {
                chosenOptionId = PickOptionId(options, false);
                if (cb != null && cb.OnLogStep != null)
                    cb.OnLogStep("Blocked (plan mode): " + JsonUtil.Truncate(string.IsNullOrEmpty(toolTitle) ? toolName : toolTitle, 64));
                Storage.Log("AcpClient perm PLAN-REJECT " + toolName + " -> " + chosenOptionId);
            }
            else if (cb != null && cb.OnPermissionRequested != null && options.Count > 0)
            {
                interactive = true;
                string reqKey = Guid.NewGuid().ToString("N").Substring(0, 12);
                PermissionWaiter waiter = new PermissionWaiter { SessionId = sid, TaskId = cb.TaskId };
                lock (_permLock) _pendingPerms[reqKey] = waiter;

                PendingPermission perm = new PendingPermission
                {
                    RequestKey = reqKey,
                    ToolName = string.IsNullOrEmpty(toolName) ? "tool" : toolName,
                    Kind = tk,
                    Title = string.IsNullOrEmpty(toolTitle) ? AgyRunner.FriendlyToolVerb(toolName) : toolTitle,
                    Detail = detail,
                    BypassSandbox = bypassSandbox,
                    Options = options
                };
                if (cb.OnLogStep != null)
                    cb.OnLogStep("Waiting for approval: " + JsonUtil.Truncate(perm.Title, 54));
                cb.OnPermissionRequested(perm);

                // Wait up to 10 minutes for user decision (or cancel/shutdown)
                bool got = waiter.Done.Wait(600000);
                lock (_permLock) _pendingPerms.Remove(reqKey);
                if (cb.OnPermissionCleared != null) cb.OnPermissionCleared();

                if (!got || waiter.Cancelled)
                {
                    chosenOptionId = PickOptionId(options, false);
                    Storage.Log("AcpClient perm CANCELLED/TIMEOUT " + toolName);
                }
                else
                {
                    chosenOptionId = waiter.ChosenOptionId;
                    if (string.IsNullOrEmpty(chosenOptionId)) chosenOptionId = PickOptionId(options, false);
                    if (cb.OnLogStep != null)
                    {
                        bool allowed = IsAllowOption(options, chosenOptionId);
                        cb.OnLogStep((allowed ? "User allowed: " : "User denied: ") + JsonUtil.Truncate(perm.Title, 54));
                    }
                    Storage.Log("AcpClient perm USER " + toolName + " -> " + chosenOptionId + " (allowAll=" + waiter.AllowAllForTask + ")");
                }
            }
            else
            {
                chosenOptionId = PickOptionId(options, false);
                Storage.Log("AcpClient perm FALLBACK-REJECT (" + mode + ") " + toolName);
            }

            Dictionary<string, object> outcome = !string.IsNullOrEmpty(chosenOptionId)
                ? new Dictionary<string, object> { { "outcome", "selected" }, { "optionId", chosenOptionId } }
                : new Dictionary<string, object> { { "outcome", "cancelled" } };

            var resp = new Dictionary<string, object>
            {
                { "jsonrpc", "2.0" },
                { "id", rpcId },
                { "result", new Dictionary<string, object> { { "outcome", outcome } } }
            };
            WriteJson(resp);
            if (interactive && _disposed) return;
        }

        private static string PickOptionId(List<PermissionOption> options, bool wantAllow)
        {
            if (options == null || options.Count == 0) return "";
            string[] preferred = wantAllow
                ? new[] { "allow_once", "allow", "allow_always" }
                : new[] { "reject_once", "reject", "deny", "reject_always" };

            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (string.Equals(options[i].Kind, preferred[p], StringComparison.OrdinalIgnoreCase))
                        return options[i].OptionId;
                }
            }
            // Fallback by optionId text, NEVER blindly returning opposite choice!
            for (int i = 0; i < options.Count; i++)
            {
                string id = (options[i].OptionId ?? "").ToLowerInvariant();
                if (wantAllow && (id.Contains("allow") || id.Contains("approve") || id.Contains("yes")))
                    return options[i].OptionId;
                if (!wantAllow && (id.Contains("deny") || id.Contains("reject") || id.Contains("no")))
                    return options[i].OptionId;
            }
            return "";
        }

        private static bool IsAllowOption(List<PermissionOption> options, string optionId)
        {
            if (string.IsNullOrEmpty(optionId)) return false;
            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (options[i].OptionId == optionId)
                    {
                        string k = (options[i].Kind ?? "").ToLowerInvariant();
                        if (k.StartsWith("allow")) return true;
                        if (k.StartsWith("reject") || k.StartsWith("deny")) return false;
                    }
                }
            }
            return optionId.IndexOf("allow", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeWorkDir(string dir)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            return StoragePaths.GetDefaultScratchDir();
        }

        private static string NormalizeMode(string mode)
        {
            if (mode == "default" || mode == "accept-edits" || mode == "plan" || mode == "auto") return mode;
            return "auto";
        }

        private void StopInternalNoLock()
        {
            _initialized = false;
            CancelPendingPermissionsForSession(null);
            if (_proc != null)
            {
                try { _proc.StandardInput.BaseStream.Close(); } catch { }
                try
                {
                    if (!_proc.WaitForExit(1200))
                    {
                        var tk = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + _proc.Id)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        if (tk != null) tk.WaitForExit(2000);
                    }
                }
                catch { try { _proc.Kill(); } catch { } }
                try { _proc.Dispose(); } catch { }
                _proc = null;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            string spare = null;
            lock (_spareLock) { spare = _spareSessionId; _spareSessionId = null; }
            if (!string.IsNullOrEmpty(spare)) CloseSessionQuiet(spare);
            lock (_procLock) StopInternalNoLock();
        }
    }
}
