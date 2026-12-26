using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using Application = System.Windows.Application;
using WinPoint = System.Windows.Point;
using DrawIcon = System.Drawing.Icon;
using DrawColor = System.Drawing.Color;
using DrawBitmap = System.Drawing.Bitmap;
using DrawGraphics = System.Drawing.Graphics;
using DrawRectangle = System.Drawing.Rectangle;
using DrawSolidBrush = System.Drawing.SolidBrush;
using DrawPen = System.Drawing.Pen;
using DrawPoint = System.Drawing.Point;
using DrawSystemIcons = System.Drawing.SystemIcons;

namespace AgyDeck
{
    public class HotkeySink : NativeWindow, IDisposable
    {
        private const int ToggleHotkeyId = 0xA67D;
        private const int CaptureHotkeyId = 0xA67E;
        public event Action HotkeyPressed;
        public event Action CaptureHotkeyPressed;
        private bool _regToggle = false;
        private bool _regCapture = false;

        public HotkeySink()
        {
            CreateParams cp = new CreateParams();
            CreateHandle(cp);
        }

        public bool Register(string spec)
        {
            if (_regToggle)
            {
                try { NativeWin.UnregisterHotKey(Handle, ToggleHotkeyId); } catch { }
                _regToggle = false;
            }
            bool ok = RegisterSingle(ToggleHotkeyId, spec);
            _regToggle = ok && !string.IsNullOrEmpty(spec) && !spec.Equals("Off", StringComparison.OrdinalIgnoreCase);
            return ok;
        }

        public bool RegisterCapture(string spec)
        {
            if (_regCapture)
            {
                try { NativeWin.UnregisterHotKey(Handle, CaptureHotkeyId); } catch { }
                _regCapture = false;
            }
            bool ok = RegisterSingle(CaptureHotkeyId, spec);
            _regCapture = ok && !string.IsNullOrEmpty(spec) && !spec.Equals("Off", StringComparison.OrdinalIgnoreCase);
            return ok;
        }

        private bool RegisterSingle(int id, string spec)
        {
            if (string.IsNullOrEmpty(spec) || spec.Equals("Off", StringComparison.OrdinalIgnoreCase))
                return true;

            uint mods = NativeWin.MOD_NOREPEAT;
            uint vk = 0;
            string[] parts = spec.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim().ToLowerInvariant();
                if (t == "ctrl" || t == "control") mods |= NativeWin.MOD_CONTROL;
                else if (t == "alt") mods |= NativeWin.MOD_ALT;
                else if (t == "shift") mods |= NativeWin.MOD_SHIFT;
                else if (t == "space") vk = 0x20;
                else if (t.Length == 1 && t[0] >= 'a' && t[0] <= 'z') vk = (uint)char.ToUpperInvariant(t[0]);
            }
            if (vk == 0) return false;
            return NativeWin.RegisterHotKey(Handle, id, mods, vk);
        }

