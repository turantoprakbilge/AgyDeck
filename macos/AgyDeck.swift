import AppKit
import Carbon
import Foundation
import QuartzCore

// MARK: - Models & Persistence

enum Persona: String, CaseIterable, Codable {
    case clip98 = "Clip-98"
    case agySpark = "Agy Spark"
    case byteBot = "ByteBot"
    case focusOrb = "Focus Orb"
}

enum DeckTheme: String, CaseIterable, Codable {
    case paper = "Paper"
    case carbon = "Carbon"
    case classic98 = "Classic 98"
}

struct AppSettings: Codable {
    var persona: Persona = .agySpark
    var theme: DeckTheme = .paper
    var alwaysOnTop: Bool = true
    var quietMode: Bool = false
    var defaultModel: String = "gemini-helium-low"
    var defaultMode: String = "plan"
    var defaultCwd: String = FileManager.default.homeDirectoryForCurrentUser.path
    var windowX: Double? = nil
    var windowY: Double? = nil
}

struct TaskItem: Codable, Identifiable {
    var id: UUID = UUID()
    var prompt: String
    var model: String
    var mode: String
    var cwd: String
    var attachments: [String] = []
    var status: String = "running" // running | done | error | cancelled
    var response: String = ""
    var createdAt: Date = Date()
    var durationSec: Double? = nil
}

enum DeckStore {
    static let home = FileManager.default.homeDirectoryForCurrentUser
    static let appSupport = home.appendingPathComponent("Library/Application Support/AgyDeck", isDirectory: true)
    static let settingsURL = appSupport.appendingPathComponent("settings.json")
    static let tasksURL = appSupport.appendingPathComponent("tasks.json")
    static let launchAgentURL = home.appendingPathComponent("Library/LaunchAgents/com.turantoprak.agydeck.plist")

    static func ensureDir() {
        try? FileManager.default.createDirectory(at: appSupport, withIntermediateDirectories: true)
    }

    static func loadSettings() -> AppSettings {
        ensureDir()
        guard let data = try? Data(contentsOf: settingsURL),
              let s = try? JSONDecoder().decode(AppSettings.self, from: data) else {
            return AppSettings()
        }
        return s
    }

    static func saveSettings(_ s: AppSettings) {
        ensureDir()
        if let data = try? JSONEncoder().encode(s) {
            try? data.write(to: settingsURL)
        }
    }

    static func loadTasks() -> [TaskItem] {
        ensureDir()
        guard let data = try? Data(contentsOf: tasksURL),
              let t = try? JSONDecoder().decode([TaskItem].self, from: data) else {
            return []
        }
        return t
    }

    static func saveTasks(_ items: [TaskItem]) {
        ensureDir()
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        if let data = try? enc.encode(items) {
            try? data.write(to: tasksURL)
        }
    }

    static func resolveAgy() -> String? {
        let candidates = [
            home.appendingPathComponent(".local/bin/agy").path,
            "/opt/homebrew/bin/agy",
            "/usr/local/bin/agy",
            "/Applications/Antigravity.app/Contents/Resources/app/bin/agy"
        ]
        for c in candidates where FileManager.default.isExecutableFile(atPath: c) { return c }
        let envPath = ProcessInfo.processInfo.environment["PATH"] ?? ""
        for dir in envPath.split(separator: ":") {
            let p = "\(dir)/agy"
            if FileManager.default.isExecutableFile(atPath: p) { return p }
        }
        return nil
    }

    static func readKeychain(account: String) -> String {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        p.arguments = ["find-generic-password", "-s", "com.turantoprak.agydeck", "-a", account, "-w"]
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = FileHandle.nullDevice
        try? p.run()
        p.waitUntilExit()
        guard p.terminationStatus == 0 else { return "" }
        return String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    }

    static func saveKeychain(account: String, value: String) {
        let v = value.trimmingCharacters(in: .whitespacesAndNewlines)
        if v.isEmpty {
            let d = Process()
            d.executableURL = URL(fileURLWithPath: "/usr/bin/security")
            d.arguments = ["delete-generic-password", "-s", "com.turantoprak.agydeck", "-a", account]
            d.standardOutput = FileHandle.nullDevice
            d.standardError = FileHandle.nullDevice
            try? d.run()
            d.waitUntilExit()
            return
        }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        p.arguments = ["add-generic-password", "-U", "-s", "com.turantoprak.agydeck", "-a", account, "-w", v]
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        try? p.run()
        p.waitUntilExit()
    }
}

// MARK: - Palette

struct ThemeColors {
    let bg: NSColor
    let surface: NSColor
    let ink: NSColor
    let muted: NSColor
    let border: NSColor
    let accent: NSColor

