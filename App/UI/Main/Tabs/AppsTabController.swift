//
// --------------------------------------------------------------------------
// AppsTabController.swift
// Created for Mac Mouse Fix (https://github.com/noah-nuebling/mac-mouse-fix)
// Licensed under the MMF License (https://github.com/noah-nuebling/mac-mouse-fix/blob/master/License)
// --------------------------------------------------------------------------
//
// Per-app configuration tab. Lets users override scroll and pointer settings
// for specific applications (e.g. disable smooth scrolling in games).
//

import Cocoa
import CocoaLumberjackSwift

// MARK: - Model

/// Keys used in AppOverrides config
private let kAppOverrideDisableMMF = "General.disableMouseFix"
private let kAppOverrideDisableSmooth = "Scroll.smooth"
private let kAppOverrideScrollSpeedMultiplier = "Scroll.speedMultiplier"
private let kAppOverrideScrollDirection = "Scroll.reverseDirection"

// MARK: - Scroll direction state
// nil = no override (use global), false = force Normal, true = force Reversed
private typealias ScrollDirectionOverride = Bool?

// MARK: - Button Remap Override Model

/// Represents a single per-app button remap override
private class ButtonRemapOverride: NSObject {
    var button: Int
    var duration: String   // "click" or "hold"
    var level: Int
    var effectType: String // e.g. "symbolicHotkey"
    var effectVariant: Int // e.g. 36 for App Exposé

    var displayDescription: String {
        let buttonName = "Button \(button)"
        let triggerName = duration == "hold" ? "Hold" : (level > 1 ? "Click ×\(level)" : "Click")
        let effectName = ButtonRemapOverride.effectName(forType: effectType, variant: effectVariant)
        return "\(buttonName) \(triggerName) → \(effectName)"
    }

    init(button: Int, duration: String, level: Int, effectType: String, effectVariant: Int) {
        self.button = button
        self.duration = duration
        self.level = level
        self.effectType = effectType
        self.effectVariant = effectVariant
    }

    /// Parse from a Remaps array entry dict
    convenience init?(entry: NSDictionary) {
        guard let trigger = entry["trigger"] as? NSDictionary,
              let btn = trigger["button"] as? Int,
              let duration = trigger["duration"] as? String,
              let level = trigger["level"] as? Int,
              let effect = entry["effect"] as? NSDictionary else { return nil }

        // Skip __remove markers
        if effect["__remove"] as? Bool == true { return nil }

        let effectType = effect["type"] as? String ?? ""
        let effectVariant = effect["variant"] as? Int ?? 0
        self.init(button: btn, duration: duration, level: level, effectType: effectType, effectVariant: effectVariant)
    }

    /// Convert to config dict format
    func toConfigDict() -> NSDictionary {
        return [
            "trigger": [
                "button": button,
                "duration": duration,
                "level": level
            ],
            "modifiers": [:] as [String: Any],
            "effect": [
                "type": effectType,
                "variant": effectVariant
            ]
        ] as NSDictionary
    }

    static func effectName(forType type: String, variant: Int) -> String {
        switch type {
        case "symbolicHotkey":
            switch variant {
            case 32: return "Mission Control"
            case 33: return "Application Windows"
            case 36: return "App Exposé"
            case 70: return "Mission Control"
            case 160: return "Show Desktop"
            case 130: return "Launchpad"
            case 79: return "Move Left a Space"
            case 81: return "Move Right a Space"
            default: return "Symbolic Hotkey \(variant)"
            }
        case "smartZoom":
            return "Smart Zoom"
        case "mouseButton":
            return "Mouse Button \(variant)"
        case "navigationSwipe":
            switch variant {
            case 1: return "Back"
            case 2: return "Forward"
            default: return "Nav Swipe \(variant)"
            }
        default:
            return "\(type) (\(variant))"
        }
    }

