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

    /// "button", "drag", or "scroll"
    var triggerType: String

    // For button triggers:
    var button: Int
    var duration: String   // "click" or "hold"
    var level: Int

    // Effect
    var effectType: String // e.g. "symbolicHotkey", "modifiedDragType", "modifiedScrollEffectModification"
    /// For button triggers: Int variant (e.g. 36). For drag/scroll: String variant (e.g. "twoFingerSwipe")
    var effectVariant: Int
    var effectVariantString: String

    var displayDescription: String {
        if effectType == "__remove" {
            switch triggerType {
            case "drag": return "Button \(button) + Drag → Disabled"
            case "scroll": return "Button \(button) + Scroll → Disabled"
            default:
                let triggerName = duration == "hold" ? "Hold" : (level > 1 ? "Click ×\(level)" : "Click")
                return "Button \(button) \(triggerName) → Disabled"
            }
        }
        switch triggerType {
        case "drag":
            let effectName = ButtonRemapOverride.dragEffectName(forVariant: effectVariantString)
            return "Button \(button) + Drag → \(effectName)"
        case "scroll":
            let effectName = ButtonRemapOverride.scrollEffectName(forVariant: effectVariantString)
            return "Button \(button) + Scroll → \(effectName)"
        default:
            let triggerName = duration == "hold" ? "Hold" : (level > 1 ? "Click ×\(level)" : "Click")
            let effectName = ButtonRemapOverride.effectName(forType: effectType, variant: effectVariant, variantString: effectVariantString)
            return "Button \(button) \(triggerName) → \(effectName)"
        }
    }

    init(triggerType: String = "button", button: Int, duration: String = "click", level: Int = 1, effectType: String, effectVariant: Int = 0, effectVariantString: String = "") {
        self.triggerType = triggerType
        self.button = button
        self.duration = duration
        self.level = level
        self.effectType = effectType
        self.effectVariant = effectVariant
        self.effectVariantString = effectVariantString
    }

    /// Parse from a Remaps array entry dict
    convenience init?(entry: NSDictionary) {
        let effect = entry["effect"] as? NSDictionary

        // Skip __remove markers
        if effect?["__remove"] as? Bool == true { return nil }

        // Determine trigger type
        if let trigger = entry["trigger"] as? NSDictionary,
           let btn = trigger["button"] as? Int,
           let duration = trigger["duration"] as? String,
           let level = trigger["level"] as? Int {
            // Button trigger — different effect types have different formats
            guard let eff = effect else { return nil }
            let effectType = eff["type"] as? String ?? ""
            var effectVariant = 0
            var effectVariantStr = ""
            switch effectType {
            case "symbolicHotkey":
                effectVariant = eff["variant"] as? Int ?? 0
            case "mouseButton":
                effectVariant = eff["button"] as? Int ?? 0
            case "navigationSwipe":
                effectVariantStr = eff["variant"] as? String ?? ""
            case "smartZoom":
                break // no variant
            default:
                effectVariant = eff["variant"] as? Int ?? 0
            }
            self.init(triggerType: "button", button: btn, duration: duration, level: level, effectType: effectType, effectVariant: effectVariant, effectVariantString: effectVariantStr)
        } else if let triggerStr = entry["trigger"] as? String {
            let modifiers = entry["modifiers"] as? NSDictionary
            let buttonMods = modifiers?["buttonModifiers"] as? NSArray
            let firstMod = buttonMods?.firstObject as? NSDictionary
            let btn = firstMod?["button"] as? Int ?? 0
            let lvl = firstMod?["level"] as? Int ?? 1

            if triggerStr == "dragTrigger" {
                // Actual format: {"modifiedDragType": "twoFingerSwipe"}
                let eff = effect ?? NSDictionary()
                let effectVariantStr = eff["modifiedDragType"] as? String ?? ""
                self.init(triggerType: "drag", button: btn, duration: "click", level: lvl, effectType: "modifiedDragType", effectVariant: 0, effectVariantString: effectVariantStr)
            } else if triggerStr == "scrollTrigger" {
                // Actual format: {"modifiedScrollEffectModification": "zoom"}
                let eff = effect ?? NSDictionary()
                let effectVariantStr = eff["modifiedScrollEffectModification"] as? String ?? ""
                self.init(triggerType: "scroll", button: btn, duration: "click", level: lvl, effectType: "modifiedScrollEffectModification", effectVariant: 0, effectVariantString: effectVariantStr)
            } else {
                return nil
            }
        } else {
            return nil
        }
    }

    /// Convert to config dict format
    func toConfigDict() -> NSDictionary {
        let effectDict: [String: Any]
        if effectType == "__remove" {
            effectDict = ["__remove": true]
        } else {
            switch triggerType {
            case "drag":
                // Actual format: {"modifiedDragType": "twoFingerSwipe"}
                effectDict = ["modifiedDragType": effectVariantString]
            case "scroll":
                // Actual format: {"modifiedScrollEffectModification": "zoom"}
                effectDict = ["modifiedScrollEffectModification": effectVariantString]
            default:
                // Button triggers — format depends on effectType
                switch effectType {
                case "symbolicHotkey":
                    effectDict = ["type": "symbolicHotkey", "variant": effectVariant]
                case "smartZoom":
                    effectDict = ["type": "smartZoom"]
                case "mouseButton":
                    effectDict = ["type": "mouseButton", "button": effectVariant, "nOfClicks": 1]
                case "navigationSwipe":
                    effectDict = ["type": "navigationSwipe", "variant": effectVariantString]
                default:
                    effectDict = ["type": effectType, "variant": effectVariant]
                }
            }
        }

        switch triggerType {
        case "drag":
            return [
                "trigger": "dragTrigger",
                "modifiers": [
                    "buttonModifiers": [
                        ["button": button, "level": level]
                    ]
                ],
                "effect": effectDict
            ] as NSDictionary
        case "scroll":
            return [
                "trigger": "scrollTrigger",
                "modifiers": [
                    "buttonModifiers": [
                        ["button": button, "level": level]
                    ]
                ],
                "effect": effectDict
            ] as NSDictionary
        default:
            return [
                "trigger": [
                    "button": button,
                    "duration": duration,
                    "level": level
                ],
                "modifiers": [:] as [String: Any],
                "effect": effectDict
            ] as NSDictionary
        }
    }

    // MARK: Effect name helpers

    static func effectName(forType type: String, variant: Int, variantString: String = "") -> String {
        switch type {
        case "symbolicHotkey":
            switch variant {
            case 32: return "Mission Control"
            case 33: return "App Exposé"
            case 36: return "Show Desktop"
            case 70: return "Look Up & Quick Look"
            case 71: return "App Switcher"
            case 79: return "Move Left a Space"
            case 81: return "Move Right a Space"
            case 160: return "Launchpad"
            case 27: return "Cycle Through Windows"
            case 64: return "Spotlight"
            case 176: return "Siri"
            case 163: return "Notification Center"
            default: return "Symbolic Hotkey \(variant)"
            }
        case "smartZoom":
            return "Smart Zoom"
        case "mouseButton":
            return variant == 3 ? "Middle Click" : "Mouse Button \(variant)"
        case "navigationSwipe":
            switch variantString {
            case "left": return "Back"
            case "right": return "Forward"
            default: return "Nav Swipe"
            }
        default:
            return "\(type) (\(variant))"
        }
    }

    static func dragEffectName(forVariant variant: String) -> String {
        switch variant {
        case "twoFingerSwipe": return "Scroll & Navigate"
        case "threeFingerSwipe": return "Spaces & Mission Control"
        case "rotateZoom": return "Rotate & Zoom"
        case "volumeBrightness": return "Volume & Brightness"
        case "notificationCenter": return "Notification Center"
        case "windowMove": return "Move Window"
        default: return variant.isEmpty ? "Unknown" : variant
        }
    }

    static func scrollEffectName(forVariant variant: String) -> String {
        switch variant {
        case "zoom": return "Zoom In or Out"
        case "rotate": return "Rotate"
        case "fourFingerPinch": return "Desktop & Launchpad"
        default: return variant.isEmpty ? "Unknown" : variant
        }
    }

    static let availableEffects: [(name: String, type: String, variant: Int)] = [
        ("Look Up & Quick Look", "symbolicHotkey", 70),
        ("Mission Control", "symbolicHotkey", 32),
        ("App Exposé", "symbolicHotkey", 33),
        ("Show Desktop", "symbolicHotkey", 36),
        ("Launchpad", "symbolicHotkey", 160),
        ("Move Left a Space", "symbolicHotkey", 79),
        ("Move Right a Space", "symbolicHotkey", 81),
        ("Smart Zoom", "smartZoom", 0),
        ("Back", "navigationSwipe", 1),
        ("Forward", "navigationSwipe", 2),
        ("Middle Click", "mouseButton", 3),
    ]

    static let availableDragEffects: [(name: String, variant: String)] = [
        ("Scroll & Navigate", "twoFingerSwipe"),
        ("Spaces & Mission Control", "threeFingerSwipe"),
        ("Rotate & Zoom", "rotateZoom"),
        ("Volume & Brightness", "volumeBrightness"),
        ("Notification Center", "notificationCenter"),
        ("Move Window", "windowMove"),
    ]

    static let availableScrollEffects: [(name: String, variant: String)] = [
        ("Zoom In or Out", "zoom"),
        ("Rotate", "rotate"),
        ("Desktop & Launchpad", "fourFingerPinch"),
    ]

    /// Generate a unique key for matching overrides
    var matchKey: String {
        switch triggerType {
        case "drag": return "drag-\(button)"
        case "scroll": return "scroll-\(button)"
        default: return "button-\(button)-\(duration)-\(level)"
        }
    }
}