    static func forTheme(_ t: DeckTheme) -> ThemeColors {
        switch t {
        case .paper:
            return ThemeColors(
                bg: NSColor(srgbRed: 0.95, green: 0.935, blue: 0.90, alpha: 1),
                surface: NSColor(srgbRed: 0.985, green: 0.975, blue: 0.95, alpha: 1),
                ink: NSColor(srgbRed: 0.08, green: 0.075, blue: 0.07, alpha: 1),
                muted: NSColor(srgbRed: 0.37, green: 0.35, blue: 0.31, alpha: 1),
                border: NSColor(srgbRed: 0.08, green: 0.075, blue: 0.07, alpha: 0.16),
                accent: NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: 1)
            )
        case .carbon:
            return ThemeColors(
                bg: NSColor(srgbRed: 0.055, green: 0.055, blue: 0.05, alpha: 1),
                surface: NSColor(srgbRed: 0.095, green: 0.095, blue: 0.085, alpha: 1),
                ink: NSColor(srgbRed: 0.955, green: 0.945, blue: 0.92, alpha: 1),
                muted: NSColor(srgbRed: 0.65, green: 0.625, blue: 0.58, alpha: 1),
                border: NSColor(srgbRed: 1, green: 1, blue: 1, alpha: 0.14),
                accent: NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: 1)
            )
        case .classic98:
            return ThemeColors(
                bg: NSColor(srgbRed: 0.75, green: 0.75, blue: 0.75, alpha: 1),
                surface: NSColor(srgbRed: 0.96, green: 0.96, blue: 0.94, alpha: 1),
                ink: .black,
                muted: NSColor(srgbRed: 0.30, green: 0.30, blue: 0.30, alpha: 1),
                border: NSColor(srgbRed: 0.45, green: 0.45, blue: 0.45, alpha: 1),
                accent: NSColor(srgbRed: 0.0, green: 0.0, blue: 0.50, alpha: 1)
            )
        }
    }
}

// MARK: - Animated Mascot Companion View (Cursor Tracking + Drop Target)

final class MascotView: NSView {
    var persona: Persona = .agySpark { didSet { needsDisplay = true } }
    var workingCount: Int = 0 { didSet { needsDisplay = true } }
    var quietMode: Bool = false { didSet { needsDisplay = true } }
    var eyeOffset: NSPoint = .zero { didSet { needsDisplay = true } }
    var blinking: Bool = false { didSet { needsDisplay = true } }
    var ringPhase: CGFloat = 0 { didSet { needsDisplay = true } }
    var onClick: (() -> Void)?
    var onFilesDropped: (([String]) -> Void)?
    var onDragged: ((NSPoint) -> Void)?

    private var mouseDownScreen: NSPoint?
    private var winStartOrigin: NSPoint?
    private var dragged = false

    override init(frame: NSRect) {
        super.init(frame: frame)
        registerForDraggedTypes([.fileURL])
    }

    required init?(coder: NSCoder) { fatalError() }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        return .copy
    }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        guard let urls = sender.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: nil) as? [URL] else {
            return false
        }
        let paths = urls.map(\.path)
        if !paths.isEmpty { onFilesDropped?(paths) }
        return !paths.isEmpty
    }

    override func mouseDown(with event: NSEvent) {
        mouseDownScreen = NSEvent.mouseLocation
        winStartOrigin = window?.frame.origin
        dragged = false
    }

    override func mouseDragged(with event: NSEvent) {
        guard let start = mouseDownScreen, let origin = winStartOrigin else { return }
        let cur = NSEvent.mouseLocation
        let dx = cur.x - start.x
        let dy = cur.y - start.y
        if hypot(dx, dy) > 4 { dragged = true }
        if dragged {
            let next = NSPoint(x: origin.x + dx, y: origin.y + dy)
            window?.setFrameOrigin(next)
            onDragged?(next)
        }
    }

    override func mouseUp(with event: NSEvent) {
        if !dragged { onClick?() }
        mouseDownScreen = nil
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.clear.setFill()
        dirtyRect.fill()

        let cx = bounds.midX
        let cy = bounds.midY
        let r: CGFloat = min(bounds.width, bounds.height) * 0.34

        // Working ring
        if workingCount > 0 {
            let ring = NSBezierPath()
            let start = ringPhase * 360
            ring.appendArc(withCenter: NSPoint(x: cx, y: cy), radius: r + 8, startAngle: start, endAngle: start + 240, clockwise: false)
            ring.lineWidth = 3.5
            ring.lineCapStyle = .round
            NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: 1).setStroke()
            ring.stroke()
        }

        // Body
        let bodyRect = NSRect(x: cx - r, y: cy - r, width: r * 2, height: r * 2)
        let bodyColor: NSColor
        switch persona {
        case .clip98: bodyColor = NSColor(srgbRed: 0.88, green: 0.88, blue: 0.84, alpha: 0.96)
        case .agySpark: bodyColor = NSColor(srgbRed: 0.08, green: 0.08, blue: 0.075, alpha: 0.96)
        case .byteBot: bodyColor = NSColor(srgbRed: 0.16, green: 0.24, blue: 0.36, alpha: 0.96)
        case .focusOrb: bodyColor = NSColor(srgbRed: 0.96, green: 0.94, blue: 0.90, alpha: 0.96)
        }
        let path: NSBezierPath
        if persona == .byteBot {
            path = NSBezierPath(roundedRect: bodyRect, xRadius: 14, yRadius: 14)
        } else {
            path = NSBezierPath(ovalIn: bodyRect)
        }
        bodyColor.setFill()
        path.fill()
        NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: quietMode ? 0.4 : 0.95).setStroke()
        path.lineWidth = 2.5
        path.stroke()

        // Eyes
        let eyeY = cy + 3
        let eyeSep: CGFloat = 10
        let eyeW: CGFloat = 10
        let eyeH: CGFloat = (blinking || quietMode) ? 2 : 12
        let scleraColor: NSColor = (persona == .agySpark || persona == .byteBot) ? .white : .black
        for sign in [-1.0, 1.0] {
            let ex = cx + CGFloat(sign) * eyeSep
            let er = NSRect(x: ex - eyeW / 2, y: eyeY - eyeH / 2, width: eyeW, height: eyeH)
            scleraColor.setFill()
            NSBezierPath(ovalIn: er).fill()
            if !blinking && !quietMode {
                let px = ex + max(-2.2, min(2.2, eyeOffset.x * 2.2))
                let py = eyeY + max(-2.2, min(2.2, eyeOffset.y * 2.2))
                let pr = NSRect(x: px - 2.3, y: py - 2.3, width: 4.6, height: 4.6)
                NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: 1).setFill()
                NSBezierPath(ovalIn: pr).fill()
            }
        }

        // Badge count
        if workingCount > 0 {
            let br = NSRect(x: cx + r - 12, y: cy + r - 12, width: 20, height: 20)
            NSColor(srgbRed: 1.0, green: 0.30, blue: 0.11, alpha: 1).setFill()
            NSBezierPath(ovalIn: br).fill()
            let str = "\(workingCount)" as NSString
            let attrs: [NSAttributedString.Key: Any] = [
                .font: NSFont.monospacedDigitSystemFont(ofSize: 10.5, weight: .bold),
                .foregroundColor: NSColor.white
            ]
            let sz = str.size(withAttributes: attrs)
            str.draw(at: NSPoint(x: br.midX - sz.width / 2, y: br.midY - sz.height / 2), withAttributes: attrs)
        }
    }
}