    static let availableEffects: [(name: String, type: String, variant: Int)] = [
        ("Mission Control", "symbolicHotkey", 32),
        ("App Exposé", "symbolicHotkey", 36),
        ("Show Desktop", "symbolicHotkey", 160),
        ("Launchpad", "symbolicHotkey", 130),
        ("Move Left a Space", "symbolicHotkey", 79),
        ("Move Right a Space", "symbolicHotkey", 81),
        ("Smart Zoom", "smartZoom", 0),
        ("Back", "navigationSwipe", 1),
        ("Forward", "navigationSwipe", 2),
        ("Middle Click", "mouseButton", 3),
    ]
}

// MARK: - App Row Model

private class AppRow: NSObject {
    var bundleID: String
    var icon: NSImage?
    var displayName: String

    var disableMMF: Bool = false
    var disableSmooth: Bool = false
    /// Linear multiplier on scroll distance. 1.0 = no override (use global).
    var scrollSpeedMultiplier: Double = 1.0
    /// nil = no override, false = Normal, true = Reversed
    var scrollDirectionOverride: ScrollDirectionOverride = nil
    /// Per-app button remap overrides (sparse — only entries that differ from global)
    var buttonRemapOverrides: [ButtonRemapOverride] = []

    init(bundleID: String) {
        self.bundleID = bundleID
        if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleID) {
            displayName = url.deletingPathExtension().lastPathComponent
            icon = NSWorkspace.shared.icon(forFile: url.path)
        } else {
            displayName = bundleID
            icon = NSWorkspace.shared.icon(forFileType: "app")
        }
    }
}

// MARK: - Controller

class AppsTabController: NSViewController, NSTableViewDataSource, NSTableViewDelegate {

    // MARK: Vars

    private var isReloading = false
    /// Pending coalesced write for the speed slider. See `speedSliderChanged()`.
    private var pendingSpeedSave: DispatchWorkItem?
    private var rows: [AppRow] = []
    private var tableView: NSTableView!
    private var detailStack: NSStackView!
    private var disableMMFCheck: NSButton!
    private var disableSmoothCheck: NSButton!
    /// Linear scroll speed multiplier, range 0.1–3.0. 1.0 = no override.
    private var speedSlider: NSSlider!
    private var speedLabel: NSTextField!
    private var noSelectionLabel: NSTextField!
    /// Scroll direction popup: 0=Default(Global), 1=Normal, 2=Reversed
    private var scrollDirectionPopup: NSPopUpButton!
    /// Button overrides section
    private var buttonOverrideTableView: NSTableView!
    private var buttonOverrideScrollView: NSScrollView!
    private var addOverrideBtn: NSButton!
    private var removeOverrideBtn: NSButton!

    // MARK: Lifecycle

    override func viewDidLoad() {
        super.viewDidLoad()
        buildUI()
        loadFromConfig()
    }

    override func viewWillAppear() {
        super.viewWillAppear()
        loadFromConfig()
    }

    // MARK: UI Construction

    private func buildUI() {

        let container = NSStackView()
        container.orientation = .horizontal
        container.alignment = .top
        container.spacing = 16
        container.translatesAutoresizingMaskIntoConstraints = false
        container.edgeInsets = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)
        view.addSubview(container)
        NSLayoutConstraint.activate([
            container.topAnchor.constraint(equalTo: view.topAnchor),
            container.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            container.trailingAnchor.constraint(equalTo: view.trailingAnchor),
            container.bottomAnchor.constraint(equalTo: view.bottomAnchor),
        ])

        // Left column — app list

        let leftStack = NSStackView()
        leftStack.orientation = .vertical
        leftStack.alignment = .leading
        leftStack.spacing = 8

        let listLabel = NSTextField(labelWithString: NSLocalizedString("apps-tab.list-label", value: "App Overrides", comment: ""))
        listLabel.font = NSFont.boldSystemFont(ofSize: NSFont.systemFontSize)
        leftStack.addArrangedSubview(listLabel)