        public void Unregister()
        {
            if (_regToggle)
            {
                try { NativeWin.UnregisterHotKey(Handle, ToggleHotkeyId); } catch { }
                _regToggle = false;
            }
            if (_regCapture)
            {
                try { NativeWin.UnregisterHotKey(Handle, CaptureHotkeyId); } catch { }
                _regCapture = false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeWin.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == ToggleHotkeyId)
                {
                    if (HotkeyPressed != null) HotkeyPressed();
                }
                else if (id == CaptureHotkeyId)
                {
                    if (CaptureHotkeyPressed != null) CaptureHotkeyPressed();
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            Unregister();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    public class AppController
    {
        public AppSettings Settings { get; private set; }
        public List<TaskItem> Tasks { get; private set; }
        public List<ModelInfo> CachedModels { get; private set; }
        public List<QuotaEntry> CachedUsage { get; private set; }

        private readonly Application _wpfApp;
        private readonly AgyRunner _runner;
        private CompanionWindow _companion;
        private SpeechBubbleWindow _bubble;
        private DrawerWindow _drawer;
        private NotifyIcon _tray;
        private ContextMenuStrip _trayMenu;
        private DrawIcon _baseIcon;
        private DrawIcon _currentTrayIcon;
        private HotkeySink _hotkey;
        private DispatcherTimer _usageTimer;
        private DispatcherTimer _fsTimer;
        private DispatcherTimer _settingsSaveTimer;
        private bool _hiddenForFullscreen = false;
        private string _lastBalloonTaskId = "";
        private string _lastMilestoneKey = "";
        private DateTime _lastMilestoneBubbleAt = DateTime.MinValue;
        private DateTime _lastSaveTasksAt = DateTime.MinValue;
        private bool _saveTasksPending = false;
        private bool _exiting = false;
        private bool _snipping = false;
        private EventWaitHandle _wakeHandle;
        private bool _startMinimized = false;
        private CompanionMood _lastMood = (CompanionMood)(-1);
        private int _lastBadgeCount = -1;
        private CompanionMood _lastTrayMood = (CompanionMood)(-1);
        private string _lastCompanionTip = "";
        private string _lastTrayText = "";

        public AppController(Application wpfApp, bool startMinimized, EventWaitHandle wakeHandle)
        {
            _wpfApp = wpfApp;
            _startMinimized = startMinimized;
            _wakeHandle = wakeHandle;

            Settings = Storage.LoadSettings();
            Tasks = Storage.LoadTasks();
            CachedModels = new List<ModelInfo>();
            CachedUsage = new List<QuotaEntry>();

            _runner = new AgyRunner(delegate { return Settings; });
            _runner.TaskUpdated += OnRunnerTaskUpdated;
            _runner.TaskMilestone += OnRunnerTaskMilestone;
            _runner.TaskFinished += OnRunnerTaskFinished;
            _runner.TaskPermissionRequested += OnRunnerTaskPermissionRequested;
        }

        public void Start()
        {
            ThemePalette pal = Themes.Get(Settings.Theme);
            _baseIcon = Storage.LoadEmbeddedAppIcon();

            _companion = new CompanionWindow(pal, Settings.Persona, Settings.Scale, Settings.IdleOpacity);
            _companion.Topmost = Settings.AlwaysOnTop;
            _companion.Clicked += delegate { ToggleDrawer(); };
            _companion.DoubleClicked += delegate { OpenDrawerAndFocus(null); };
            _companion.Moved += OnCompanionMoved;
            _companion.FilesDropped += delegate(string[] files) { OpenDrawerAndFocus(files); };
            _companion.ContextMenuRequested += ShowContextMenuAtCursor;

            _bubble = new SpeechBubbleWindow(pal);
            _bubble.Topmost = Settings.AlwaysOnTop;
            _bubble.BubbleClicked += delegate(string taskId)
            {
                if (!string.IsNullOrEmpty(taskId)) OpenTask(taskId);
                else OpenDrawerAndFocus(null);
            };

            _drawer = new DrawerWindow(this);
            _drawer.Topmost = Settings.AlwaysOnTop;

            InitTray();
            InitHotkey();

            // Show companion first so PresentationSource DPI transforms are initialized!
            if (Settings.CompanionVisible)
            {
                _companion.Show();
                PositionCompanionInitial();
            }
            else
            {
                // Ensure handle exists for coordinates even if hidden initially
                _companion.Show();
                PositionCompanionInitial();
                _companion.Hide();
            }

            RefreshMoodAndTray();

            // Start polling timers
            _usageTimer = new DispatcherTimer();
            _usageTimer.Interval = TimeSpan.FromMinutes(5);
            _usageTimer.Tick += delegate { RefreshUsageAsync(); };
            _usageTimer.Start();

            _fsTimer = new DispatcherTimer();
            _fsTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _fsTimer.Tick += OnFullscreenCheckTick;
            _fsTimer.Start();

            _settingsSaveTimer = new DispatcherTimer();
            _settingsSaveTimer.Interval = TimeSpan.FromMilliseconds(280);
            _settingsSaveTimer.Tick += delegate
            {
                _settingsSaveTimer.Stop();
                SaveSettings();
            };

            // Listen for second-instance wake signal
            if (_wakeHandle != null)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    while (!_exiting)
                    {
                        try
                        {
                            if (_wakeHandle.WaitOne(1000))
                            {
                                if (_exiting) break;
                                _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                                {
                                    EnsureCompanionVisible();
                                    OpenDrawerAndFocus(null);
                                }));
                            }
                        }
                        catch { break; }
                    }
                });
            }

            // Pre-warm persistent ACP daemon + spare session immediately for ~2s answers!
            RefreshModelsAsync();
            RefreshUsageAsync();
            if (Settings.AutoStartServer) _runner.PreWarm();

            // Subtle greeting whisper on interactive launch
            if (!_startMinimized && Settings.CompanionVisible && Settings.BubbleVerbosity != "off" && !Settings.QuietMode)
            {
                _wpfApp.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                {
                    _companion.TriggerHop();
                    ShowBubble("", "AGYDECK READY", "Assign tasks right from your corner.",
                        "Click me or press " + Settings.Hotkey + " anytime.", "idle", Math.Min(6, Settings.BubbleSeconds));
                }));
            }
        }

        private void PositionCompanionInitial()
        {
            if (Settings.HasCustomPos)
            {
                _companion.Left = Settings.PosX;
                _companion.Top = Settings.PosY;
                // Guard against unplugged monitor
                WinPoint centerPx = ScreenDpi.DipToPx(_companion, _companion.Left + _companion.Width * 0.5, _companion.Top + _companion.Height * 0.5);
                Rect wa = ScreenDpi.GetWorkAreaDip(_companion, centerPx);
                if (!wa.IntersectsWith(new Rect(_companion.Left, _companion.Top, _companion.Width, _companion.Height)))
                    ResetToBottomRight();
            }
            else
            {
                ResetToBottomRight();
            }
            RepositionOverlays();
        }

        public void ResetToBottomRight()
        {
            Rect wa = ScreenDpi.GetPrimaryWorkAreaDip(_companion);
            _companion.Left = wa.Right - _companion.Width - 18;
            _companion.Top = wa.Bottom - _companion.Height - 16;
            Settings.HasCustomPos = false;
            SaveSettings();
            RepositionOverlays();
        }

        private void OnCompanionMoved(WinPoint pt)
        {
            Settings.HasCustomPos = true;
            Settings.PosX = pt.X;
            Settings.PosY = pt.Y;
            SaveSettings();
            RepositionOverlays();
        }

        public void RepositionOverlays()
        {
            Rect compRect = new Rect(_companion.Left, _companion.Top, _companion.Width, _companion.Height);
            WinPoint centerPx = ScreenDpi.DipToPx(_companion, compRect.Left + compRect.Width * 0.5, compRect.Top + compRect.Height * 0.5);
            Rect wa = ScreenDpi.GetWorkAreaDip(_companion, centerPx);
            if (_drawer.IsVisible) _drawer.PositionNear(compRect, wa);
            if (_bubble.IsVisible) _bubble.PositionNear(compRect, wa);
        }

        private void EnsureCompanionVisible()
        {
            if (!Settings.CompanionVisible)
            {
                Settings.CompanionVisible = true;
                SaveSettings();
            }
            if (!_hiddenForFullscreen && !_companion.IsVisible) _companion.Show();
        }

        public void ToggleDrawer()
        {
            if (_drawer.IsVisible)
            {
                _drawer.HideAnimated();
            }
            else
            {
                OpenDrawerAndFocus(null);
            }
        }

        public void OpenDrawerAndFocus(string[] files)
        {
            EnsureCompanionVisible();
            _bubble.Dismiss();
            if (!_drawer.IsVisible)
            {
                RepositionOverlays();
                _drawer.ShowAnimated();
                RepositionOverlays();
            }
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(_drawer).Handle;
            NativeWin.ForceForeground(hwnd);
            _drawer.Activate();
            _drawer.FocusComposerWithFiles(files);
        }

        public void StartScreenSnip()
        {
            if (_snipping) return;
            _snipping = true;
            bool wasDrawerVisible = _drawer.IsVisible;
            _drawer.SuppressBlurHide(true);
            if (wasDrawerVisible) _drawer.Hide();
            _bubble.Dismiss();

            bool finished = false;
            Action<string> finishSnip = delegate(string pngPath)
            {
                if (finished) return;
                finished = true;
                _snipping = false;
                _drawer.SuppressBlurHide(false);
                if (!string.IsNullOrEmpty(pngPath)) OpenDrawerAndFocus(new string[] { pngPath });
                else if (wasDrawerVisible) OpenDrawerAndFocus(null);
            };

            // Yield briefly so DWM finishes removing the drawer before capturing desktop pixels
            _wpfApp.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                try
                {
                    ScreenSnipWindow snip = new ScreenSnipWindow(Themes.Get(Settings.Theme));
                    snip.Captured += delegate(string pngPath) { finishSnip(pngPath); };
                    snip.Cancelled += delegate { finishSnip(null); };
                    snip.Show();
                    snip.Activate();
                }
                catch (Exception ex)
                {
                    Storage.Log("StartScreenSnip error: " + ex.Message);
                    finishSnip(null);
                }
            }));
        }

        public void OpenDrawerWithClipboard()
        {
            EnsureCompanionVisible();
            _bubble.Dismiss();
            if (!_drawer.IsVisible)
            {
                RepositionOverlays();
                _drawer.ShowAnimated();
                RepositionOverlays();
            }
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(_drawer).Handle;
            NativeWin.ForceForeground(hwnd);
            _drawer.Activate();
            _drawer.GrabClipboardIntoComposer();
        }

        public void OpenTask(string taskId)
        {
            EnsureCompanionVisible();
            _bubble.Dismiss();
            if (!_drawer.IsVisible)
            {
                RepositionOverlays();
                _drawer.ShowAnimated();
                RepositionOverlays();
            }
            _drawer.Activate();
            _drawer.OpenTaskDetail(taskId);
        }

        public void ToggleQuietMode()
        {
            Settings.QuietMode = !Settings.QuietMode;
            SaveAndApplyAppearance();
        }

        public void ToggleAlwaysOnTop()
        {
            Settings.AlwaysOnTop = !Settings.AlwaysOnTop;
            SaveAndApplyAppearance();
        }

        public void SaveSettings()
        {
            Storage.SaveSettings(Settings);
        }

        public void SaveTasks()
        {
            Storage.SaveTasks(Tasks);
        }

        public void SaveAndApplyAppearance()
        {
            if (_settingsSaveTimer != null) _settingsSaveTimer.Stop();
            SaveSettings();
            ThemePalette pal = Themes.Get(Settings.Theme);
            _companion.ApplyVisuals(pal, Settings.Persona, Settings.Scale, Settings.IdleOpacity, Settings.AlwaysOnTop);
            _bubble.ApplyTheme(pal, Settings.AlwaysOnTop);
            _drawer.ApplyTheme(pal);
            _drawer.UpdateHeaderStatusIcons();
            RepositionOverlays();
            RefreshMoodAndTray();
            RebuildTrayMenu();
        }

        public void ApplyCompanionLive(double scale, double idleOpacity)
        {
            Settings.Scale = scale;
            Settings.IdleOpacity = idleOpacity;
            _companion.ApplyLiveTransform(scale, idleOpacity);
            RepositionOverlays();
            if (_settingsSaveTimer != null)
            {
                _settingsSaveTimer.Stop();
                _settingsSaveTimer.Start();
            }
        }

        public void ShowTestBubble()
        {
            _companion.TriggerHop();
            ShowBubble("", "TEST NOTIFICATION", "Looking sharp in the corner.",
                "Subtle progress whispers and completion alerts appear right here without stealing focus.",
                "done", Settings.BubbleSeconds);
            SoundFx.Play(Settings.SoundMode, false);
        }

        private void ShowBubble(string taskId, string kicker, string title, string body, string kind, int seconds)
        {
            if (_hiddenForFullscreen || !_companion.IsVisible) return;
            Rect compRect = new Rect(_companion.Left, _companion.Top, _companion.Width, _companion.Height);
            WinPoint centerPx = ScreenDpi.DipToPx(_companion, compRect.Left + compRect.Width * 0.5, compRect.Top + compRect.Height * 0.5);
            Rect wa = ScreenDpi.GetWorkAreaDip(_companion, centerPx);
            _bubble.ShowMessage(taskId, kicker, title, body, kind, seconds, compRect, wa);
        }

        private void ShowOsToast(string taskId, string title, string body, ToolTipIcon icon)
        {
            if (Settings.QuietMode || Settings.OsToastMode == "off") return;
            if (Settings.OsToastMode == "when_closed" && _drawer.IsVisible) return;
            try
            {
                _lastBalloonTaskId = taskId ?? "";
                _tray.ShowBalloonTip(4000, JsonUtil.Truncate(title, 60), JsonUtil.Truncate(body, 220), icon);
            }
            catch { }
        }

        // =========================================================================
        //  TASK ACTIONS
        // =========================================================================
        public TaskItem AssignNewTask(string prompt, string model, string mode, string workDir, List<TaskAttachment> attachments)
        {
            TaskItem t = new TaskItem
            {
                Title = JsonUtil.MakeTitle(string.IsNullOrEmpty(prompt) ? "Analyze attached file(s)" : prompt),
                Prompt = prompt,
                Model = model ?? "",
                Mode = string.IsNullOrEmpty(mode) ? "auto" : mode,
                WorkDir = string.IsNullOrEmpty(workDir) ? Settings.DefaultWorkDir : workDir,
                Attachments = attachments ?? new List<TaskAttachment>()
            };
            t.Turns.Add(new TaskTurn
            {
                Role = "user",
                Text = prompt,
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                Attachments = new List<TaskAttachment>(t.Attachments)
            });

            lock (Tasks) Tasks.Insert(0, t);
            SaveTasks();
            _runner.Enqueue(t, prompt, false);
            RefreshMoodAndTray();

            if (!Settings.QuietMode && Settings.BubbleVerbosity != "off" && !_drawer.IsVisible)
                ShowBubble(t.Id, "TASK ASSIGNED", t.Title, "Working in the background\u2026", "running", 3);

            return t;
        }

        public void SendFollowUp(TaskItem task, string message)
        {
            SendFollowUp(task, message, null, null);
        }

        public void SendFollowUp(TaskItem task, string message, List<TaskAttachment> attachments)
        {
            SendFollowUp(task, message, attachments, null);
        }

        public void SendFollowUp(TaskItem task, string message, List<TaskAttachment> attachments, string modelOverride)
        {
            if (task == null || (string.IsNullOrWhiteSpace(message) && (attachments == null || attachments.Count == 0))) return;
            List<TaskAttachment> turnAtts = attachments != null ? new List<TaskAttachment>(attachments) : new List<TaskAttachment>();
            lock (task)
            {
                if (!string.IsNullOrEmpty(modelOverride))
                    task.Model = GeminiApiClient.NormalizeModel(modelOverride);
                task.Turns.Add(new TaskTurn
                {
                    Role = "user",
                    Text = string.IsNullOrWhiteSpace(message) ? "(attached file)" : message,
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    Attachments = turnAtts
                });
                task.Unread = false;
                task.StreamingText = "";
                task.ResponseText = "";
                task.PendingApproval = null;
            }
            SaveTasks();
            _runner.Enqueue(task, message, true, turnAtts);
            _drawer.RefreshTasksUI();
            RefreshMoodAndTray();
        }

        public TaskItem RetryTaskWithApiBackup(TaskItem task)
        {
            if (task == null) return null;
            return AssignNewTask(task.Prompt, GeminiApiClient.ApiModelId, task.Mode, task.WorkDir, new List<TaskAttachment>(task.Attachments));
        }

        public void RenameTask(string taskId, string newTitle)
        {
            string clean = (newTitle ?? "").Trim();
            if (string.IsNullOrEmpty(clean)) return;
            bool changed = false;
            lock (Tasks)
            {
                TaskItem t = Tasks.FirstOrDefault(delegate(TaskItem x) { return x.Id == taskId; });
                if (t != null && t.Title != clean) { t.Title = clean; changed = true; }
            }
            if (changed)
            {
                SaveTasks();
                _drawer.RefreshTasksUI();
            }
        }

        public void ResolvePermission(TaskItem task, string requestKey, string optionId, bool allowAllForTask)
        {
            _runner.ResolvePermission(task, requestKey, optionId, allowAllForTask);
            RefreshMoodAndTray();
        }

        public string GetAcpStatusSummary()
        {
            return _runner.AcpStatusSummary;
        }

        public List<SlashCommandInfo> GetSlashCommands()
        {
            return _runner.GetSlashCommands();
        }

        public void RetryTask(TaskItem task)
        {
            if (task == null) return;
            AssignNewTask(task.Prompt, task.Model, task.Mode, task.WorkDir, new List<TaskAttachment>(task.Attachments));
            _drawer.RefreshTasksUI();
        }

        public void CancelTask(string taskId)
        {
            _runner.CancelTask(taskId);
        }

        public void DeleteTask(string taskId)
        {
            _runner.CancelTask(taskId);
            lock (Tasks) Tasks.RemoveAll(delegate(TaskItem t) { return t.Id == taskId; });
            SaveTasks();
            _drawer.RefreshTasksUI();
            RefreshMoodAndTray();
        }

        public void ClearFinishedTasks()
        {
            lock (Tasks) Tasks.RemoveAll(delegate(TaskItem t) { return !t.IsActive() && !t.Pinned; });
            SaveTasks();
            _drawer.RefreshTasksUI();
            RefreshMoodAndTray();
        }

        public void MarkTaskRead(string taskId)
        {
            bool changed = false;
            lock (Tasks)
            {
                TaskItem t = Tasks.FirstOrDefault(delegate(TaskItem x) { return x.Id == taskId; });
                if (t != null && t.Unread) { t.Unread = false; changed = true; }
            }
            if (changed)
            {
                SaveTasks();
                RefreshMoodAndTray();
            }
        }

        public TaskItem ImportThreadForFollowUp(SavedConversation conv)
        {
            if (conv == null || !AgyRunner.IsSafeConversationId(conv.Id))
                return null;
            lock (Tasks)
            {
                TaskItem existing = Tasks.FirstOrDefault(delegate(TaskItem x) { return x.ConversationId == conv.Id; });
                if (existing != null) return existing;

                TaskItem t = new TaskItem
                {
                    Title = string.IsNullOrEmpty(conv.Title) ? "Resumed CLI Thread" : JsonUtil.Truncate(conv.Title, 56),
                    Prompt = conv.Title ?? "",
                    Status = "done",
                    ConversationId = conv.Id,
                    WorkDir = Settings.DefaultWorkDir,
                    CurrentActivity = "Imported CLI thread — send a reply below",
                    ResponseText = "Connected to saved CLI thread `" + conv.Id + "` (" + conv.ModifiedText + "). Type a follow-up message below to continue right here."
                };
                Tasks.Insert(0, t);
                SaveTasks();
                return t;
            }
        }

        public void OpenInTerminal(string conversationId, string workDir)
        {
            try
            {
                string agy = AgyRunner.ResolveAgyPath();
                if (string.IsNullOrEmpty(agy)) return;
                string args = string.Format("-r {0}", AgyRunner.QuoteArg(conversationId));
                ProcessStartInfo psi = new ProcessStartInfo(agy, args)
                {
                    UseShellExecute = true
                };
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                    psi.WorkingDirectory = workDir;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                Storage.Log("OpenInTerminal error: " + ex.Message);
            }
        }

        // =========================================================================
        //  RUNNER CALLBACKS
        // =========================================================================
        private void OnRunnerTaskUpdated(TaskItem task)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_drawer.IsVisible)
                {
                    if (task.Status == "running")
                        _drawer.UpdateLiveTaskStream(task);
                    else
                        _drawer.RefreshTasksUI();
                }
                RefreshMoodAndTray();

                // Debounced disk save
                if ((DateTime.UtcNow - _lastSaveTasksAt).TotalSeconds >= 2.0)
                {
                    _lastSaveTasksAt = DateTime.UtcNow;
                    _saveTasksPending = false;
                    SaveTasks();
                }
                else if (!_saveTasksPending)
                {
                    _saveTasksPending = true;
                }
            }));
        }

        private void OnRunnerTaskMilestone(TaskItem task, string activity)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (Settings.QuietMode || _drawer.IsVisible) return;
                string verb = Settings.BubbleVerbosity;
                if (verb != "balanced" && verb != "live") return;

                double minGap = (verb == "live") ? 3.5 : 16.0;
                string key = task.Id + ":" + activity;
                if (key == _lastMilestoneKey) return;
                if ((DateTime.UtcNow - _lastMilestoneBubbleAt).TotalSeconds < minGap) return;

                _lastMilestoneKey = key;
                _lastMilestoneBubbleAt = DateTime.UtcNow;
                ShowBubble(task.Id, "PROGRESS", task.Title, activity, "running", Math.Min(4, Settings.BubbleSeconds));
            }));
        }

        private void OnRunnerTaskPermissionRequested(TaskItem task, PendingPermission perm)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_drawer.IsVisible)
                    _drawer.OpenTaskDetail(task.Id);
                RefreshMoodAndTray();

                if (!Settings.QuietMode)
                {
                    SoundFx.Play(Settings.SoundMode, false);
                    string detail = perm.BypassSandbox ? ("[Host] " + perm.Detail) : perm.Detail;
                    string preview = JsonUtil.Truncate(string.IsNullOrEmpty(detail) ? perm.Title : detail, 120);
                    if (Settings.BubbleVerbosity != "off" && !_drawer.IsVisible)
                        ShowBubble(task.Id, "APPROVAL NEEDED", task.Title, preview, "running", Math.Max(8, Settings.BubbleSeconds));
                    ShowOsToast(task.Id, "AgyDeck \u2014 Approval needed", perm.Title + ": " + preview, ToolTipIcon.Info);
                }
            }));
        }

        private void OnRunnerTaskFinished(TaskItem task, bool ok)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
            {
                SaveTasks();
                _drawer.RefreshTasksUI();
                RefreshMoodAndTray();

                if (!Settings.QuietMode)
                {
                    SoundFx.Play(Settings.SoundMode, !ok);
                    string plainPreview = ok
                        ? JsonUtil.Truncate(MarkdownView.StripMarkdown(task.ResponseText), 140)
                        : JsonUtil.Truncate(task.ErrorMessage, 140);
                    string richPreview = ok
                        ? MarkdownView.ExtractPreviewMarkdown(task.ResponseText, 160)
                        : JsonUtil.Truncate(task.ErrorMessage, 140);
                    string kicker = ok
                        ? "DONE \u00B7 " + JsonUtil.FormatDuration(task.DurationMs).ToUpperInvariant()
                        : "NEEDS ATTENTION";

                    if (Settings.BubbleVerbosity != "off" && !_drawer.IsVisible)
                        ShowBubble(task.Id, kicker, task.Title, richPreview, ok ? "done" : "error", Settings.BubbleSeconds);

                    ShowOsToast(task.Id, (ok ? "AgyDeck \u2014 Done: " : "AgyDeck \u2014 Failed: ") + task.Title,
                        plainPreview, ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
                }

                // Refresh quota quietly after task completion
                RefreshUsageAsync();
            }));
        }

        // =========================================================================
        //  METADATA, TRAY, HOTKEY & FULLSCREEN
        // =========================================================================
        public void RefreshModelsAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<ModelInfo> models = AgyRunner.FetchModels();
                if (models.Count > 0)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        CachedModels = models;
                        _drawer.UpdateModelsList(models);
                    }));
                }
            });
        }

        public void RefreshUsageAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<QuotaEntry> usage = AgyRunner.FetchUsage();
                if (usage.Count > 0)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        CachedUsage = usage;
                        _drawer.UpdateQuotaBadge(usage);
                    }));
                }
            });
        }

        private void RefreshMoodAndTray()
        {
            int running = 0, unreadDone = 0, unreadErr = 0, waitingApproval = 0;
            lock (Tasks)
            {
                for (int i = 0; i < Tasks.Count; i++)
                {
                    TaskItem t = Tasks[i];
                    if (t.PendingApproval != null) waitingApproval++;
                    if (t.IsActive()) running++;
                    else if (t.Unread)
                    {
                        if (t.Status == "failed") unreadErr++;
                        else unreadDone++;
                    }
                }
            }

            CompanionMood mood = CompanionMood.Idle;
            int count = 0;
            if (waitingApproval > 0) { mood = CompanionMood.Error; count = waitingApproval; }
            else if (running > 0) { mood = CompanionMood.Working; count = running; }
            else if (unreadErr > 0) { mood = CompanionMood.Error; count = unreadErr; }
            else if (unreadDone > 0) { mood = CompanionMood.Done; count = unreadDone; }
            else if (Settings.QuietMode) { mood = CompanionMood.Quiet; }

            if (mood != _lastMood || count != _lastBadgeCount)
            {
                _lastMood = mood;
                _lastBadgeCount = count;
                _companion.SetMood(mood, count, false);
            }

            string tip = "AgyDeck";
            if (waitingApproval > 0) tip = string.Format("AgyDeck — {0} approval{1} needed", waitingApproval, waitingApproval == 1 ? "" : "s");
            else if (running > 0) tip = string.Format("AgyDeck — {0} task{1} running", running, running == 1 ? "" : "s");
            else if (unreadErr > 0) tip = string.Format("AgyDeck — {0} failed task{1}", unreadErr, unreadErr == 1 ? "" : "s");
            else if (unreadDone > 0) tip = string.Format("AgyDeck — {0} completed task{1}", unreadDone, unreadDone == 1 ? "" : "s");
            else if (Settings.QuietMode) tip = "AgyDeck — Quiet mode";
            else tip = "AgyDeck — Ready (" + Settings.Hotkey + ")";

            string fullTip = tip + "\nClick to open \u00B7 Drag to move \u00B7 Drop files to assign";
            if (fullTip != _lastCompanionTip)
            {
                _lastCompanionTip = fullTip;
                _companion.SetTooltipText(fullTip);
            }
            string shortTip = JsonUtil.Truncate(tip, 63);
            if (_tray != null && shortTip != _lastTrayText)
            {
                _lastTrayText = shortTip;
                _tray.Text = shortTip;
            }
            UpdateTrayIconBadge(mood);
        }

        private void UpdateTrayIconBadge(CompanionMood mood)
        {
            if (_tray == null || _baseIcon == null) return;
            if (mood == _lastTrayMood) return;
            _lastTrayMood = mood;
            try
            {
                DrawColor dot = DrawColor.Empty;
                if (mood == CompanionMood.Working) dot = DrawColor.FromArgb(42, 100, 143);
                else if (mood == CompanionMood.Done) dot = DrawColor.FromArgb(43, 114, 80);
                else if (mood == CompanionMood.Error) dot = DrawColor.FromArgb(184, 50, 39);
                else if (mood == CompanionMood.Quiet) dot = DrawColor.FromArgb(140, 136, 126);

                if (dot == DrawColor.Empty)
                {
                    // Exact native pixel frame straight from the multi-size ICO (zero resampling!)
                    _tray.Icon = _baseIcon;
                    return;
                }

                int sz = Storage.GetTrayIconSize();
                using (DrawBitmap bmp = new DrawBitmap(sz, sz, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (DrawGraphics g = DrawGraphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(DrawColor.Transparent);
                    using (DrawBitmap hiRes = Storage.LoadEmbeddedAppPng())
                    {
                        if (hiRes != null)
                            g.DrawImage(hiRes, new DrawRectangle(0, 0, sz, sz));
                        else
                            g.DrawIcon(_baseIcon, new DrawRectangle(0, 0, sz, sz));
                    }
                    int dotSz = Math.Max(6, (int)Math.Round(sz * 0.38));
                    int dotX = sz - dotSz - 1;
                    int dotY = 1;
                    using (DrawSolidBrush sb = new DrawSolidBrush(dot))
                    using (DrawPen wp = new DrawPen(DrawColor.White, Math.Max(1.2f, sz * 0.065f)))
                    {
                        g.FillEllipse(sb, dotX, dotY, dotSz, dotSz);
                        g.DrawEllipse(wp, dotX, dotY, dotSz, dotSz);
                    }
                    IntPtr hIcon = bmp.GetHicon();
                    DrawIcon old = _currentTrayIcon;
                    _currentTrayIcon = (DrawIcon)DrawIcon.FromHandle(hIcon).Clone();
                    DestroyIcon(hIcon);
                    _tray.Icon = _currentTrayIcon;
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private void InitTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = _baseIcon ?? DrawSystemIcons.Application;
            _tray.Text = "AgyDeck — Ready";
            _tray.Visible = true;
            _tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(ToggleDrawer));
                }
            };
            _tray.BalloonTipClicked += delegate
            {
                string id = _lastBalloonTaskId;
                _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!string.IsNullOrEmpty(id)) OpenTask(id);
                    else OpenDrawerAndFocus(null);
                }));
            };
            RebuildTrayMenu();
        }

        private void RebuildTrayMenu()
        {
            if (_tray == null) return;
            ContextMenuStrip old = _trayMenu;
            ContextMenuStrip menu = new ContextMenuStrip();

            menu.Items.Add("Assign New Task (" + Settings.Hotkey + ")", null, delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(delegate { OpenDrawerAndFocus(null); })); });
            string capSpec = string.IsNullOrEmpty(Settings.QuickCaptureHotkey) ? "Off" : Settings.QuickCaptureHotkey;
            menu.Items.Add(capSpec == "Off" ? "Capture Screen Region" : ("Capture Screen Region (" + capSpec + ")"), null, delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(StartScreenSnip)); });
            menu.Items.Add("Ask with Clipboard", null, delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(OpenDrawerWithClipboard)); });
            menu.Items.Add(Settings.CompanionVisible ? "Hide Companion" : "Show Companion", null, delegate
            {
                _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Settings.CompanionVisible = !Settings.CompanionVisible;
                    SaveSettings();
                    if (Settings.CompanionVisible) { _companion.Show(); RepositionOverlays(); }
                    else { _companion.Hide(); _bubble.Dismiss(); }
                    RebuildTrayMenu();
                }));
            });
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem quietItem = new ToolStripMenuItem("Quiet / Do Not Disturb");
            quietItem.Checked = Settings.QuietMode;
            quietItem.Click += delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(ToggleQuietMode)); };
            menu.Items.Add(quietItem);

            ToolStripMenuItem pinItem = new ToolStripMenuItem("Always on Top");
            pinItem.Checked = Settings.AlwaysOnTop;
            pinItem.Click += delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(ToggleAlwaysOnTop)); };
            menu.Items.Add(pinItem);

            ToolStripMenuItem themeSub = new ToolStripMenuItem("Theme");
            AddMenuChoice(themeSub, "Paper (Broadsheet)", Settings.Theme == "paper", delegate { Settings.Theme = "paper"; SaveAndApplyAppearance(); });
            AddMenuChoice(themeSub, "Carbon (Dark)", Settings.Theme == "carbon", delegate { Settings.Theme = "carbon"; SaveAndApplyAppearance(); });
            AddMenuChoice(themeSub, "Classic 98 (Memo)", Settings.Theme == "classic98", delegate { Settings.Theme = "classic98"; SaveAndApplyAppearance(); });
            menu.Items.Add(themeSub);

            ToolStripMenuItem personaSub = new ToolStripMenuItem("Companion");
            AddMenuChoice(personaSub, "Clip-98", Settings.Persona == "clip98", delegate { Settings.Persona = "clip98"; SaveAndApplyAppearance(); });
            AddMenuChoice(personaSub, "Agy Spark", Settings.Persona == "spark", delegate { Settings.Persona = "spark"; SaveAndApplyAppearance(); });
            AddMenuChoice(personaSub, "ByteBot", Settings.Persona == "bytebot", delegate { Settings.Persona = "bytebot"; SaveAndApplyAppearance(); });
            AddMenuChoice(personaSub, "Focus Orb", Settings.Persona == "orb", delegate { Settings.Persona = "orb"; SaveAndApplyAppearance(); });
            menu.Items.Add(personaSub);

            menu.Items.Add("Reset to Bottom-Right", null, delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(ResetToBottomRight)); });
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem startItem = new ToolStripMenuItem("Start with Windows");
            startItem.Checked = Settings.StartWithWindows;
            startItem.Click += delegate
            {
                _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Settings.StartWithWindows = !Settings.StartWithWindows;
                    Storage.SetStartWithWindows(Settings.StartWithWindows);
                    SaveSettings();
                    RebuildTrayMenu();
                }));
            };
            menu.Items.Add(startItem);

            menu.Items.Add("Open Data Folder", null, delegate
            {
                try { Process.Start("explorer.exe", StoragePaths.GetDataDir()); } catch { }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit AgyDeck", null, delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(ExitApp)); });

            _trayMenu = menu;
            _tray.ContextMenuStrip = menu;
            if (old != null) old.Dispose();
        }

        private void AddMenuChoice(ToolStripMenuItem parent, string label, bool isChecked, Action onClick)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            item.Checked = isChecked;
            item.Click += delegate { _wpfApp.Dispatcher.BeginInvoke(onClick); };
            parent.DropDownItems.Add(item);
        }

        private void ShowContextMenuAtCursor()
        {
            RebuildTrayMenu();
            NativeWin.POINT pt;
            if (NativeWin.GetCursorPos(out pt))
                _trayMenu.Show(new DrawPoint(pt.X, pt.Y));
        }

        public void RegisterGlobalHotkey()
        {
            if (_hotkey == null) return;
            bool ok = _hotkey.Register(Settings.Hotkey);
            if (!ok && Settings.Hotkey != "Off")
                Storage.Log("Could not register hotkey: " + Settings.Hotkey);
            bool okCap = _hotkey.RegisterCapture(Settings.QuickCaptureHotkey);
            if (!okCap && Settings.QuickCaptureHotkey != "Off")
                Storage.Log("Could not register capture hotkey: " + Settings.QuickCaptureHotkey);
            RefreshMoodAndTray();
        }

        private void InitHotkey()
        {
            _hotkey = new HotkeySink();
            _hotkey.HotkeyPressed += delegate
            {
                _wpfApp.Dispatcher.BeginInvoke(new Action(ToggleDrawer));
            };
            _hotkey.CaptureHotkeyPressed += delegate
            {
                _wpfApp.Dispatcher.BeginInvoke(new Action(StartScreenSnip));
            };
            RegisterGlobalHotkey();
        }

        private void OnFullscreenCheckTick(object sender, EventArgs e)
        {
            if (_saveTasksPending)
            {
                _saveTasksPending = false;
                _lastSaveTasksAt = DateTime.UtcNow;
                SaveTasks();
            }

            if (!Settings.AutoHideFullscreen)
            {
                if (_hiddenForFullscreen)
                {
                    _hiddenForFullscreen = false;
                    if (Settings.CompanionVisible) _companion.Show();
                }
                return;
            }

            bool fs = NativeWin.IsFullscreenAppActive();
            if (fs && !_hiddenForFullscreen)
            {
                _hiddenForFullscreen = true;
                _companion.Hide();
                _bubble.Dismiss();
            }
            else if (!fs && _hiddenForFullscreen)
            {
                _hiddenForFullscreen = false;
                if (Settings.CompanionVisible) _companion.Show();
            }
        }

        public void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                if (_usageTimer != null) _usageTimer.Stop();
                if (_fsTimer != null) _fsTimer.Stop();
                if (_settingsSaveTimer != null) _settingsSaveTimer.Stop();
                if (_hotkey != null) _hotkey.Dispose();
                _runner.Shutdown();
                SaveSettings();
                SaveTasks();
                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                }
                if (_currentTrayIcon != null) _currentTrayIcon.Dispose();
                if (_baseIcon != null) _baseIcon.Dispose();
                if (_wakeHandle != null) _wakeHandle.Dispose();
            }
            catch { }
            _wpfApp.Shutdown();
        }
    }

    public static class Program
    {
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);

        [STAThread]
        public static void Main(string[] args)
        {
            try { SetCurrentProcessExplicitAppUserModelID("com.deck.agydeck"); } catch { }
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\AgyDeck_SingleInstance_v1", out createdNew))
            {
                EventWaitHandle wakeHandle = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AgyDeck_WakeEvent_v1");
                if (!createdNew)
                {
                    try { wakeHandle.Set(); } catch { }
                    return;
                }

                bool startMinimized = args != null && args.Any(delegate(string a)
                {
                    return string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase);
                });

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                RenderPerf.ConfigureHighRefreshRate();

                AppController controller = new AppController(app, startMinimized, wakeHandle);
                app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    Storage.Log("Unhandled UI error: " + e.Exception);
                    e.Handled = true;
                };
                app.Startup += delegate { controller.Start(); };
                app.Run();
            }
        }
    }
}