// MARK: - App Controller

final class AppDelegate: NSObject, NSApplicationDelegate {
    private var settings = DeckStore.loadSettings()
    private var tasks = DeckStore.loadTasks()
    private var runningProcs: [UUID: Process] = [:]
    private var statusItem: NSStatusItem!
    private var companionWindow: NSPanel!
    private var mascot: MascotView!
    private var bubbleWindow: NSPanel!
    private var bubbleLabel = NSTextField(wrappingLabelWithString: "")
    private var bubbleHideWork: DispatchWorkItem?
    private var bubbleAnimGen: Int = 0
    private var drawerWindow: NSWindow!
    private var drawerAnimGen: Int = 0
    private var idleTimer: Timer?
    private var animTimer: Timer?
    private var lastMouse: NSPoint = .zero
    private var pendingAttachments: [String] = []
    private var hotKeyRef: EventHotKeyRef?
    private let isSmoke = CommandLine.arguments.contains("--smoke-test")

    // Drawer UI
    private var promptField = NSTextField()
    private var outputView = NSTextView()
    private var modelPopup = NSPopUpButton()
    private var modePopup = NSPopUpButton()
    private var attachLabel = NSTextField(labelWithString: "No attachments")
    private var taskListStack = NSStackView()
    private var themePopup = NSPopUpButton()
    private var personaPopup = NSPopUpButton()
    private var tabView = NSTabView()
    private var quotaView = NSTextView()
    private var threadsView = NSTextView()

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildMenus()
        buildCompanion()
        buildBubble()
        buildDrawer()
        registerHotKey()

        if isSmoke {
            print("AGYDECK_SMOKE_REPORT={\"smokeOk\":true,\"agyFound\":\(DeckStore.resolveAgy() != nil)}")
            fflush(stdout)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { NSApp.terminate(nil) }
            return
        }