        let scrollView = NSScrollView()
        scrollView.hasVerticalScroller = true
        scrollView.borderType = .bezelBorder
        scrollView.translatesAutoresizingMaskIntoConstraints = false

        tableView = NSTableView()
        tableView.dataSource = self
        tableView.delegate = self
        tableView.headerView = nil
        tableView.allowsMultipleSelection = false
        tableView.rowHeight = 28

        let col = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("app"))
        col.title = "App"
        tableView.addTableColumn(col)

        scrollView.documentView = tableView
        scrollView.widthAnchor.constraint(equalToConstant: 180).isActive = true
        scrollView.heightAnchor.constraint(equalToConstant: 280).isActive = true
        leftStack.addArrangedSubview(scrollView)

        let buttonRow = NSStackView()
        buttonRow.orientation = .horizontal
        buttonRow.spacing = 4

        let addBtn = NSButton(title: "+", target: self, action: #selector(addApp))
        addBtn.bezelStyle = .roundRect
        addBtn.toolTip = NSLocalizedString("apps-tab.add-tooltip", value: "Add a running app", comment: "")

        let removeBtn = NSButton(title: "−", target: self, action: #selector(removeApp))
        removeBtn.bezelStyle = .roundRect
        removeBtn.toolTip = NSLocalizedString("apps-tab.remove-tooltip", value: "Remove override for selected app", comment: "")

        buttonRow.addArrangedSubview(addBtn)
        buttonRow.addArrangedSubview(removeBtn)
        leftStack.addArrangedSubview(buttonRow)

        container.addArrangedSubview(leftStack)

        // Right column — detail panel

        let rightStack = NSStackView()
        rightStack.orientation = .vertical
        rightStack.alignment = .leading
        rightStack.spacing = 14

        noSelectionLabel = NSTextField(labelWithString: NSLocalizedString("apps-tab.no-selection", value: "Select an app to configure overrides.", comment: ""))
        noSelectionLabel.textColor = .secondaryLabelColor
        noSelectionLabel.font = NSFont.systemFont(ofSize: NSFont.systemFontSize)
        rightStack.addArrangedSubview(noSelectionLabel)

        detailStack = NSStackView()
        detailStack.orientation = .vertical
        detailStack.alignment = .leading
        detailStack.spacing = 12
        detailStack.isHidden = true

        // Disable MMF for this app
        disableMMFCheck = NSButton(checkboxWithTitle: NSLocalizedString("apps-tab.disable-mmf", value: "Disable Mac Mouse Fix for this app", comment: ""), target: self, action: #selector(overrideChanged))
        detailStack.addArrangedSubview(disableMMFCheck)

        // Separator
        let sep1 = NSBox()
        sep1.boxType = .separator
        sep1.translatesAutoresizingMaskIntoConstraints = false
        detailStack.addArrangedSubview(sep1)
        sep1.widthAnchor.constraint(equalToConstant: 220).isActive = true

        // Scroll direction — absolute popup
        let dirRow = NSStackView()
        dirRow.orientation = .horizontal
        dirRow.spacing = 8
        let dirLabel = NSTextField(labelWithString: NSLocalizedString("apps-tab.scroll-direction-label", value: "Scroll direction:", comment: ""))
        scrollDirectionPopup = NSPopUpButton()
        scrollDirectionPopup.addItems(withTitles: [
            NSLocalizedString("apps-tab.scroll-direction-default", value: "Default (Global)", comment: ""),
            NSLocalizedString("apps-tab.scroll-direction-normal",  value: "Normal",           comment: ""),
            NSLocalizedString("apps-tab.scroll-direction-reversed",value: "Reversed",         comment: ""),
        ])
        scrollDirectionPopup.target = self
        scrollDirectionPopup.action = #selector(overrideChanged)
        dirRow.addArrangedSubview(dirLabel)
        dirRow.addArrangedSubview(scrollDirectionPopup)
        detailStack.addArrangedSubview(dirRow)

        // Separator
        let sep2 = NSBox()
        sep2.boxType = .separator
        sep2.translatesAutoresizingMaskIntoConstraints = false
        detailStack.addArrangedSubview(sep2)
        sep2.widthAnchor.constraint(equalToConstant: 220).isActive = true

        // Disable smooth scrolling
        disableSmoothCheck = NSButton(checkboxWithTitle: NSLocalizedString("apps-tab.disable-smooth", value: "Disable smooth scrolling", comment: ""), target: self, action: #selector(overrideChanged))
        detailStack.addArrangedSubview(disableSmoothCheck)

        // Scroll speed
        let speedRow = NSStackView()
        speedRow.orientation = .horizontal
        speedRow.spacing = 8

        let speedTitle = NSTextField(labelWithString: NSLocalizedString("apps-tab.scroll-speed", value: "Scroll speed:", comment: ""))
        speedSlider = NSSlider(value: 1.0, minValue: 0.1, maxValue: 3.0, target: self, action: #selector(speedSliderChanged))
        speedSlider.numberOfTickMarks = 0
        speedSlider.isContinuous = true
        speedSlider.widthAnchor.constraint(equalToConstant: 100).isActive = true

        speedLabel = NSTextField(labelWithString: "1.0×")
        speedLabel.widthAnchor.constraint(equalToConstant: 32).isActive = true

        speedRow.addArrangedSubview(speedTitle)
        speedRow.addArrangedSubview(speedSlider)
        speedRow.addArrangedSubview(speedLabel)
        detailStack.addArrangedSubview(speedRow)

        // Separator before button overrides
        let sep3 = NSBox()
        sep3.boxType = .separator
        sep3.translatesAutoresizingMaskIntoConstraints = false
        detailStack.addArrangedSubview(sep3)
        sep3.widthAnchor.constraint(equalToConstant: 220).isActive = true

        // Button Overrides section
        let buttonOverridesLabel = NSTextField(labelWithString: NSLocalizedString("apps-tab.button-overrides-label", value: "Button Overrides", comment: ""))
        buttonOverridesLabel.font = NSFont.boldSystemFont(ofSize: NSFont.smallSystemFontSize)
        detailStack.addArrangedSubview(buttonOverridesLabel)

        buttonOverrideScrollView = NSScrollView()
        buttonOverrideScrollView.hasVerticalScroller = true
        buttonOverrideScrollView.borderType = .bezelBorder
        buttonOverrideScrollView.translatesAutoresizingMaskIntoConstraints = false

        buttonOverrideTableView = NSTableView()
        buttonOverrideTableView.dataSource = self
        buttonOverrideTableView.delegate = self
        buttonOverrideTableView.headerView = nil
        buttonOverrideTableView.allowsMultipleSelection = false
        buttonOverrideTableView.rowHeight = 22

        let overrideCol = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("override"))
        overrideCol.title = "Override"
        buttonOverrideTableView.addTableColumn(overrideCol)

        buttonOverrideScrollView.documentView = buttonOverrideTableView
        buttonOverrideScrollView.widthAnchor.constraint(equalToConstant: 260).isActive = true
        buttonOverrideScrollView.heightAnchor.constraint(equalToConstant: 100).isActive = true
        detailStack.addArrangedSubview(buttonOverrideScrollView)

        let overrideBtnRow = NSStackView()
        overrideBtnRow.orientation = .horizontal
        overrideBtnRow.spacing = 4

        addOverrideBtn = NSButton(title: "+", target: self, action: #selector(addButtonOverride))
        addOverrideBtn.bezelStyle = .roundRect
        addOverrideBtn.toolTip = NSLocalizedString("apps-tab.add-override-tooltip", value: "Add a button override", comment: "")

        removeOverrideBtn = NSButton(title: "−", target: self, action: #selector(removeButtonOverride))
        removeOverrideBtn.bezelStyle = .roundRect
        removeOverrideBtn.toolTip = NSLocalizedString("apps-tab.remove-override-tooltip", value: "Remove selected button override", comment: "")

        overrideBtnRow.addArrangedSubview(addOverrideBtn)
        overrideBtnRow.addArrangedSubview(removeOverrideBtn)
        detailStack.addArrangedSubview(overrideBtnRow)

        rightStack.addArrangedSubview(detailStack)
        container.addArrangedSubview(rightStack)

        NotificationCenter.default.addObserver(self, selector: #selector(selectionChanged), name: NSTableView.selectionDidChangeNotification, object: tableView)
    }

    // MARK: Load / Save

    private func loadFromConfig() {
        guard !isReloading else { return }
        let overrides = (Config.shared().config[kMFConfigKeyAppOverrides] as? NSDictionary) ?? NSDictionary()

        rows = overrides.allKeys.compactMap { key in
            guard let bundleID = key as? String else { return nil }
            let row = AppRow(bundleID: bundleID)
            let root    = (overrides[bundleID] as? NSDictionary)?["Root"] as? NSDictionary ?? NSDictionary()
            let general = root["General"] as? NSDictionary ?? NSDictionary()
            let scroll  = root["Scroll"]  as? NSDictionary ?? NSDictionary()

            // General overrides
            row.disableMMF = (general["disableMouseFix"] as? Bool) ?? false

            // Scroll overrides — read directly from the Scroll sub-dict
            row.disableSmooth = !((scroll["smooth"] as? String != nil)
                                    ? scroll["smooth"] as! String != "off" && scroll["smooth"] as! String != ""
                                    : true)
            if let m = (scroll["speedMultiplier"] as? NSNumber)?.doubleValue {
                row.scrollSpeedMultiplier = m
            } else {
                row.scrollSpeedMultiplier = 1.0
            }
            /// reverseDirection: nil = no override, false = Normal, true = Reversed
            if let dirVal = scroll["reverseDirection"] as? Bool {
                row.scrollDirectionOverride = dirVal
            } else {
                row.scrollDirectionOverride = nil
            }

            /// Button remap overrides (sparse Remaps array)
            if let remapsArray = root["Remaps"] as? NSArray {
                row.buttonRemapOverrides = remapsArray.compactMap { entry in
                    guard let dict = entry as? NSDictionary else { return nil }
                    return ButtonRemapOverride(entry: dict)
                }
            }

            return row
        }.sorted { $0.displayName < $1.displayName }

        isReloading = true
        tableView?.reloadData()
        isReloading = false
        updateDetail()
    }

    private func saveToConfig() {
        guard let row = selectedRow() else { return }
        let bundleIDEscaped = row.bundleID.replacingOccurrences(of: ".", with: "\\.")

        if row.disableMMF {
            setConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideDisableMMF)", true as NSObject)
        } else {
            removeFromConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideDisableMMF)")
        }

        if row.disableSmooth {
            setConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideDisableSmooth)", false as NSObject)
        } else {
            removeFromConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideDisableSmooth)")
        }

        if abs(row.scrollSpeedMultiplier - 1.0) > 0.01 {
            setConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideScrollSpeedMultiplier)", row.scrollSpeedMultiplier as NSObject)
        } else {
            removeFromConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideScrollSpeedMultiplier)")
        }

        // Direction: popup index 0=Default(remove), 1=Normal(false), 2=Reversed(true)
        switch scrollDirectionPopup.indexOfSelectedItem {
        case 1:
            setConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideScrollDirection)", false as NSObject)
        case 2:
            setConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideScrollDirection)", true as NSObject)
        default:
            removeFromConfig("AppOverrides.\(bundleIDEscaped).Root.\(kAppOverrideScrollDirection)")
        }

        // Button remap overrides (sparse Remaps array)
        if row.buttonRemapOverrides.isEmpty {
            removeFromConfig("AppOverrides.\(bundleIDEscaped).Root.Remaps")
        } else {
            let remapsArray = row.buttonRemapOverrides.map { $0.toConfigDict() } as NSArray
            setConfig("AppOverrides.\(bundleIDEscaped).Root.Remaps", remapsArray)
        }

        commitConfig()
    }

    // MARK: Actions

    @objc private func addApp() {
        let menu = NSMenu()

        let runningApps = NSWorkspace.shared.runningApplications
            .filter { $0.activationPolicy == .regular && $0.bundleIdentifier != nil }
            .sorted { ($0.localizedName ?? "") < ($1.localizedName ?? "") }

        for app in runningApps {
            guard let bundleID = app.bundleIdentifier else { continue }
            if rows.contains(where: { $0.bundleID == bundleID }) { continue }

            let item = NSMenuItem(title: app.localizedName ?? bundleID, action: #selector(addAppFromMenu(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = bundleID
            if let icon = app.icon {
                icon.size = NSSize(width: 16, height: 16)
                item.image = icon
            }
            menu.addItem(item)
        }

        if menu.items.isEmpty {
            let empty = NSMenuItem(title: NSLocalizedString("apps-tab.no-apps", value: "No new apps to add", comment: ""), action: nil, keyEquivalent: "")
            empty.isEnabled = false
            menu.addItem(empty)
        }

        let btn = view.window?.contentView?.hitTest(NSEvent.mouseLocation) ?? view
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: 0), in: btn)
    }

    @objc private func addAppFromMenu(_ sender: NSMenuItem) {
        guard let bundleID = sender.representedObject as? String else { return }
        let row = AppRow(bundleID: bundleID)
        rows.append(row)
        rows.sort { $0.displayName < $1.displayName }

        let bundleIDEscaped = bundleID.replacingOccurrences(of: ".", with: "\\.")
        setConfig("AppOverrides.\(bundleIDEscaped).meta.addedByUser", true as NSObject)

        isReloading = true
        tableView.reloadData()
        isReloading = false
        if let idx = rows.firstIndex(where: { $0.bundleID == bundleID }) {
            tableView.selectRowIndexes(IndexSet(integer: idx), byExtendingSelection: false)
        }
        updateDetail()
        commitConfig()
    }

    @objc private func removeApp() {
        guard let row = selectedRow(),
              let idx = rows.firstIndex(where: { $0.bundleID == row.bundleID }) else { return }

        let bundleIDEscaped = row.bundleID.replacingOccurrences(of: ".", with: "\\.")
        removeFromConfig("AppOverrides.\(bundleIDEscaped)")

        rows.remove(at: idx)
        isReloading = true
        tableView.reloadData()
        isReloading = false
        updateDetail()
        commitConfig()
    }

    @objc private func overrideChanged() {
        guard let row = selectedRow() else { return }
        row.disableMMF = disableMMFCheck.state == .on
        row.disableSmooth = disableSmoothCheck.state == .on
        switch scrollDirectionPopup.indexOfSelectedItem {
        case 1: row.scrollDirectionOverride = false  // Normal
        case 2: row.scrollDirectionOverride = true   // Reversed
        default: row.scrollDirectionOverride = nil   // Default
        }
        saveToConfig()
    }

    @objc private func speedSliderChanged() {
        guard let row = selectedRow() else { return }

        /// Snap to 0.1 steps so the value we store is exactly the value the label shows.
        let snapped = (speedSlider.doubleValue * 10.0).rounded() / 10.0
        row.scrollSpeedMultiplier = snapped
        speedLabel.stringValue = String(format: "%.1f×", snapped)

        /// Coalesce writes. `saveToConfig()` calls `commitConfig()`, which synchronously
        /// writes the plist, messages the helper and reloads all derived state. Doing that
        /// on every continuous drag callback loses intermediate values, so persist exactly
        /// once shortly after the user settles. Debouncing rather than gating on
        /// `.leftMouseDragged` means we do not depend on AppKit sending a terminal action
        /// on mouse-up.
        let bundleID = row.bundleID
        pendingSpeedSave?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self = self else { return }
            self.pendingSpeedSave = nil
            /// Selection may have moved on while the write was pending.
            guard self.selectedRow()?.bundleID == bundleID else { return }
            self.saveToConfig()
        }
        pendingSpeedSave = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2, execute: work)
    }

    @objc private func selectionChanged() {
        pendingSpeedSave?.cancel()
        pendingSpeedSave = nil
        updateDetail()
    }

    // MARK: Button Override Actions

    @objc private func addButtonOverride() {
        guard let row = selectedRow() else { return }

        let menu = NSMenu()
        for (idx, effect) in ButtonRemapOverride.availableEffects.enumerated() {
            let item = NSMenuItem(title: effect.name, action: #selector(addOverrideFromMenu(_:)), keyEquivalent: "")
            item.target = self
            item.tag = idx
            menu.addItem(item)
        }
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: 0), in: addOverrideBtn)
    }

    @objc private func addOverrideFromMenu(_ sender: NSMenuItem) {
        guard let row = selectedRow() else { return }
        let effectInfo = ButtonRemapOverride.availableEffects[sender.tag]

        // Show button picker alert
        let alert = NSAlert()
        alert.messageText = NSLocalizedString("apps-tab.pick-button-title", value: "Choose Button & Trigger", comment: "")
        alert.informativeText = NSLocalizedString("apps-tab.pick-button-info", value: "Select which button and trigger type for this override.", comment: "")

        let accessoryView = NSStackView()
        accessoryView.orientation = .vertical
        accessoryView.spacing = 8

        let buttonPopup = NSPopUpButton()
        for b in 3...9 {
            buttonPopup.addItem(withTitle: "Button \(b)")
            buttonPopup.lastItem?.tag = b
        }

        let triggerPopup = NSPopUpButton()
        triggerPopup.addItem(withTitle: "Click")
        triggerPopup.lastItem?.representedObject = "click" as NSString
        triggerPopup.addItem(withTitle: "Hold")
        triggerPopup.lastItem?.representedObject = "hold" as NSString
        triggerPopup.addItem(withTitle: "Double Click")
        triggerPopup.lastItem?.representedObject = "doubleclick" as NSString

        let btnRow = NSStackView()
        btnRow.orientation = .horizontal
        btnRow.spacing = 8
        btnRow.addArrangedSubview(NSTextField(labelWithString: "Button:"))
        btnRow.addArrangedSubview(buttonPopup)

        let trigRow = NSStackView()
        trigRow.orientation = .horizontal
        trigRow.spacing = 8
        trigRow.addArrangedSubview(NSTextField(labelWithString: "Trigger:"))
        trigRow.addArrangedSubview(triggerPopup)

        accessoryView.addArrangedSubview(btnRow)
        accessoryView.addArrangedSubview(trigRow)
        alert.accessoryView = accessoryView
        alert.addButton(withTitle: NSLocalizedString("apps-tab.add-btn", value: "Add", comment: ""))
        alert.addButton(withTitle: NSLocalizedString("apps-tab.cancel-btn", value: "Cancel", comment: ""))

        guard let window = view.window else { return }
        alert.beginSheetModal(for: window) { [weak self] response in
            guard let self = self, response == .alertFirstButtonReturn else { return }
            let buttonNum = buttonPopup.selectedItem?.tag ?? 4
            let triggerStr = (triggerPopup.selectedItem?.representedObject as? String) ?? "click"
            let level = (triggerStr == "doubleclick") ? 2 : 1
            let duration = (triggerStr == "hold") ? "hold" : "click"

            let override = ButtonRemapOverride(button: buttonNum, duration: duration, level: level, effectType: effectInfo.type, effectVariant: effectInfo.variant)
            row.buttonRemapOverrides.append(override)
            self.buttonOverrideTableView.reloadData()
            self.saveToConfig()
        }
    }

    @objc private func removeButtonOverride() {
        guard let row = selectedRow() else { return }
        let idx = buttonOverrideTableView.selectedRow
        guard idx >= 0 && idx < row.buttonRemapOverrides.count else { return }
        row.buttonRemapOverrides.remove(at: idx)
        buttonOverrideTableView.reloadData()
        saveToConfig()
    }

    // MARK: Detail panel update

    private func updateDetail() {
        guard let row = selectedRow() else {
            detailStack.isHidden = true
            noSelectionLabel.isHidden = false
            return
        }

        detailStack.isHidden = false
        noSelectionLabel.isHidden = true

        disableMMFCheck.state = row.disableMMF ? .on : .off
        disableSmoothCheck.state = row.disableSmooth ? .on : .off
        speedSlider.doubleValue = row.scrollSpeedMultiplier
        speedLabel.stringValue = String(format: "%.1f×", row.scrollSpeedMultiplier)

        switch row.scrollDirectionOverride {
        case nil:   scrollDirectionPopup.selectItem(at: 0)  // Default
        case false: scrollDirectionPopup.selectItem(at: 1)  // Normal
        case true:  scrollDirectionPopup.selectItem(at: 2)  // Reversed
        default:    scrollDirectionPopup.selectItem(at: 0)
        }

        let enabled = !row.disableMMF
        scrollDirectionPopup.isEnabled = enabled
        disableSmoothCheck.isEnabled = enabled
        speedSlider.isEnabled = enabled
        addOverrideBtn.isEnabled = enabled
        removeOverrideBtn.isEnabled = enabled
        buttonOverrideTableView.reloadData()
    }

    private func selectedRow() -> AppRow? {
        let idx = tableView?.selectedRow ?? -1
        guard idx >= 0 && idx < rows.count else { return nil }
        return rows[idx]
    }

    // MARK: NSTableViewDataSource

    func numberOfRows(in tableView: NSTableView) -> Int {
        if tableView === buttonOverrideTableView {
            return selectedRow()?.buttonRemapOverrides.count ?? 0
        }
        return rows.count
    }

    // MARK: NSTableViewDelegate

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        if tableView === buttonOverrideTableView {
            guard let appRow = selectedRow(),
                  row >= 0 && row < appRow.buttonRemapOverrides.count else { return nil }
            let override = appRow.buttonRemapOverrides[row]

            let cell = NSTableCellView()
            let textField = NSTextField(labelWithString: override.displayDescription)
            textField.translatesAutoresizingMaskIntoConstraints = false
            textField.lineBreakMode = .byTruncatingTail
            textField.font = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)
            cell.textField = textField
            cell.addSubview(textField)

            NSLayoutConstraint.activate([
                textField.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 4),
                textField.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
                textField.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -4),
            ])
            return cell
        }

        guard row >= 0 && row < rows.count else { return nil }
        let app = rows[row]

        let cell = NSTableCellView()

        let imageView = NSImageView()
        imageView.image = app.icon
        imageView.translatesAutoresizingMaskIntoConstraints = false
        cell.imageView = imageView
        cell.addSubview(imageView)

        let textField = NSTextField(labelWithString: app.displayName)
        textField.translatesAutoresizingMaskIntoConstraints = false
        textField.lineBreakMode = .byTruncatingTail
        cell.textField = textField
        cell.addSubview(textField)

        NSLayoutConstraint.activate([
            imageView.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 4),
            imageView.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
            imageView.widthAnchor.constraint(equalToConstant: 18),
            imageView.heightAnchor.constraint(equalToConstant: 18),
            textField.leadingAnchor.constraint(equalTo: imageView.trailingAnchor, constant: 6),
            textField.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
            textField.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -4),
        ])

        return cell
    }
}