// MARK: - Global Remap Entry (for the first menu)

/// Represents a parsed global remap entry for display in the "+" menu
private struct GlobalRemapEntry {
    var displayString: String
    var triggerType: String  // "button", "drag", "scroll"
    var button: Int
    var duration: String
    var level: Int
    var effectType: String
    var effectVariant: Int
    var effectVariantString: String

    var matchKey: String {
        switch triggerType {
        case "drag": return "drag-\(button)"
        case "scroll": return "scroll-\(button)"
        default: return "button-\(button)-\(duration)-\(level)"
        }
    }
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

        /// Coalesce writes. Debounce so we persist once shortly after the user settles.
        let bundleID = row.bundleID
        pendingSpeedSave?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self = self else { return }
            self.pendingSpeedSave = nil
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

    // MARK: Button Override Actions — New 2-Step Flow

    /// Read global remaps and return parsed entries for display
    private func readGlobalRemapEntries() -> [GlobalRemapEntry] {
        let globalRemaps = Config.shared().config["Remaps"] as? NSArray ?? NSArray()
        var entries: [GlobalRemapEntry] = []

        for item in globalRemaps {
            guard let dict = item as? NSDictionary else { continue }

            // Button trigger
            if let trigger = dict["trigger"] as? NSDictionary,
               let btn = trigger["button"] as? Int,
               let duration = trigger["duration"] as? String,
               let level = trigger["level"] as? Int {

                guard let effect = dict["effect"] as? NSDictionary else { continue }
                let effectType = effect["type"] as? String ?? ""
                var effectVariant = 0
                var effectVariantStr = ""
                switch effectType {
                case "symbolicHotkey":
                    effectVariant = effect["variant"] as? Int ?? 0
                case "mouseButton":
                    effectVariant = effect["button"] as? Int ?? 0
                case "navigationSwipe":
                    effectVariantStr = effect["variant"] as? String ?? ""
                case "smartZoom":
                    break
                default:
                    effectVariant = effect["variant"] as? Int ?? 0
                }
                let effectName = ButtonRemapOverride.effectName(forType: effectType, variant: effectVariant, variantString: effectVariantStr)

                let triggerName: String
                if duration == "hold" {
                    triggerName = "Hold"
                } else if level > 1 {
                    triggerName = "Click ×\(level)"
                } else {
                    triggerName = "Click"
                }

                let display = "Button \(btn) \(triggerName) → \(effectName)"
                entries.append(GlobalRemapEntry(
                    displayString: display,
                    triggerType: "button",
                    button: btn,
                    duration: duration,
                    level: level,
                    effectType: effectType,
                    effectVariant: effectVariant,
                    effectVariantString: effectVariantStr
                ))
            }
            // Drag trigger
            else if let triggerStr = dict["trigger"] as? String, triggerStr == "dragTrigger" {
                let modifiers = dict["modifiers"] as? NSDictionary
                let buttonMods = modifiers?["buttonModifiers"] as? NSArray
                let firstMod = buttonMods?.firstObject as? NSDictionary
                let btn = firstMod?["button"] as? Int ?? 0
                let lvl = firstMod?["level"] as? Int ?? 1
                guard btn > 0 else { continue }

                // Actual format: {"modifiedDragType": "twoFingerSwipe"}
                let effect = dict["effect"] as? NSDictionary
                let effectVariantStr = effect?["modifiedDragType"] as? String ?? ""
                let effectName = ButtonRemapOverride.dragEffectName(forVariant: effectVariantStr)

                let display = "Button \(btn) + Drag → \(effectName)"
                entries.append(GlobalRemapEntry(
                    displayString: display,
                    triggerType: "drag",
                    button: btn,
                    duration: "click",
                    level: lvl,
                    effectType: "modifiedDragType",
                    effectVariant: 0,
                    effectVariantString: effectVariantStr
                ))
            }
            // Scroll trigger
            else if let triggerStr = dict["trigger"] as? String, triggerStr == "scrollTrigger" {
                let modifiers = dict["modifiers"] as? NSDictionary
                let buttonMods = modifiers?["buttonModifiers"] as? NSArray
                let firstMod = buttonMods?.firstObject as? NSDictionary
                let btn = firstMod?["button"] as? Int ?? 0
                let lvl = firstMod?["level"] as? Int ?? 1
                guard btn > 0 else { continue }

                // Actual format: {"modifiedScrollEffectModification": "zoom"}
                let effect = dict["effect"] as? NSDictionary
                let effectVariantStr = effect?["modifiedScrollEffectModification"] as? String ?? ""
                let effectName = ButtonRemapOverride.scrollEffectName(forVariant: effectVariantStr)

                let display = "Button \(btn) + Scroll → \(effectName)"
                entries.append(GlobalRemapEntry(
                    displayString: display,
                    triggerType: "scroll",
                    button: btn,
                    duration: "click",
                    level: lvl,
                    effectType: "modifiedScrollEffectModification",
                    effectVariant: 0,
                    effectVariantString: effectVariantStr
                ))
            }
        }

        return entries
    }