        idleTimer = Timer.scheduledTimer(withTimeInterval: 0.25, repeats: true) { [weak self] _ in
            self?.tickIdle()
        }
        companionWindow.orderFrontRegardless()
        showBubble("Ready · Click or ⌃⌥Space", autoHideSec: 3.5)
    }

    func applicationWillTerminate(_ notification: Notification) {
        idleTimer?.invalidate()
        animTimer?.invalidate()
        for (_, p) in runningProcs where p.isRunning { p.terminate() }
        if let hk = hotKeyRef { UnregisterEventHotKey(hk) }
    }

    private func buildMenus() {
        let mainMenu = NSMenu()
        let appItem = NSMenuItem()
        mainMenu.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Toggle Drawer", action: #selector(toggleDrawer), keyEquivalent: " ").target = self
        appMenu.addItem(NSMenuItem.separator())
        appMenu.addItem(withTitle: "Quit AgyDeck", action: #selector(quitApp), keyEquivalent: "q").target = self
        appItem.submenu = appMenu

        let editItem = NSMenuItem()
        mainMenu.addItem(editItem)
        let editMenu = NSMenu(title: "Edit")
        editMenu.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editMenu.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = editMenu
        NSApp.mainMenu = mainMenu

        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "sparkles", accessibilityDescription: "AgyDeck")
        statusItem.button?.image?.isTemplate = true
        let m = NSMenu()
        m.addItem(withTitle: "Open Drawer (⌃⌥Space)", action: #selector(toggleDrawer), keyEquivalent: "").target = self
        m.addItem(withTitle: "Show / Hide Companion", action: #selector(toggleCompanion), keyEquivalent: "").target = self
        m.addItem(withTitle: "Toggle Quiet Mode", action: #selector(toggleQuiet), keyEquivalent: "").target = self
        m.addItem(NSMenuItem.separator())
        m.addItem(withTitle: "Quit AgyDeck", action: #selector(quitApp), keyEquivalent: "q").target = self
        statusItem.menu = m
    }

    private func buildCompanion() {
        let vf = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1280, height: 800)
        let size: CGFloat = 92
        let ox = settings.windowX ?? Double(vf.maxX - size - 24)
        let oy = settings.windowY ?? Double(vf.minY + 36)
        companionWindow = NSPanel(
            contentRect: NSRect(x: ox, y: oy, width: size, height: size),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        companionWindow.isOpaque = false
        companionWindow.backgroundColor = .clear
        companionWindow.hasShadow = false
        companionWindow.level = settings.alwaysOnTop ? .floating : .normal
        companionWindow.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        mascot = MascotView(frame: NSRect(x: 0, y: 0, width: size, height: size))
        mascot.persona = settings.persona
        mascot.quietMode = settings.quietMode
        mascot.onClick = { [weak self] in self?.toggleDrawer() }
        mascot.onDragged = { [weak self] pt in
            self?.settings.windowX = Double(pt.x)
            self?.settings.windowY = Double(pt.y)
            DeckStore.saveSettings(self!.settings)
            self?.repositionBubble()
        }
        mascot.onFilesDropped = { [weak self] paths in
            guard let self else { return }
            self.pendingAttachments.append(contentsOf: paths)
            self.attachLabel.stringValue = "\(self.pendingAttachments.count) file(s) attached"
            self.openDrawer()
        }
        companionWindow.contentView = mascot
    }

    private func buildBubble() {
        bubbleWindow = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 240, height: 54),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        bubbleWindow.isOpaque = false
        bubbleWindow.backgroundColor = .clear
        bubbleWindow.level = .floating
        bubbleWindow.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        let box = NSView(frame: NSRect(x: 0, y: 0, width: 240, height: 54))
        box.wantsLayer = true
        box.layer?.backgroundColor = NSColor(srgbRed: 0.08, green: 0.08, blue: 0.075, alpha: 0.94).cgColor
        box.layer?.borderColor = NSColor(srgbRed: 1, green: 0.3, blue: 0.11, alpha: 1).cgColor
        box.layer?.borderWidth = 1.5
        box.layer?.cornerRadius = 10

        bubbleLabel.font = .systemFont(ofSize: 11.5, weight: .medium)
        bubbleLabel.textColor = .white
        bubbleLabel.translatesAutoresizingMaskIntoConstraints = false
        box.addSubview(bubbleLabel)
        NSLayoutConstraint.activate([
            bubbleLabel.leadingAnchor.constraint(equalTo: box.leadingAnchor, constant: 10),
            bubbleLabel.trailingAnchor.constraint(equalTo: box.trailingAnchor, constant: -10),
            bubbleLabel.centerYAnchor.constraint(equalTo: box.centerYAnchor)
        ])
        bubbleWindow.contentView = box
    }

    private func repositionBubble() {
        let cf = companionWindow.frame
        bubbleWindow.setFrameOrigin(NSPoint(x: max(12, cf.minX - 246), y: cf.midY - 27))
    }

    private func showBubble(_ text: String, autoHideSec: TimeInterval = 4.0) {
        if settings.quietMode { return }
        bubbleHideWork?.cancel()
        bubbleAnimGen &+= 1
        let gen = bubbleAnimGen
        bubbleLabel.stringValue = text
        repositionBubble()
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        if reduceMotion {
            bubbleWindow.alphaValue = 1
            bubbleWindow.orderFrontRegardless()
        } else {
            let startAlpha = bubbleWindow.isVisible ? bubbleWindow.alphaValue : 0
            bubbleWindow.alphaValue = startAlpha
            bubbleWindow.orderFrontRegardless()
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.16
                ctx.timingFunction = CAMediaTimingFunction(name: .easeOut)
                bubbleWindow.animator().alphaValue = 1
            }
        }
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.bubbleAnimGen == gen else { return }
            if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
                self.bubbleWindow.orderOut(nil)
                self.bubbleWindow.alphaValue = 1
            } else {
                NSAnimationContext.runAnimationGroup({ ctx in
                    ctx.duration = 0.14
                    self.bubbleWindow.animator().alphaValue = 0
                }, completionHandler: { [weak self] in
                    guard let self, self.bubbleAnimGen == gen else { return }
                    self.bubbleWindow.orderOut(nil)
                    self.bubbleWindow.alphaValue = 1
                })
            }
        }
        bubbleHideWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + autoHideSec, execute: work)
    }

    private func buildDrawer() {
        drawerWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 640, height: 540),
            styleMask: [.titled, .closable, .miniaturizable, .resizable],
            backing: .buffered,
            defer: false
        )
        drawerWindow.title = "AgyDeck — Antigravity Companion"
        drawerWindow.minSize = NSSize(width: 500, height: 420)
        drawerWindow.center()
        drawerWindow.isReleasedWhenClosed = false

        let root = NSView(frame: NSRect(x: 0, y: 0, width: 640, height: 540))
        drawerWindow.contentView = root

        tabView.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(tabView)
        NSLayoutConstraint.activate([
            tabView.topAnchor.constraint(equalTo: root.topAnchor, constant: 8),
            tabView.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 8),
            tabView.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -8),
            tabView.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -8)
        ])

        // Tasks tab
        let tasksItem = NSTabViewItem(identifier: "tasks")
        tasksItem.label = "Tasks"
        let tv = NSView()
        promptField.placeholderString = "Assign a task to Antigravity (agy) or Gemini API…"
        promptField.translatesAutoresizingMaskIntoConstraints = false

        modelPopup.addItems(withTitles: ["gemini-helium-low", "gemini-helium-medium", "gemini-4-hydrogen-low", "gemini-api:gemini-4-helium"])
        modelPopup.selectItem(withTitle: settings.defaultModel)
        modelPopup.translatesAutoresizingMaskIntoConstraints = false

        modePopup.addItems(withTitles: ["plan", "accept-edits", "auto"])
        modePopup.selectItem(withTitle: settings.defaultMode)
        modePopup.translatesAutoresizingMaskIntoConstraints = false

        let attachBtn = NSButton(title: "Attach…", target: self, action: #selector(pickAttachments))
        let folderBtn = NSButton(title: "Folder…", target: self, action: #selector(pickFolder))
        let runBtn = NSButton(title: "Run Task", target: self, action: #selector(runTask))
        runBtn.bezelStyle = .rounded
        runBtn.contentTintColor = NSColor(srgbRed: 1, green: 0.3, blue: 0.11, alpha: 1)

        let bar = NSStackView(views: [modelPopup, modePopup, attachBtn, folderBtn, runBtn])
        bar.spacing = 8
        bar.translatesAutoresizingMaskIntoConstraints = false

        attachLabel.font = .monospacedSystemFont(ofSize: 10.5, weight: .regular)
        attachLabel.textColor = .secondaryLabelColor
        attachLabel.translatesAutoresizingMaskIntoConstraints = false

        let outScroll = NSScrollView()
        outScroll.hasVerticalScroller = true
        outScroll.borderType = .bezelBorder
        outScroll.translatesAutoresizingMaskIntoConstraints = false
        outputView.isEditable = false
        outputView.font = .monospacedSystemFont(ofSize: 12, weight: .regular)
        outputView.string = "AgyDeck ready. agy detected: \(DeckStore.resolveAgy() ?? "not found (set GEMINI_API_KEY in Settings as backup)")."
        outScroll.documentView = outputView

        [promptField, bar, attachLabel, outScroll].forEach { tv.addSubview($0) }
        NSLayoutConstraint.activate([
            promptField.topAnchor.constraint(equalTo: tv.topAnchor, constant: 12),
            promptField.leadingAnchor.constraint(equalTo: tv.leadingAnchor, constant: 12),
            promptField.trailingAnchor.constraint(equalTo: tv.trailingAnchor, constant: -12),
            promptField.heightAnchor.constraint(equalToConstant: 28),
            bar.topAnchor.constraint(equalTo: promptField.bottomAnchor, constant: 8),
            bar.leadingAnchor.constraint(equalTo: tv.leadingAnchor, constant: 12),
            bar.trailingAnchor.constraint(lessThanOrEqualTo: tv.trailingAnchor, constant: -12),
            attachLabel.topAnchor.constraint(equalTo: bar.bottomAnchor, constant: 6),
            attachLabel.leadingAnchor.constraint(equalTo: tv.leadingAnchor, constant: 12),
            outScroll.topAnchor.constraint(equalTo: attachLabel.bottomAnchor, constant: 8),
            outScroll.leadingAnchor.constraint(equalTo: tv.leadingAnchor, constant: 12),
            outScroll.trailingAnchor.constraint(equalTo: tv.trailingAnchor, constant: -12),
            outScroll.bottomAnchor.constraint(equalTo: tv.bottomAnchor, constant: -12)
        ])
        tasksItem.view = tv
        tabView.addTabViewItem(tasksItem)

        // Threads tab
        let threadsItem = NSTabViewItem(identifier: "threads")
        threadsItem.label = "Threads"
        let thv = NSView()
        let thBtn = NSButton(title: "Refresh Conversations", target: self, action: #selector(loadThreads))
        thBtn.translatesAutoresizingMaskIntoConstraints = false
        let thScroll = NSScrollView()
        thScroll.hasVerticalScroller = true
        thScroll.borderType = .bezelBorder
        thScroll.translatesAutoresizingMaskIntoConstraints = false
        threadsView.isEditable = false
        threadsView.font = .monospacedSystemFont(ofSize: 11.5, weight: .regular)
        thScroll.documentView = threadsView
        thv.addSubview(thBtn); thv.addSubview(thScroll)
        NSLayoutConstraint.activate([
            thBtn.topAnchor.constraint(equalTo: thv.topAnchor, constant: 12),
            thBtn.leadingAnchor.constraint(equalTo: thv.leadingAnchor, constant: 12),
            thScroll.topAnchor.constraint(equalTo: thBtn.bottomAnchor, constant: 8),
            thScroll.leadingAnchor.constraint(equalTo: thv.leadingAnchor, constant: 12),
            thScroll.trailingAnchor.constraint(equalTo: thv.trailingAnchor, constant: -12),
            thScroll.bottomAnchor.constraint(equalTo: thv.bottomAnchor, constant: -12)
        ])
        threadsItem.view = thv
        tabView.addTabViewItem(threadsItem)

        // Quota tab
        let quotaItem = NSTabViewItem(identifier: "quota")
        quotaItem.label = "Quota"
        let qv = NSView()
        let qBtn = NSButton(title: "Refresh Quota (agy usage)", target: self, action: #selector(loadQuota))
        qBtn.translatesAutoresizingMaskIntoConstraints = false
        let qScroll = NSScrollView()
        qScroll.hasVerticalScroller = true
        qScroll.borderType = .bezelBorder
        qScroll.translatesAutoresizingMaskIntoConstraints = false
        quotaView.isEditable = false
        quotaView.font = .monospacedSystemFont(ofSize: 11.5, weight: .regular)
        qScroll.documentView = quotaView
        qv.addSubview(qBtn); qv.addSubview(qScroll)
        NSLayoutConstraint.activate([
            qBtn.topAnchor.constraint(equalTo: qv.topAnchor, constant: 12),
            qBtn.leadingAnchor.constraint(equalTo: qv.leadingAnchor, constant: 12),
            qScroll.topAnchor.constraint(equalTo: qBtn.bottomAnchor, constant: 8),
            qScroll.leadingAnchor.constraint(equalTo: qv.leadingAnchor, constant: 12),
            qScroll.trailingAnchor.constraint(equalTo: qv.trailingAnchor, constant: -12),
            qScroll.bottomAnchor.constraint(equalTo: qv.bottomAnchor, constant: -12)
        ])
        quotaItem.view = qv
        tabView.addTabViewItem(quotaItem)

        // Settings tab
        let setItem = NSTabViewItem(identifier: "settings")
        setItem.label = "Settings"
        let sv = NSView()
        personaPopup.addItems(withTitles: Persona.allCases.map(\.rawValue))
        personaPopup.selectItem(withTitle: settings.persona.rawValue)
        personaPopup.target = self
        personaPopup.action = #selector(settingsChanged)
        personaPopup.translatesAutoresizingMaskIntoConstraints = false

        themePopup.addItems(withTitles: DeckTheme.allCases.map(\.rawValue))
        themePopup.selectItem(withTitle: settings.theme.rawValue)
        themePopup.target = self
        themePopup.action = #selector(settingsChanged)
        themePopup.translatesAutoresizingMaskIntoConstraints = false

        let keyBtn = NSButton(title: "Set Gemini API Key (Keychain)…", target: self, action: #selector(setApiKey))
        let loginBtn = NSButton(title: "Toggle Start at Login", target: self, action: #selector(toggleLoginItem))
        let quietBtn = NSButton(title: "Toggle Quiet Mode", target: self, action: #selector(toggleQuiet))
        let pRow = NSStackView(views: [NSTextField(labelWithString: "Persona:"), personaPopup])
        let tRow = NSStackView(views: [NSTextField(labelWithString: "Theme:"), themePopup])
        let stack = NSStackView(views: [pRow, tRow, quietBtn, keyBtn, loginBtn])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.translatesAutoresizingMaskIntoConstraints = false
        sv.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: sv.topAnchor, constant: 18),
            stack.leadingAnchor.constraint(equalTo: sv.leadingAnchor, constant: 18)
        ])
        setItem.view = sv
        tabView.addTabViewItem(setItem)

        applyTheme()
    }

    private func applyTheme() {
        let c = ThemeColors.forTheme(settings.theme)
        drawerWindow.backgroundColor = c.bg
        outputView.backgroundColor = c.surface
        outputView.textColor = c.ink
        threadsView.backgroundColor = c.surface
        threadsView.textColor = c.ink
        quotaView.backgroundColor = c.surface
        quotaView.textColor = c.ink
    }

    private func tickIdle() {
        let cur = NSEvent.mouseLocation
        if hypot(cur.x - lastMouse.x, cur.y - lastMouse.y) > 6 {
            lastMouse = cur
            let cf = companionWindow.frame
            let dx = cur.x - cf.midX
            let dy = cur.y - cf.midY
            let len = max(1, hypot(dx, dy))
            mascot.eyeOffset = NSPoint(x: dx / len, y: dy / len)
        }
        if !runningProcs.isEmpty && animTimer == nil {
            animTimer = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] _ in
                guard let self else { return }
                self.mascot.ringPhase = (self.mascot.ringPhase + 0.03).truncatingRemainder(dividingBy: 1.0)
                if self.runningProcs.isEmpty {
                    self.animTimer?.invalidate()
                    self.animTimer = nil
                }
            }
        }
    }

    private func registerHotKey() {
        var hotKeyID = EventHotKeyID(signature: OSType(0x41475944), id: 1) // 'AGYD'
        let modifiers = UInt32(controlKey | optionKey)
        let keyCode = UInt32(kVK_Space)
        RegisterEventHotKey(keyCode, modifiers, hotKeyID, GetApplicationEventTarget(), 0, &hotKeyRef)

        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, _, userData in
            guard let userData else { return noErr }
            let delegate = Unmanaged<AppDelegate>.fromOpaque(userData).takeUnretainedValue()
            DispatchQueue.main.async { delegate.toggleDrawer() }
            return noErr
        }, 1, &spec, Unmanaged.passUnretained(self).toOpaque(), nil)
    }

    // MARK: - Actions

    @objc private func toggleDrawer() {
        if drawerWindow.isVisible && drawerWindow.isKeyWindow {
            drawerAnimGen &+= 1
            let gen = drawerAnimGen
            if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
                drawerWindow.orderOut(nil)
                drawerWindow.alphaValue = 1
            } else {
                NSAnimationContext.runAnimationGroup({ ctx in
                    ctx.duration = 0.13
                    drawerWindow.animator().alphaValue = 0
                }, completionHandler: { [weak self] in
                    guard let self, self.drawerAnimGen == gen else { return }
                    self.drawerWindow.orderOut(nil)
                    self.drawerWindow.alphaValue = 1
                })
            }
        } else {
            openDrawer()
        }
    }

    private func openDrawer() {
        drawerAnimGen &+= 1
        if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            drawerWindow.alphaValue = 1
            drawerWindow.makeKeyAndOrderFront(nil)
        } else {
            let startAlpha = drawerWindow.isVisible ? drawerWindow.alphaValue : 0
            drawerWindow.alphaValue = startAlpha
            drawerWindow.makeKeyAndOrderFront(nil)
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.18
                ctx.timingFunction = CAMediaTimingFunction(name: .easeOut)
                drawerWindow.animator().alphaValue = 1
            }
        }
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc private func toggleCompanion() {
        if companionWindow.isVisible { companionWindow.orderOut(nil) }
        else { companionWindow.orderFrontRegardless() }
    }

    @objc private func toggleQuiet() {
        settings.quietMode.toggle()
        mascot.quietMode = settings.quietMode
        DeckStore.saveSettings(settings)
    }

    @objc private func settingsChanged() {
        if let p = Persona(rawValue: personaPopup.titleOfSelectedItem ?? "") {
            settings.persona = p
            mascot.persona = p
        }
        if let t = DeckTheme(rawValue: themePopup.titleOfSelectedItem ?? "") {
            settings.theme = t
            applyTheme()
        }
        DeckStore.saveSettings(settings)
    }

    @objc private func pickAttachments() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        if panel.runModal() == .OK {
            pendingAttachments.append(contentsOf: panel.urls.map(\.path))
            attachLabel.stringValue = "\(pendingAttachments.count) file(s) attached"
        }
    }

    @objc private func pickFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        if panel.runModal() == .OK, let u = panel.url {
            settings.defaultCwd = u.path
            DeckStore.saveSettings(settings)
            attachLabel.stringValue = "CWD: \(u.lastPathComponent)"
        }
    }

    @objc private func setApiKey() {
        let a = NSAlert()
        a.messageText = "Gemini API Key (macOS Keychain)"
        a.informativeText = "Optional backup when `agy` CLI is not installed."
        let tf = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 320, height: 24))
        tf.stringValue = DeckStore.readKeychain(account: "GEMINI_API_KEY")
        a.accessoryView = tf
        a.addButton(withTitle: "Save")
        a.addButton(withTitle: "Cancel")
        if a.runModal() == .alertFirstButtonReturn {
            DeckStore.saveKeychain(account: "GEMINI_API_KEY", value: tf.stringValue)
        }
    }

    @objc private func toggleLoginItem() {
        let fm = FileManager.default
        if fm.fileExists(atPath: DeckStore.launchAgentURL.path) {
            try? fm.removeItem(at: DeckStore.launchAgentURL)
            showBubble("Start at Login disabled", autoHideSec: 2.5)
        } else {
            let exe = Bundle.main.executablePath ?? "/Applications/AgyDeck.app/Contents/MacOS/AgyDeck"
            let plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>Label</key><string>com.turantoprak.agydeck</string>
              <key>ProgramArguments</key><array><string>\(exe)</string></array>
              <key>RunAtLoad</key><true/>
            </dict></plist>
            """
            try? fm.createDirectory(at: DeckStore.launchAgentURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? plist.write(to: DeckStore.launchAgentURL, atomically: true, encoding: .utf8)
            showBubble("Start at Login enabled", autoHideSec: 2.5)
        }
    }

    @objc private func runTask() {
        let prompt = promptField.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !prompt.isEmpty else { return }
        let model = modelPopup.titleOfSelectedItem ?? "gemini-helium-low"
        let mode = modePopup.titleOfSelectedItem ?? "plan"
        let atts = pendingAttachments
        pendingAttachments = []
        attachLabel.stringValue = "Running…"
        outputView.string = "▸ \(prompt)\n\n"

        var item = TaskItem(prompt: prompt, model: model, mode: mode, cwd: settings.defaultCwd, attachments: atts)
        let id = item.id
        let bufLock = NSLock()
        var responseBuf = ""
        mascot.workingCount += 1
        showBubble("Working on task…", autoHideSec: 3.0)

        let start = Date()
        if model.hasPrefix("gemini-api:") {
            runGeminiApi(prompt: prompt, id: id, start: start, item: item)
            return
        }
        guard let agy = DeckStore.resolveAgy() else {
            let apiKey = DeckStore.readKeychain(account: "GEMINI_API_KEY")
            if !apiKey.isEmpty {
                runGeminiApi(prompt: prompt, id: id, start: start, item: item)
            } else {
                mascot.workingCount = max(0, mascot.workingCount - 1)
                outputView.string = "agy CLI not found. Install Antigravity CLI or set a Gemini API key in Settings."
            }
            return
        }

        let p = Process()
        p.executableURL = URL(fileURLWithPath: agy)
        var args = ["--model", model, "--mode", mode, "--disable-slash-commands"]
        for file in atts {
            args.append(contentsOf: ["--add-dir", URL(fileURLWithPath: file).deletingLastPathComponent().path])
        }
        let fullPrompt = atts.isEmpty ? prompt : "\(prompt)\n\nAttached files:\n" + atts.joined(separator: "\n")
        args.append(contentsOf: ["-p", fullPrompt])
        p.arguments = args
        p.currentDirectoryURL = URL(fileURLWithPath: settings.defaultCwd)

        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = pipe
        runningProcs[id] = p

        pipe.fileHandleForReading.readabilityHandler = { [weak self] fh in
            let data = fh.availableData
            guard !data.isEmpty, let chunk = String(data: data, encoding: .utf8) else { return }
            bufLock.lock()
            responseBuf += chunk
            bufLock.unlock()
            DispatchQueue.main.async {
                self?.outputView.string += chunk
                self?.outputView.scrollToEndOfDocument(nil)
            }
        }
        p.terminationHandler = { [weak self] proc in
            pipe.fileHandleForReading.readabilityHandler = nil
            bufLock.lock()
            let finalText = responseBuf
            bufLock.unlock()
            DispatchQueue.main.async {
                guard let self else { return }
                self.runningProcs.removeValue(forKey: id)
                self.mascot.workingCount = max(0, self.mascot.workingCount - 1)
                item.response = finalText
                item.durationSec = Date().timeIntervalSince(start)
                item.status = proc.terminationStatus == 0 ? "done" : "error"
                self.tasks.insert(item, at: 0)
                DeckStore.saveTasks(Array(self.tasks.prefix(50)))
                self.attachLabel.stringValue = String(format: "Done in %.1fs", item.durationSec ?? 0)
                self.showBubble(proc.terminationStatus == 0 ? "Task complete! Click to view." : "Task ended with error.", autoHideSec: 5.0)
            }
        }
        do {
            try p.run()
        } catch {
            runningProcs.removeValue(forKey: id)
            mascot.workingCount = max(0, mascot.workingCount - 1)
            outputView.string += error.localizedDescription
        }
    }

    private func runGeminiApi(prompt: String, id: UUID, start: Date, item: TaskItem) {
        let key = DeckStore.readKeychain(account: "GEMINI_API_KEY")
        guard !key.isEmpty else {
            mascot.workingCount = max(0, mascot.workingCount - 1)
            outputView.string = "Set GEMINI_API_KEY in Settings first."
            return
        }
        var req = URLRequest(url: URL(string: "https://generativelanguage.googleapis.com/v1beta/models/gemini-4-helium:generateContent")!)
        req.httpMethod = "POST"
        req.addValue("application/json", forHTTPHeaderField: "Content-Type")
        req.addValue(key, forHTTPHeaderField: "x-goog-api-key")
        let body: [String: Any] = ["contents": [["role": "user", "parts": [["text": prompt]]]]]
        req.httpBody = try? JSONSerialization.data(withJSONObject: body)
        URLSession.shared.dataTask(with: req) { [weak self] data, _, err in
            DispatchQueue.main.async {
                guard let self else { return }
                self.mascot.workingCount = max(0, self.mascot.workingCount - 1)
                if let err {
                    self.outputView.string += err.localizedDescription
                    return
                }
                guard let data,
                      let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                      let cands = json["candidates"] as? [[String: Any]],
                      let parts = (cands.first?["content"] as? [String: Any])?["parts"] as? [[String: Any]] else {
                    self.outputView.string += "Unexpected Gemini API response."
                    return
                }
                let text = parts.compactMap { $0["text"] as? String }.joined()
                self.outputView.string += text
                var updated = item
                updated.response = text
                updated.status = "done"
                updated.durationSec = Date().timeIntervalSince(start)
                self.tasks.insert(updated, at: 0)
                DeckStore.saveTasks(Array(self.tasks.prefix(50)))
                self.attachLabel.stringValue = String(format: "API done in %.1fs", updated.durationSec ?? 0)
                self.showBubble("Gemini API reply ready!", autoHideSec: 4.0)
            }
        }.resume()
    }

    @objc private func loadThreads() {
        guard let agy = DeckStore.resolveAgy() else {
            threadsView.string = "agy CLI not found."
            return
        }
        threadsView.string = "Loading…"
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let p = Process()
            p.executableURL = URL(fileURLWithPath: agy)
            p.arguments = ["conversations", "list", "--limit", "0", "--sort", "age"]
            let pipe = Pipe()
            p.standardOutput = pipe
            p.standardError = pipe
            try? p.run()
            p.waitUntilExit()
            let txt = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
            let reversed = txt.split(separator: "\n").reversed().joined(separator: "\n")
            DispatchQueue.main.async { self?.threadsView.string = reversed.isEmpty ? "No conversations found." : reversed }
        }
    }

    @objc private func loadQuota() {
        guard let agy = DeckStore.resolveAgy() else {
            quotaView.string = "agy CLI not found."
            return
        }
        quotaView.string = "Checking…"
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let p = Process()
            p.executableURL = URL(fileURLWithPath: agy)
            p.arguments = ["usage"]
            let pipe = Pipe()
            p.standardOutput = pipe
            p.standardError = pipe
            try? p.run()
            p.waitUntilExit()
            let txt = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
            DispatchQueue.main.async { self?.quotaView.string = txt.isEmpty ? "No usage data returned." : txt }
        }
    }

    @objc private func quitApp() {
        NSApp.terminate(nil)
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
