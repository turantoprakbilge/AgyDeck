#!/usr/bin/env python3
"""AgyDeck for Linux — Floating Antigravity companion & quick task deck (GTK3 + Cairo)."""

import io
import json
import math
import os
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
import uuid

import cairo
import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
gi.require_version("GdkPixbuf", "2.0")
from gi.repository import Gdk, GdkPixbuf, GLib, Gtk, Pango

try:
    gi.require_version("AyatanaAppIndicator3", "0.1")
    from gi.repository import AyatanaAppIndicator3

    HAS_INDICATOR = True
except (ImportError, ValueError):
    HAS_INDICATOR = False


SCRIPT_DIR = pathlib.Path(__file__).resolve().parent
ICON_PATH = SCRIPT_DIR.parent / "agydeck-256.png"
CONFIG_DIR = pathlib.Path.home() / ".config" / "AgyDeck"
SETTINGS_FILE = CONFIG_DIR / "settings.json"
TASKS_FILE = CONFIG_DIR / "tasks.json"
SECRET_FILE = CONFIG_DIR / ".gemini_key"
AUTOSTART_FILE = pathlib.Path.home() / ".config" / "autostart" / "com.turantoprak.agydeck.desktop"
LAUNCHER_PATH = pathlib.Path.home() / ".local" / "bin" / "agydeck"
IS_SMOKE = "--smoke-test" in sys.argv

PERSONAS = ["Clip-98", "Agy Spark", "ByteBot", "Focus Orb"]
THEMES = {
    "Paper": {"bg": "#f2eee4", "surface": "#faf7f0", "ink": "#151412", "accent": "#ff4d1c"},
    "Carbon": {"bg": "#0e0e0d", "surface": "#181816", "ink": "#f4f1ea", "accent": "#ff4d1c"},
    "Classic 98": {"bg": "#c0c0c0", "surface": "#f5f5f0", "ink": "#000000", "accent": "#000080"},
}
MODELS = ["gemini-helium-low", "gemini-helium-medium", "gemini-4-hydrogen-low", "gemini-api:gemini-4-helium"]
MODES = ["plan", "accept-edits", "auto"]


def ensure_config():
    CONFIG_DIR.mkdir(parents=True, exist_ok=True)


def load_settings():
    ensure_config()
    defaults = {
        "persona": "Agy Spark",
        "theme": "Paper",
        "alwaysOnTop": True,
        "quietMode": False,
        "defaultModel": "gemini-helium-low",
        "defaultMode": "plan",
        "defaultCwd": str(pathlib.Path.home()),
        "windowX": None,
        "windowY": None,
    }
    try:
        loaded = json.loads(SETTINGS_FILE.read_text(encoding="utf-8"))
        if isinstance(loaded, dict):
            defaults.update(loaded)
    except (OSError, ValueError):
        pass
    return defaults


def save_settings(cfg):
    ensure_config()
    SETTINGS_FILE.write_text(json.dumps(cfg, indent=2), encoding="utf-8")


def load_tasks():
    ensure_config()
    try:
        data = json.loads(TASKS_FILE.read_text(encoding="utf-8"))
        return data if isinstance(data, list) else []
    except (OSError, ValueError):
        return []


def save_tasks(items):
    ensure_config()
    TASKS_FILE.write_text(json.dumps(items[:50], indent=2), encoding="utf-8")


def read_api_key():
    env_key = os.environ.get("GEMINI_API_KEY", "").strip()
    if env_key:
        return env_key
    try:
        v = SECRET_FILE.read_text(encoding="utf-8").strip()
        if v:
            return v
    except OSError:
        pass
    try:
        shared = pathlib.Path.home() / ".deckapps" / "ai-vault.json"
        if shared.exists():
            data = json.loads(shared.read_text(encoding="utf-8"))
            vk = str(data.get("geminiApiKey") or "").strip()
            if vk:
                return vk
    except (OSError, ValueError):
        pass
    return ""


def save_api_key(val):
    ensure_config()
    v = val.strip()
    if not v:
        if SECRET_FILE.exists():
            SECRET_FILE.unlink()
        return
    SECRET_FILE.write_text(v, encoding="utf-8")
    os.chmod(SECRET_FILE, 0o600)


def resolve_agy():
    home = pathlib.Path.home()
    for c in (home / ".local" / "bin" / "agy", pathlib.Path("/usr/local/bin/agy")):
        if c.is_file() and os.access(c, os.X_OK):
            return str(c)
    return shutil.which("agy")