    @objc private func addButtonOverride() {
        guard let row = selectedRow() else { return }

        let globalEntries = readGlobalRemapEntries()
        if globalEntries.isEmpty { return }

        // Build set of already-overridden match keys
        let overriddenKeys = Set(row.buttonRemapOverrides.map { $0.matchKey })

        let menu = NSMenu()
        menu.autoenablesItems = false

        for (idx, entry) in globalEntries.enumerated() {
            let item = NSMenuItem(title: entry.displayString, action: #selector(globalRemapSelected(_:)), keyEquivalent: "")
            item.target = self
            item.tag = idx
            item.representedObject = entry as AnyObject

            // Gray out already-overridden entries
            if overriddenKeys.contains(entry.matchKey) {
                item.isEnabled = false
                item.title = "\(entry.displayString) ✓"
            }

            menu.addItem(item)
        }

        if menu.items.allSatisfy({ !$0.isEnabled }) {
            let allDone = NSMenuItem(title: NSLocalizedString("apps-tab.all-overridden", value: "All actions already overridden", comment: ""), action: nil, keyEquivalent: "")
            allDone.isEnabled = false
            menu.insertItem(allDone, at: 0)
            menu.insertItem(NSMenuItem.separator(), at: 1)
        }

        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: 0), in: addOverrideBtn)
    }

    /// Step 1 complete — user picked a global remap. Now show replacement effects.
    @objc private func globalRemapSelected(_ sender: NSMenuItem) {
        guard let row = selectedRow() else { return }

        // Recover the GlobalRemapEntry from representedObject — stored as fields in the tag
        let globalEntries = readGlobalRemapEntries()
        guard sender.tag >= 0 && sender.tag < globalEntries.count else { return }
        let entry = globalEntries[sender.tag]

        let menu = NSMenu()
        menu.autoenablesItems = false

        // Add "Disable (remove)" at the top
        let disableItem = NSMenuItem(title: NSLocalizedString("apps-tab.disable-effect", value: "Disable (remove)", comment: ""), action: #selector(replacementEffectSelected(_:)), keyEquivalent: "")
        disableItem.target = self
        disableItem.representedObject = ["entry": entry, "action": "disable"] as [String: Any]
        menu.addItem(disableItem)
        menu.addItem(NSMenuItem.separator())

        switch entry.triggerType {
        case "drag":
            for effect in ButtonRemapOverride.availableDragEffects {
                let item = NSMenuItem(title: effect.name, action: #selector(replacementEffectSelected(_:)), keyEquivalent: "")
                item.target = self
                item.representedObject = [
                    "entry": entry,
                    "action": "replace",
                    "effectType": "modifiedDragType",
                    "effectVariantString": effect.variant
                ] as [String: Any]
                // Gray out the current effect
                if effect.variant == entry.effectVariantString {
                    item.state = .on
                }
                menu.addItem(item)
            }
        case "scroll":
            for effect in ButtonRemapOverride.availableScrollEffects {
                let item = NSMenuItem(title: effect.name, action: #selector(replacementEffectSelected(_:)), keyEquivalent: "")
                item.target = self
                item.representedObject = [
                    "entry": entry,
                    "action": "replace",
                    "effectType": "modifiedScrollEffectModification",
                    "effectVariantString": effect.variant
                ] as [String: Any]
                if effect.variant == entry.effectVariantString {
                    item.state = .on
                }
                menu.addItem(item)
            }
        default:
            // Button trigger — use availableEffects
            for effect in ButtonRemapOverride.availableEffects {
                let item = NSMenuItem(title: effect.name, action: #selector(replacementEffectSelected(_:)), keyEquivalent: "")
                item.target = self
                item.representedObject = [
                    "entry": entry,
                    "action": "replace",
                    "effectType": effect.type,
                    "effectVariant": effect.variant,
                    "effectVariantString": effect.type == "navigationSwipe" ? (effect.variant == 1 ? "left" : "right") : ""
                ] as [String: Any]
                // Gray out the current effect
                if effect.type == entry.effectType && effect.variant == entry.effectVariant {
                    item.state = .on
                } else if effect.type == "navigationSwipe" && entry.effectType == "navigationSwipe" {
                    let entryDir = entry.effectVariantString
                    let effectDir = effect.variant == 1 ? "left" : "right"
                    if entryDir == effectDir { item.state = .on }
                }
                menu.addItem(item)
            }
        }

        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: 0), in: addOverrideBtn)
    }

    /// Step 2 complete — user picked a replacement effect. Create the override and save.
    @objc private func replacementEffectSelected(_ sender: NSMenuItem) {
        guard let row = selectedRow(),
              let info = sender.representedObject as? [String: Any],
              let entry = info["entry"] as? GlobalRemapEntry,
              let action = info["action"] as? String else { return }

        let override: ButtonRemapOverride

        if action == "disable" {
            // Create an override with __remove marker — but we'll handle this differently:
            // For "Disable", we create an override that sets the effect to a no-op.
            // Actually, per the config format, we set effect to ["__remove": true] to remove it.
            // But our model doesn't support that directly. Instead, store a special effectType.
            override = ButtonRemapOverride(
                triggerType: entry.triggerType,
                button: entry.button,
                duration: entry.duration,
                level: entry.level,
                effectType: "__remove",
                effectVariant: 0,
                effectVariantString: ""
            )
        } else {
            // Replace with new effect
            switch entry.triggerType {
            case "drag":
                let effectType = info["effectType"] as? String ?? "modifiedDragType"
                let effectVariantStr = info["effectVariantString"] as? String ?? ""
                override = ButtonRemapOverride(
                    triggerType: "drag",
                    button: entry.button,
                    effectType: effectType,
                    effectVariantString: effectVariantStr
                )
            case "scroll":
                let effectType = info["effectType"] as? String ?? "modifiedScrollEffectModification"
                let effectVariantStr = info["effectVariantString"] as? String ?? ""
                override = ButtonRemapOverride(
                    triggerType: "scroll",
                    button: entry.button,
                    effectType: effectType,
                    effectVariantString: effectVariantStr
                )
            default:
                let effectType = info["effectType"] as? String ?? ""
                let effectVariant = info["effectVariant"] as? Int ?? 0
                let effectVariantStr = info["effectVariantString"] as? String ?? ""
                override = ButtonRemapOverride(
                    triggerType: "button",
                    button: entry.button,
                    duration: entry.duration,
                    level: entry.level,
                    effectType: effectType,
                    effectVariant: effectVariant,
                    effectVariantString: effectVariantStr
                )
            }
        }

        // Remove existing override for same trigger if any
        row.buttonRemapOverrides.removeAll { $0.matchKey == override.matchKey }
        row.buttonRemapOverrides.append(override)
        buttonOverrideTableView.reloadData()
        saveToConfig()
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