def notify_desktop(title, body):
    if shutil.which("notify-send"):
        try:
            subprocess.Popen(["notify-send", "--app-name=AgyDeck", title[:120], body[:260]],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except OSError:
            pass


class MascotWidget(Gtk.EventBox):
    def __init__(self, app):
        super().__init__()
        self.app = app
        self.set_visible_window(False)
        self.set_size_request(92, 92)
        self.image = Gtk.Image()
        self.image.set_size_request(92, 92)
        self.add(self.image)
        self.eye_x = 0.0
        self.eye_y = 0.0
        self.blinking = False
        self.ring_phase = 0.0
        self._last_render_key = None
        self._drag_start = None
        self._win_start = None
        self._dragged = False

        self.add_events(
            Gdk.EventMask.BUTTON_PRESS_MASK
            | Gdk.EventMask.BUTTON_RELEASE_MASK
            | Gdk.EventMask.POINTER_MOTION_MASK
        )
        self.drag_dest_set(Gtk.DestDefaults.ALL, [], Gdk.DragAction.COPY)
        self.drag_dest_add_uri_targets()
        self.connect("button-press-event", self._on_press)
        self.connect("motion-notify-event", self._on_motion)
        self.connect("button-release-event", self._on_release)
        self.connect("drag-data-received", self._on_drop)
        self.redraw_mascot(force=True)

    def _on_press(self, _w, ev):
        if ev.button == 1:
            self._drag_start = (ev.x_root, ev.y_root)
            self._win_start = self.app.companion.get_position()
            self._dragged = False
        elif ev.button == 3:
            self.app.show_context_menu(ev)
        return True

    def _on_motion(self, _w, ev):
        if self._drag_start and self._win_start:
            dx = ev.x_root - self._drag_start[0]
            dy = ev.y_root - self._drag_start[1]
            if math.hypot(dx, dy) > 4:
                self._dragged = True
            if self._dragged:
                nx = int(self._win_start[0] + dx)
                ny = int(self._win_start[1] + dy)
                self.app.companion.move(nx, ny)
                self.app.settings["windowX"] = nx
                self.app.settings["windowY"] = ny
                self.app.reposition_bubble()
        return True

    def _on_release(self, _w, ev):
        if ev.button == 1:
            if self._dragged:
                save_settings(self.app.settings)
            else:
                self.app.toggle_drawer()
            self._drag_start = None
        return True

    def _on_drop(self, _w, _ctx, _x, _y, data, _info, _time):
        uris = data.get_uris()
        paths = []
        for u in uris:
            if u.startswith("file://"):
                from urllib.parse import unquote, urlparse
                paths.append(unquote(urlparse(u).path))
        if paths:
            self.app.add_attachments(paths)
            self.app.open_drawer()

    def queue_draw(self):
        self.redraw_mascot()

    def redraw_mascot(self, force=False):
        w, h = 92, 92
        working = len(self.app.running_procs)
        quiet = bool(self.app.settings.get("quietMode"))
        persona = self.app.settings.get("persona", "Agy Spark")
        key = (
            persona,
            working,
            quiet,
            self.blinking,
            round(self.eye_x, 2),
            round(self.eye_y, 2),
            round(self.ring_phase, 2) if working else 0.0,
        )
        if not force and key == self._last_render_key:
            return
        self._last_render_key = key

        surface = cairo.ImageSurface(cairo.FORMAT_ARGB32, w, h)
        cr = cairo.Context(surface)
        cx, cy = w / 2.0, h / 2.0
        r = min(w, h) * 0.34

        # Working progress ring
        if working > 0:
            start = self.ring_phase * 2.0 * math.pi
            cr.set_line_width(3.5)
            cr.set_line_cap(cairo.LINE_CAP_ROUND)
            cr.set_source_rgba(1.0, 0.30, 0.11, 1.0)
            cr.arc(cx, cy, r + 8, start, start + math.pi * 1.33)
            cr.stroke()

        # Body colors
        palette = {
            "Clip-98": (0.88, 0.88, 0.84, 0.96),
            "Agy Spark": (0.08, 0.08, 0.075, 0.96),
            "ByteBot": (0.16, 0.24, 0.36, 0.96),
            "Focus Orb": (0.96, 0.94, 0.90, 0.96),
        }
        cr.set_source_rgba(*palette.get(persona, palette["Agy Spark"]))
        if persona == "ByteBot":
            x, y, bw, bh, rad = cx - r, cy - r, r * 2, r * 2, 14
            cr.new_sub_path()
            cr.arc(x + bw - rad, y + rad, rad, -math.pi / 2, 0)
            cr.arc(x + bw - rad, y + bh - rad, rad, 0, math.pi / 2)
            cr.arc(x + rad, y + bh - rad, rad, math.pi / 2, math.pi)
            cr.arc(x + rad, y + rad, rad, math.pi, 3 * math.pi / 2)
            cr.close_path()
        else:
            cr.arc(cx, cy, r, 0, 2 * math.pi)
        cr.fill_preserve()
        cr.set_source_rgba(1.0, 0.30, 0.11, 0.4 if quiet else 0.95)
        cr.set_line_width(2.5)
        cr.stroke()

        # Eyes
        eye_y = cy - 2
        eye_sep = 10
        eye_w = 10
        eye_h = 2 if (self.blinking or quiet) else 12
        sclera = (1, 1, 1, 1) if persona in ("Agy Spark", "ByteBot") else (0, 0, 0, 1)
        for sign in (-1, 1):
            ex = cx + sign * eye_sep
            cr.save()
            cr.translate(ex, eye_y)
            cr.scale(eye_w / 2.0, eye_h / 2.0)
            cr.arc(0, 0, 1.0, 0, 2 * math.pi)
            cr.restore()
            cr.set_source_rgba(*sclera)
            cr.fill()
            if not self.blinking and not quiet:
                px = ex + max(-2.2, min(2.2, self.eye_x * 2.2))
                py = eye_y + max(-2.2, min(2.2, self.eye_y * 2.2))
                cr.arc(px, py, 2.3, 0, 2 * math.pi)
                cr.set_source_rgba(1.0, 0.30, 0.11, 1.0)
                cr.fill()

        # Badge count
        if working > 0:
            bx, by = cx + r - 3, cy - r + 3
            cr.arc(bx, by, 10, 0, 2 * math.pi)
            cr.set_source_rgba(1.0, 0.30, 0.11, 1.0)
            cr.fill()
            cr.set_source_rgba(1, 1, 1, 1)
            cr.select_font_face("monospace", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
            cr.set_font_size(10.5)
            txt = str(working)
            ext = cr.text_extents(txt)
            cr.move_to(bx - ext.width / 2 - ext.x_bearing, by - ext.height / 2 - ext.y_bearing)
            cr.show_text(txt)

        buf = io.BytesIO()
        surface.write_to_png(buf)
        loader = GdkPixbuf.PixbufLoader.new_with_type("png")
        loader.write(buf.getvalue())
        loader.close()
        self.image.set_from_pixbuf(loader.get_pixbuf())


class AgyDeckApp:
    def __init__(self):
        self.settings = load_settings()
        self.tasks = load_tasks()
        self.running_procs = {}
        self.attachments = []
        self.companion = None
        self.mascot = None
        self.bubble = None
        self.bubble_label = None
        self.bubble_timer = None
        self.drawer = None
        self.indicator = None
        self.css_provider = Gtk.CssProvider()

    def build(self):
        self._build_companion()
        self._build_bubble()
        self._build_drawer()
        if HAS_INDICATOR:
            self._build_tray()
        self.apply_theme()

        GLib.timeout_add(250, self._tick_idle)
        GLib.timeout_add(60, self._tick_anim)
        self.companion.show_all()
        self.show_bubble("Ready · Click mascot to open", 3500)

    def _enable_rgba(self, win):
        screen = win.get_screen()
        visual = screen.get_rgba_visual()
        if visual and screen.is_composited():
            win.set_visual(visual)
        win.set_app_paintable(True)

    def _build_companion(self):
        win = Gtk.Window(type=Gtk.WindowType.TOPLEVEL)
        win.set_title("AgyDeck Mascot")
        win.set_decorated(False)
        win.set_skip_taskbar_hint(True)
        win.set_skip_pager_hint(True)
        win.set_keep_above(bool(self.settings.get("alwaysOnTop", True)))
        win.set_default_size(92, 92)
        win.set_resizable(False)
        win.set_accept_focus(False)
        win.stick()
        self._enable_rgba(win)

        disp = Gdk.Display.get_default()
        mon = disp.get_primary_monitor() or disp.get_monitor(0)
        geom = mon.get_geometry()
        ox = self.settings.get("windowX")
        oy = self.settings.get("windowY")
        if ox is None or oy is None:
            ox = geom.x + geom.width - 116
            oy = geom.y + geom.height - 136
        win.move(int(ox), int(oy))

        self.mascot = MascotWidget(self)
        win.add(self.mascot)
        self.companion = win

    def _build_bubble(self):
        win = Gtk.Window(type=Gtk.WindowType.POPUP)
        win.set_decorated(False)
        win.set_skip_taskbar_hint(True)
        win.set_keep_above(True)
        win.set_accept_focus(False)
        self._enable_rgba(win)
        frame = Gtk.Frame()
        frame.get_style_context().add_class("agy-bubble")
        lbl = Gtk.Label(label="")
        lbl.set_line_wrap(True)
        lbl.set_max_width_chars(30)
        lbl.set_margin_start(10)
        lbl.set_margin_end(10)
        lbl.set_margin_top(8)
        lbl.set_margin_bottom(8)
        frame.add(lbl)
        win.add(frame)
        self.bubble = win
        self.bubble_label = lbl

    def reposition_bubble(self):
        x, y = self.companion.get_position()
        self.bubble.move(max(12, x - 235), max(12, y + 20))

    def show_bubble(self, text, ms=4000):
        if self.settings.get("quietMode"):
            return
        if self.bubble_timer:
            GLib.source_remove(self.bubble_timer)
            self.bubble_timer = None
        self.bubble_label.set_text(text)
        self.reposition_bubble()
        self.bubble.show_all()
        self.bubble_timer = GLib.timeout_add(ms, self._hide_bubble)

    def _hide_bubble(self):
        self.bubble.hide()
        self.bubble_timer = None
        return False

    def _build_drawer(self):
        win = Gtk.Window(title="AgyDeck — Antigravity Companion")
        win.set_default_size(680, 560)
        win.set_size_request(520, 420)
        win.set_position(Gtk.WindowPosition.CENTER)
        if ICON_PATH.exists():
            try:
                win.set_icon_from_file(str(ICON_PATH))
            except Exception:
                pass
        win.connect("delete-event", lambda w, _e: (w.hide(), True)[1])

        nb = Gtk.Notebook()
        nb.set_margin_start(8)
        nb.set_margin_end(8)
        nb.set_margin_top(8)
        nb.set_margin_bottom(8)

        # Tasks tab
        tasks_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        tasks_box.set_border_width(12)
        self.prompt_entry = Gtk.Entry()
        self.prompt_entry.set_placeholder_text("Assign a task to Antigravity (agy) or Gemini API…")
        self.prompt_entry.connect("activate", lambda *_: self.run_task())
        tasks_box.pack_start(self.prompt_entry, False, False, 0)

        bar = Gtk.Box(spacing=6)
        self.model_combo = Gtk.ComboBoxText()
        for m in MODELS:
            self.model_combo.append_text(m)
        self.model_combo.set_active(MODELS.index(self.settings["defaultModel"]) if self.settings["defaultModel"] in MODELS else 0)
        self.mode_combo = Gtk.ComboBoxText()
        for md in MODES:
            self.mode_combo.append_text(md)
        self.mode_combo.set_active(MODES.index(self.settings["defaultMode"]) if self.settings["defaultMode"] in MODES else 0)
        attach_btn = Gtk.Button(label="Attach…")
        attach_btn.connect("clicked", lambda *_: self.pick_attachments())
        paste_btn = Gtk.Button(label="Paste Img")
        paste_btn.connect("clicked", lambda *_: self.paste_clipboard_image())
        folder_btn = Gtk.Button(label="Folder…")
        folder_btn.connect("clicked", lambda *_: self.pick_folder())
        self.cancel_btn = Gtk.Button(label="Cancel")
        self.cancel_btn.set_sensitive(False)
        self.cancel_btn.connect("clicked", lambda *_: self.cancel_running())
        run_btn = Gtk.Button(label="Run Task")
        run_btn.get_style_context().add_class("suggested-action")
        run_btn.connect("clicked", lambda *_: self.run_task())
        for w in (self.model_combo, self.mode_combo, attach_btn, paste_btn, folder_btn, self.cancel_btn, run_btn):
            bar.pack_start(w, False, False, 0)
        tasks_box.pack_start(bar, False, False, 0)

        meta_row = Gtk.Box(spacing=8)
        self.attach_label = Gtk.Label(label="No attachments")
        self.attach_label.set_xalign(0)
        copy_btn = Gtk.Button(label="Copy Reply")
        copy_btn.connect("clicked", lambda *_: self.copy_output())
        self.history_combo = Gtk.ComboBoxText()
        self.history_combo.append_text("History…")
        self.history_combo.set_active(0)
        self.history_combo.connect("changed", lambda *_: self._show_history_item())
        self._refresh_history_combo()
        meta_row.pack_start(self.attach_label, True, True, 0)
        meta_row.pack_start(self.history_combo, False, False, 0)
        meta_row.pack_start(copy_btn, False, False, 0)
        tasks_box.pack_start(meta_row, False, False, 0)

        self.output_view = Gtk.TextView()
        self.output_view.set_editable(False)
        self.output_view.set_wrap_mode(Gtk.WrapMode.WORD_CHAR)
        self.output_view.set_monospace(True)
        agy_loc = resolve_agy()
        self.output_view.get_buffer().set_text(
            f"AgyDeck ready.\nagy detected: {agy_loc or 'not found (set GEMINI_API_KEY in Settings as backup)'}\n"
            f"Working directory: {self.settings['defaultCwd']}"
        )
        out_scroll = Gtk.ScrolledWindow()
        out_scroll.add(self.output_view)
        tasks_box.pack_start(out_scroll, True, True, 0)
        nb.append_page(tasks_box, Gtk.Label(label="Tasks"))
        if agy_loc:
            threading.Thread(target=self._refresh_models_async, daemon=True).start()

        # Threads tab
        th_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        th_box.set_border_width(12)
        th_bar = Gtk.Box(spacing=8)
        th_btn = Gtk.Button(label="Refresh Conversations")
        th_btn.connect("clicked", lambda *_: self.load_threads())
        self.resume_entry = Gtk.Entry()
        self.resume_entry.set_placeholder_text("Conversation ID to resume (optional)…")
        cont_btn = Gtk.Button(label="Continue Last")
        cont_btn.connect("clicked", lambda *_: self.set_resume_id("CONTINUE_LAST"))
        use_btn = Gtk.Button(label="Use ID in Tasks")
        use_btn.connect("clicked", lambda *_: self.set_resume_id(self.resume_entry.get_text().strip()))
        th_bar.pack_start(th_btn, False, False, 0)
        th_bar.pack_start(self.resume_entry, True, True, 0)
        th_bar.pack_start(use_btn, False, False, 0)
        th_bar.pack_start(cont_btn, False, False, 0)
        self.threads_view = Gtk.TextView()
        self.threads_view.set_editable(False)
        self.threads_view.set_monospace(True)
        th_scroll = Gtk.ScrolledWindow()
        th_scroll.add(self.threads_view)
        th_box.pack_start(th_bar, False, False, 0)
        th_box.pack_start(th_scroll, True, True, 0)
        nb.append_page(th_box, Gtk.Label(label="Threads"))

        # Quota tab
        q_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        q_box.set_border_width(12)
        q_btn = Gtk.Button(label="Refresh Quota (agy usage)")
        q_btn.set_halign(Gtk.Align.START)
        q_btn.connect("clicked", lambda *_: self.load_quota())
        self.quota_view = Gtk.TextView()
        self.quota_view.set_editable(False)
        self.quota_view.set_monospace(True)
        q_scroll = Gtk.ScrolledWindow()
        q_scroll.add(self.quota_view)
        q_box.pack_start(q_btn, False, False, 0)
        q_box.pack_start(q_scroll, True, True, 0)
        nb.append_page(q_box, Gtk.Label(label="Quota"))

        # Settings tab
        s_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
        s_box.set_border_width(18)
        p_row = Gtk.Box(spacing=10)
        p_row.pack_start(Gtk.Label(label="Persona:"), False, False, 0)
        self.persona_combo = Gtk.ComboBoxText()
        for p in PERSONAS:
            self.persona_combo.append_text(p)
        self.persona_combo.set_active(PERSONAS.index(self.settings["persona"]) if self.settings["persona"] in PERSONAS else 1)
        self.persona_combo.connect("changed", lambda *_: self._settings_changed())
        p_row.pack_start(self.persona_combo, False, False, 0)

        t_row = Gtk.Box(spacing=10)
        t_row.pack_start(Gtk.Label(label="Theme:"), False, False, 0)
        self.theme_combo = Gtk.ComboBoxText()
        theme_names = list(THEMES.keys())
        for tn in theme_names:
            self.theme_combo.append_text(tn)
        self.theme_combo.set_active(theme_names.index(self.settings["theme"]) if self.settings["theme"] in theme_names else 0)
        self.theme_combo.connect("changed", lambda *_: self._settings_changed())
        t_row.pack_start(self.theme_combo, False, False, 0)

        quiet_btn = Gtk.CheckButton(label="Quiet / Do Not Disturb mode")
        quiet_btn.set_active(bool(self.settings.get("quietMode")))
        quiet_btn.connect("toggled", lambda w: self._set_quiet(w.get_active()))

        ontop_btn = Gtk.CheckButton(label="Always keep mascot on top")
        ontop_btn.set_active(bool(self.settings.get("alwaysOnTop", True)))
        ontop_btn.connect("toggled", lambda w: self._set_ontop(w.get_active()))

        key_btn = Gtk.Button(label="Set Gemini API Key (~/.config/AgyDeck/.gemini_key)…")
        key_btn.set_halign(Gtk.Align.START)
        key_btn.connect("clicked", lambda *_: self.set_api_key_dialog())

        login_btn = Gtk.Button(label="Toggle Start at Login (XDG Autostart)")
        login_btn.set_halign(Gtk.Align.START)
        login_btn.connect("clicked", lambda *_: self.toggle_autostart())

        for item in (p_row, t_row, quiet_btn, ontop_btn, key_btn, login_btn):
            s_box.pack_start(item, False, False, 0)
        nb.append_page(s_box, Gtk.Label(label="Settings"))

        win.add(nb)
        self.drawer = win

    def _build_tray(self):
        icon_name = str(ICON_PATH) if ICON_PATH.exists() else "dialog-information"
        self.indicator = AyatanaAppIndicator3.Indicator.new(
            "agydeck-linux",
            icon_name,
            AyatanaAppIndicator3.IndicatorCategory.APPLICATION_STATUS,
        )
        self.indicator.set_status(AyatanaAppIndicator3.IndicatorStatus.ACTIVE)
        menu = Gtk.Menu()
        open_item = Gtk.MenuItem(label="Open Drawer")
        open_item.connect("activate", lambda *_: self.toggle_drawer())
        comp_item = Gtk.MenuItem(label="Show / Hide Mascot")
        comp_item.connect("activate", lambda *_: self.toggle_companion())
        quiet_item = Gtk.MenuItem(label="Toggle Quiet Mode")
        quiet_item.connect("activate", lambda *_: self._set_quiet(not self.settings.get("quietMode")))
        quit_item = Gtk.MenuItem(label="Quit AgyDeck")
        quit_item.connect("activate", lambda *_: self.quit())
        for item in (open_item, comp_item, quiet_item, Gtk.SeparatorMenuItem(), quit_item):
            menu.append(item)
        menu.show_all()
        self.indicator.set_menu(menu)

    def show_context_menu(self, ev):
        menu = Gtk.Menu()
        open_item = Gtk.MenuItem(label="Open Drawer")
        open_item.connect("activate", lambda *_: self.open_drawer())
        hide_item = Gtk.MenuItem(label="Hide Mascot")
        hide_item.connect("activate", lambda *_: self.companion.hide())
        quit_item = Gtk.MenuItem(label="Quit AgyDeck")
        quit_item.connect("activate", lambda *_: self.quit())
        for item in (open_item, hide_item, Gtk.SeparatorMenuItem(), quit_item):
            menu.append(item)
        menu.show_all()
        menu.popup_at_pointer(ev)

    def apply_theme(self):
        t = THEMES.get(self.settings.get("theme", "Paper"), THEMES["Paper"])
        is_dark = self.settings.get("theme") == "Carbon"
        muted = "#a6a094" if is_dark else "#5a554c"
        border = "rgba(255,255,255,0.16)" if is_dark else "rgba(21,20,18,0.22)"
        css = f"""
        .agy-bubble {{
            background-color: rgba(20, 20, 19, 0.94);
            color: #faf7f0;
            border: 1.5px solid {t['accent']};
            border-radius: 10px;
        }}
        window, notebook, notebook > stack, box {{
            background-color: {t['bg']};
            color: {t['ink']};
        }}
        notebook > header {{
            background-color: {t['bg']};
            border-bottom: 1px solid {border};
        }}
        notebook > header tab {{
            background-color: transparent;
            color: {muted};
            padding: 6px 12px;
        }}
        notebook > header tab label {{
            color: {muted};
            font-weight: 600;
        }}
        notebook > header tab:checked {{
            border-bottom: 2px solid {t['accent']};
        }}
        notebook > header tab:checked label {{
            color: {t['ink']};
        }}
        label {{
            color: {t['ink']};
        }}
        entry {{
            background-color: {t['surface']};
            color: {t['ink']};
            border: 1px solid {border};
            border-radius: 6px;
            padding: 6px 10px;
            caret-color: {t['ink']};
        }}
        entry placeholder {{
            color: {muted};
        }}
        button, combobox button {{
            background-image: none;
            background-color: {t['surface']};
            color: {t['ink']};
            border: 1px solid {border};
            border-radius: 6px;
            padding: 5px 10px;
        }}
        button label, combobox button label, checkbutton label {{
            color: {t['ink']};
        }}
        button:hover, combobox button:hover {{
            border-color: {t['accent']};
        }}
        button.suggested-action {{
            background-image: none;
            background-color: {t['accent']};
            color: #ffffff;
            border-color: {t['accent']};
        }}
        button.suggested-action label {{
            color: #ffffff;
            font-weight: 700;
        }}
        textview, textview text {{
            background-color: {t['surface']};
            color: {t['ink']};
            padding: 8px;
        }}
        scrolledwindow {{
            border: 1px solid {border};
            border-radius: 6px;
        }}
        """
        self.css_provider.load_from_data(css.encode("utf-8"))
        Gtk.StyleContext.add_provider_for_screen(
            Gdk.Screen.get_default(),
            self.css_provider,
            Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION,
        )

    def _tick_idle(self):
        disp = Gdk.Display.get_default()
        seat = disp.get_default_seat()
        ptr = seat.get_pointer() if seat else None
        if ptr and self.companion.get_visible():
            _, px, py = ptr.get_position()
            wx, wy = self.companion.get_position()
            dx = px - (wx + 46)
            dy = py - (wy + 46)
            dist = max(1.0, math.hypot(dx, dy))
            self.mascot.eye_x = dx / dist
            self.mascot.eye_y = dy / dist
            self.mascot.queue_draw()
        return True

    def _tick_anim(self):
        if self.running_procs:
            self.mascot.ring_phase = (self.mascot.ring_phase + 0.03) % 1.0
            self.mascot.queue_draw()
        return True

    def toggle_drawer(self):
        if self.drawer.get_visible():
            self.drawer.hide()
        else:
            self.open_drawer()

    def open_drawer(self):
        self.drawer.show_all()
        self.drawer.present()

    def toggle_companion(self):
        if self.companion.get_visible():
            self.companion.hide()
        else:
            self.companion.show_all()

    def _set_quiet(self, val):
        self.settings["quietMode"] = bool(val)
        save_settings(self.settings)
        self.mascot.queue_draw()

    def _set_ontop(self, val):
        self.settings["alwaysOnTop"] = bool(val)
        save_settings(self.settings)
        self.companion.set_keep_above(bool(val))

    def _settings_changed(self):
        p = self.persona_combo.get_active_text()
        t = self.theme_combo.get_active_text()
        if p:
            self.settings["persona"] = p
        if t:
            self.settings["theme"] = t
        save_settings(self.settings)
        self.apply_theme()
        self.mascot.queue_draw()

    def add_attachments(self, paths):
        self.attachments.extend(paths)
        self.attach_label.set_text(f"{len(self.attachments)} file(s) attached")

    def pick_attachments(self):
        dlg = Gtk.FileChooserDialog(
            title="Attach Files",
            parent=self.drawer,
            action=Gtk.FileChooserAction.OPEN,
        )
        dlg.add_buttons(Gtk.STOCK_CANCEL, Gtk.ResponseType.CANCEL, Gtk.STOCK_OPEN, Gtk.ResponseType.OK)
        dlg.set_select_multiple(True)
        if dlg.run() == Gtk.ResponseType.OK:
            self.add_attachments(dlg.get_filenames())
        dlg.destroy()

    def pick_folder(self):
        dlg = Gtk.FileChooserDialog(
            title="Select Working Directory",
            parent=self.drawer,
            action=Gtk.FileChooserAction.SELECT_FOLDER,
        )
        dlg.add_buttons(Gtk.STOCK_CANCEL, Gtk.ResponseType.CANCEL, Gtk.STOCK_OPEN, Gtk.ResponseType.OK)
        if dlg.run() == Gtk.ResponseType.OK:
            folder = dlg.get_filename()
            if folder:
                self.settings["defaultCwd"] = folder
                save_settings(self.settings)
                self.attach_label.set_text(f"CWD: {pathlib.Path(folder).name}")
        dlg.destroy()

    def set_api_key_dialog(self):
        dlg = Gtk.Dialog(title="Gemini API Key", transient_for=self.drawer, flags=0)
        dlg.add_buttons(Gtk.STOCK_CANCEL, Gtk.ResponseType.CANCEL, Gtk.STOCK_SAVE, Gtk.ResponseType.OK)
        box = dlg.get_content_area()
        box.set_spacing(8)
        box.set_border_width(12)
        box.add(Gtk.Label(label="Optional backup when `agy` CLI is unavailable (stored mode 0600):"))
        entry = Gtk.Entry()
        entry.set_visibility(False)
        entry.set_text(read_api_key())
        box.add(entry)
        dlg.show_all()
        if dlg.run() == Gtk.ResponseType.OK:
            save_api_key(entry.get_text())
            self.show_bubble("API key saved", 2500)
        dlg.destroy()

    def toggle_autostart(self):
        if AUTOSTART_FILE.exists():
            AUTOSTART_FILE.unlink()
            self.show_bubble("Start at Login disabled", 2500)
            return
        AUTOSTART_FILE.parent.mkdir(parents=True, exist_ok=True)
        exec_cmd = str(LAUNCHER_PATH) if LAUNCHER_PATH.exists() else f"{sys.executable} {SCRIPT_DIR / 'agydeck.py'}"
        AUTOSTART_FILE.write_text(
            f"[Desktop Entry]\nType=Application\nName=AgyDeck\nComment=Floating companion for Google Antigravity\n"
            f"Exec={exec_cmd}\nIcon=agydeck\nTerminal=false\nCategories=Utility;\n",
            encoding="utf-8",
        )
        self.show_bubble("Start at Login enabled", 2500)

    def _append_output(self, text):
        def do_append():
            buf = self.output_view.get_buffer()
            buf.insert(buf.get_end_iter(), text)
            return False
        GLib.idle_add(do_append)

    def _refresh_models_async(self):
        agy = resolve_agy()
        if not agy:
            return
        try:
            res = subprocess.run([agy, "models"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, timeout=15)
            found = []
            for line in (res.stdout or "").splitlines():
                m = re.match(r"^\s*([a-z0-9][a-z0-9._-]+)\s{2,}", line)
                if m:
                    found.append(m.group(1))
            if not found:
                return
            if "gemini-api:gemini-4-helium" not in found:
                found.append("gemini-api:gemini-4-helium")
            def apply_models():
                cur = self.model_combo.get_active_text() or self.settings["defaultModel"]
                self.model_combo.remove_all()
                for mid in found:
                    self.model_combo.append_text(mid)
                self.model_combo.set_active(found.index(cur) if cur in found else 0)
                return False
            GLib.idle_add(apply_models)
        except Exception:
            pass

    def _refresh_history_combo(self):
        self.history_combo.remove_all()
        self.history_combo.append_text(f"History ({len(self.tasks)})")
        for item in self.tasks[:20]:
            label = (item.get("prompt") or "").replace("\n", " ")[:28]
            self.history_combo.append_text(f"[{item.get('status', '?')}] {label}")
        self.history_combo.set_active(0)

    def _show_history_item(self):
        idx = self.history_combo.get_active()
        if idx is None or idx <= 0 or idx - 1 >= len(self.tasks):
            return
        item = self.tasks[idx - 1]
        self.output_view.get_buffer().set_text(
            f"▸ {item.get('prompt', '')}\n[{item.get('model', '')} · {item.get('mode', '')} · {item.get('durationSec', '?')}s]\n\n{item.get('response', '')}"
        )

    def copy_output(self):
        buf = self.output_view.get_buffer()
        txt = buf.get_text(buf.get_start_iter(), buf.get_end_iter(), False)
        for cmd in (["wl-copy"], ["xclip", "-selection", "clipboard"], ["xsel", "--clipboard", "--input"]):
            if shutil.which(cmd[0]):
                subprocess.run(cmd, input=txt, text=True, timeout=3, check=False)
                self.show_bubble("Copied reply to clipboard", 2000)
                return

    def paste_clipboard_image(self):
        if shutil.which("wl-paste"):
            try:
                res = subprocess.run(["wl-paste", "--type", "image/png"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=3)
                if res.returncode == 0 and res.stdout:
                    out = pathlib.Path(tempfile.gettempdir()) / f"agydeck-clip-{uuid.uuid4().hex[:8]}.png"
                    out.write_bytes(res.stdout)
                    self.add_attachments([str(out)])
                    self.show_bubble("Attached clipboard image", 2200)
                    return
            except Exception:
                pass
        self.show_bubble("No PNG image in clipboard", 2200)

    def set_resume_id(self, cid):
        self.resume_mode = cid if cid else None
        if cid == "CONTINUE_LAST":
            self.attach_label.set_text("Next task will --continue last thread")
        elif cid:
            self.attach_label.set_text(f"Next task resumes: {cid[:12]}…")
        else:
            self.attach_label.set_text("No attachments")

    def cancel_running(self):
        for tid, p in list(self.running_procs.items()):
            if hasattr(p, "terminate"):
                try:
                    p.terminate()
                except OSError:
                    pass
        self.cancel_btn.set_sensitive(False)
        self.attach_label.set_text("Cancelled")

    def _finish_task(self, tid, status_label, bubble_msg, item):
        def do_finish():
            self.running_procs.pop(tid, None)
            self.cancel_btn.set_sensitive(bool(self.running_procs))
            self.tasks.insert(0, item)
            save_tasks(self.tasks)
            self._refresh_history_combo()
            self.attach_label.set_text(status_label)
            self.show_bubble(bubble_msg, 4500)
            notify_desktop("AgyDeck", bubble_msg)
            self.mascot.queue_draw()
            return False
        GLib.idle_add(do_finish)

    def run_task(self):
        prompt = self.prompt_entry.get_text().strip()
        if not prompt:
            return
        model = self.model_combo.get_active_text() or "gemini-helium-low"
        mode = self.mode_combo.get_active_text() or "plan"
        atts = list(self.attachments)
        resume = getattr(self, "resume_mode", None)
        self.resume_mode = None
        self.attachments.clear()
        self.attach_label.set_text("Running…")
        self.cancel_btn.set_sensitive(True)
        self.output_view.get_buffer().set_text(f"▸ {prompt}\n\n")
        tid = str(uuid.uuid4())
        self.running_procs[tid] = True
        self.mascot.queue_draw()
        self.show_bubble("Working on task…", 3000)
        start = time.monotonic()

        if model.startswith("gemini-api:"):
            threading.Thread(target=self._run_gemini_api, args=(tid, prompt, model, mode, start), daemon=True).start()
            return

        agy = resolve_agy()
        if not agy:
            if read_api_key():
                threading.Thread(target=self._run_gemini_api, args=(tid, prompt, model, mode, start), daemon=True).start()
            else:
                self.running_procs.pop(tid, None)
                self.cancel_btn.set_sensitive(False)
                self.output_view.get_buffer().set_text("agy CLI not found. Install Antigravity CLI or set GEMINI_API_KEY in Settings.")
                self.attach_label.set_text("Missing agy CLI")
                self.mascot.queue_draw()
            return

        def worker():
            args = [agy, "--model", model, "--mode", mode, "--disable-slash-commands"]
            if resume == "CONTINUE_LAST":
                args.append("--continue")
            elif resume:
                args.extend(["--conversation", resume])
            for f in atts:
                args.extend(["--add-dir", str(pathlib.Path(f).parent)])
            full_prompt = prompt if not atts else f"{prompt}\n\nAttached files:\n" + "\n".join(atts)
            args.extend(["-p", full_prompt])
            buf = []
            code = 1
            try:
                proc = subprocess.Popen(
                    args,
                    cwd=self.settings["defaultCwd"],
                    stdout=subprocess.PIPE,
                    stderr=subprocess.STDOUT,
                    text=True,
                )
                self.running_procs[tid] = proc
                for line in proc.stdout:
                    buf.append(line)
                    self._append_output(line)
                code = proc.wait()
            except Exception as exc:
                self._append_output(str(exc))
            dur = time.monotonic() - start
            item = {"id": tid, "prompt": prompt, "model": model, "mode": mode, "status": "done" if code == 0 else "error",
                    "response": "".join(buf), "durationSec": round(dur, 1)}
            self._finish_task(tid, f"Done in {dur:.1f}s", "Task complete! Click to view." if code == 0 else "Task ended with error.", item)

        threading.Thread(target=worker, daemon=True).start()

    def _run_gemini_api(self, tid, prompt, model, mode, start):
        key = read_api_key()
        if not key:
            self._append_output("Set GEMINI_API_KEY in Settings first.")
            self._finish_task(tid, "Missing API key", "Set GEMINI_API_KEY first.", {"id": tid, "prompt": prompt, "status": "error"})
            return
        url = "https://generativelanguage.googleapis.com/v1beta/models/gemini-4-helium:generateContent"
        req = urllib.request.Request(
            url,
            data=json.dumps({"contents": [{"role": "user", "parts": [{"text": prompt}]}]}).encode("utf-8"),
            headers={"Content-Type": "application/json", "x-goog-api-key": key},
            method="POST",
        )
        text = ""
        ok = False
        try:
            with urllib.request.urlopen(req, timeout=60) as resp:
                data = json.loads(resp.read().decode("utf-8"))
                parts = data["candidates"][0]["content"]["parts"]
                text = "".join(p.get("text", "") for p in parts)
                ok = True
        except Exception as exc:
            text = f"Gemini API error: {exc}"
        dur = time.monotonic() - start
        self._append_output(text)
        item = {"id": tid, "prompt": prompt, "model": model, "mode": mode, "status": "done" if ok else "error",
                "response": text, "durationSec": round(dur, 1)}
        self._finish_task(tid, f"API done in {dur:.1f}s", "Gemini API reply ready!" if ok else "Gemini API error.", item)

    def load_threads(self):
        agy = resolve_agy()
        if not agy:
            self.threads_view.get_buffer().set_text("agy CLI not found.")
            return
        self.threads_view.get_buffer().set_text("Loading…")
        def work():
            try:
                res = subprocess.run([agy, "conversations", "list", "--limit", "0", "--sort", "age"],
                                     stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=15)
                lines = [l for l in (res.stdout or "").splitlines() if l.strip()]
                txt = "\n".join(reversed(lines)) or "No conversations found."
            except Exception as exc:
                txt = str(exc)
            GLib.idle_add(lambda: (self.threads_view.get_buffer().set_text(txt), False)[1])
        threading.Thread(target=work, daemon=True).start()

    def load_quota(self):
        agy = resolve_agy()
        if not agy:
            self.quota_view.get_buffer().set_text("agy CLI not found.")
            return
        self.quota_view.get_buffer().set_text("Checking…")
        def work():
            try:
                res = subprocess.run([agy, "usage"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=15)
                txt = (res.stdout or "").strip() or "No usage data returned."
            except Exception as exc:
                txt = str(exc)
            GLib.idle_add(lambda: (self.quota_view.get_buffer().set_text(txt), False)[1])
        threading.Thread(target=work, daemon=True).start()

    def quit(self):
        for p in list(self.running_procs.values()):
            if hasattr(p, "terminate"):
                try:
                    p.terminate()
                except OSError:
                    pass
        Gtk.main_quit()


def main():
    if IS_SMOKE:
        cfg = load_settings()
        ok = isinstance(cfg, dict) and ICON_PATH.exists()
        print("AGYDECK_SMOKE_REPORT=" + json.dumps({
            "smokeOk": ok,
            "agyFound": resolve_agy() is not None,
            "indicatorAvailable": HAS_INDICATOR,
            "iconExists": ICON_PATH.exists(),
        }))
        sys.exit(0 if ok else 1)

    app = AgyDeckApp()
    app.build()
    Gtk.main()


if __name__ == "__main__":
    main()
