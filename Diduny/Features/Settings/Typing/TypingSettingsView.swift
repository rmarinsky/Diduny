import PapugaKit
import SwiftUI

/// Settings > Typing > Layout fixes: fixes text typed in the wrong keyboard layout (the Papuga engine).
struct TypingSettingsView: View {
    @State private var model: TypingSettingsModel
    private let presenter: FloatingSurfacePresenter
    private let vocabulary: VocabularyStore = .shared
    private let accessibilityTimer = Timer.publish(every: 1, on: .main, in: .common).autoconnect()

    init(model: TypingSettingsModel? = nil, presenter: FloatingSurfacePresenter = .shared) {
        _model = State(initialValue: model ?? TypingSettingsModel())
        self.presenter = presenter
    }

    var body: some View {
        PageScaffold(title: "Layout fixes", subtitle: "Fixes text typed in the wrong keyboard layout.") {
            VStack(alignment: .leading, spacing: 0) {
                statusRow
                fixRows
                group("Selected text")
                selectionRows
                group("Apps")
                SettingsLineRow(
                    title: "Apps where fixes are off",
                    caption: LocalizedStringKey(model.appsCaption),
                    kind: .button
                ) {
                    TypingAppsButton(model: model, presenter: presenter)
                }
                .accessibilityIdentifier("typing.apps")
                group("Shortcuts")
                TypingShortcutRows()
                group("Vocabulary")
                SettingsLineRow(
                    title: "Add words I keep typing to Vocabulary",
                    caption: "Only words seen several times. Nothing from password fields. Sent to Diduny Cloud only as hints for cloud dictation.",
                    kind: .toggle
                ) {
                    SettingsSwitch(title: "Add words I keep typing to Vocabulary", isOn: Binding(
                        get: { model.learnVocabulary }, set: { model.setLearnVocabulary($0) }
                    ))
                    .accessibilityIdentifier("typing.learnVocabulary")
                }
                SettingsLineRow(title: "Words and names", kind: .button) {
                    Text(TypingSettingsModel.vocabularyCount(
                        terms: vocabulary.termCount,
                        waiting: vocabulary.pendingCount
                    ))
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
                    .monospacedDigit()
                    Button("Open Vocabulary") { MainWindowController.shared.showWindow(section: .vocabulary) }
                        .buttonStyle(.bordered)
                        .accessibilityIdentifier("typing.openVocabulary")
                }
                group("Typing speed")
                SettingsLineRow(
                    title: "Typing speed",
                    caption: "Used to count the time saved in Overview.",
                    kind: .button,
                    showsHairline: false
                ) {
                    Text("\(String(format: "%.0f", model.typingSpeedWordsPerMinute)) WPM")
                        .font(DS.Font.meta)
                        .foregroundStyle(DS.Palette.secondary)
                        .monospacedDigit()
                        .accessibilityIdentifier("typing.typingSpeed")
                    Button("Typing test") { MainWindowController.shared.showWindow(section: .typingTest) }
                        .buttonStyle(.bordered)
                        .accessibilityIdentifier("typing.typingTest")
                }
            }
        }
        .onAppear { model.reload() }
        // Accessibility may have been allowed in System Settings.
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            model.reload()
        }
        .onReceive(accessibilityTimer) { _ in model.refreshAccessibility() }
        .onReceive(NotificationCenter.default.publisher(for: .typingSpeedSettingsChanged)) { _ in
            model.reload()
        }
    }

    /// Group heading (spec 4.10): 18 above, 15 semibold, 2 below, as on General.
    private func group(_ title: LocalizedStringKey) -> some View {
        Text(title)
            .font(DS.Font.groupHeading)
            .foregroundStyle(DS.Palette.text)
            .padding(.top, 18)
            .padding(.bottom, 2)
            .accessibilityAddTraits(.isHeader)
    }

    @ViewBuilder private var statusRow: some View {
        switch model.status {
        case .accessibilityNeeded:
            SettingsLineRow(
                title: "Accessibility",
                caption: "Needed to fix what you type. Not allowed yet.",
                kind: .button
            ) {
                Button("Open System Settings") {
                    PermissionManager.shared.openSystemSettingsForPermission(.accessibility)
                }
                .buttonStyle(.bordered)
                .accessibilityIdentifier("typing.accessibility.open")
            }
            .accessibilityIdentifier("typing.status.accessibility")
        case .startFailed:
            SettingsLineRow(title: "Diduny could not start watching the keyboard.", kind: .button) {
                Button("Try again") { model.tryAgain() }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("typing.startFailed.tryAgain")
            }
            .accessibilityIdentifier("typing.status.startFailed")
        case .papugaRunning:
            SettingsLineRow(title: "Papuga is running. Diduny fixes typing only while Papuga is closed.") {
                EmptyView()
            }
            .accessibilityIdentifier("typing.status.papugaRunning")
        case nil:
            EmptyView()
        }
    }

    @ViewBuilder private var selectionRows: some View {
        SettingsLineRow(
            title: "Show a button when I select text",
            caption: "Translate, switch layout or add to Vocabulary from any app.",
            kind: .toggle
        ) {
            SettingsSwitch(title: "Show a button when I select text", isOn: Binding(
                get: { model.selectionButtonEnabled }, set: { model.setSelectionButtonEnabled($0) }
            ))
            .accessibilityIdentifier("typing.selectionButton")
        }
        SettingsLineRow(title: "Button size", caption: "The logo and the words change together.", kind: .button) {
            GapSlider(value: Binding(
                get: { model.selectionButtonScale }, set: { model.selectionButtonScale = $0 }
            ), in: SelectionActionRules.buttonScales, step: 0.1) { editing in
                if !editing { model.saveSelectionButtonScale() }
            }
            .controlSize(.small)
            .frame(width: 129)
            .accessibilityLabel(Text("Button size"))
            .accessibilityIdentifier("typing.selectionButtonScale")
            Text(verbatim: "\(Int((model.selectionButtonScale * 100).rounded()))%")
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                .monospacedDigit()
                .frame(minWidth: 36, alignment: .trailing)
        }
        .disabled(!model.selectionButtonEnabled)
        SettingsLineRow(
            title: "Apps where the button is off",
            caption: model.selectionHiddenApps.isEmpty ? "The button works in every app." : nil
        ) {
            EmptyView()
        }
        ForEach(model.selectionHiddenApps, id: \.self) { bundleID in
            HStack(spacing: DS.Space.lg) {
                Text(verbatim: model.selectionAppName(bundleID))
                    .font(DS.Font.content)
                    .foregroundStyle(DS.Palette.text)
                Spacer(minLength: 0)
                Button("Remove") { model.removeSelectionHiddenApp(bundleID) }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("typing.selectionHiddenApps.remove.\(bundleID)")
            }
            .padding(.leading, DS.Space.md)
            .frame(minHeight: 32)
        }
    }

    @ViewBuilder private var fixRows: some View {
        SettingsLineRow(title: "Fix wrong-layout text as I type", kind: .toggle) {
            SettingsSwitch(title: "Fix wrong-layout text as I type", isOn: Binding(
                get: { model.enabled }, set: { model.setEnabled($0) }
            ))
            .accessibilityIdentifier("typing.enabled")
        }
        Group {
            SettingsLineRow(
                title: "How often to fix",
                caption: "Careful fixes only clear cases. More hints asks before unclear ones.",
                kind: .segmented
            ) {
                Picker("How often to fix", selection: Binding(
                    get: { model.sensitivity }, set: { model.setSensitivity($0) }
                )) {
                    Text("Careful").tag(AutoFixSensitivityPreset.careful)
                    Text("Balanced").tag(AutoFixSensitivityPreset.balanced)
                    Text("More hints").tag(AutoFixSensitivityPreset.moreHints)
                }
                .pickerStyle(.segmented).labelsHidden().fixedSize()
                .accessibilityIdentifier("typing.sensitivity")
            }
            SettingsLineRow(title: "Switch the keyboard layout after a fix", kind: .toggle) {
                SettingsSwitch(title: "Switch the keyboard layout after a fix", isOn: Binding(
                    get: { model.switchLayoutAfterFix }, set: { model.setSwitchLayoutAfterFix($0) }
                ))
                .accessibilityIdentifier("typing.switchLayoutAfterFix")
            }
            SettingsLineRow(title: "Show an undo hint at the cursor", kind: .toggle) {
                SettingsSwitch(title: "Show an undo hint at the cursor", isOn: Binding(
                    get: { model.undoHintEnabled }, set: { model.setUndoHintEnabled($0) }
                ))
                .accessibilityIdentifier("typing.undoHintEnabled")
            }
        }
        .disabled(model.optionsDisabled)
        // The row labels dim with their controls.
        .opacity(model.optionsDisabled ? DS.Field.disabledOpacity : 1)
    }
}

/// "Change": opens the apps popup on its floating surface, hung from the button.
private struct TypingAppsButton: View {
    let model: TypingSettingsModel
    let presenter: FloatingSurfacePresenter

    @State private var anchor = FloatingSurfaceAnchor()

    var body: some View {
        Button("Change") {
            guard let frame = anchor.screenFrame else { return }
            model.reload()
            presenter.togglePopup(
                owner: "typing.apps.change", name: "typing.apps", anchor: frame, parent: anchor.window,
                fromKeyboard: false
            ) { close in
                TypingAppsPopup(model: model, onClose: close)
            }
        }
        .floatingSurfaceAnchor(anchor)
        .accessibilityIdentifier("typing.apps.change")
    }
}

/// The apps popup: the languages Change popup (design-spec 4.9) with apps. Each tick is written at once.
struct TypingAppsPopup: View {
    let model: TypingSettingsModel
    let onClose: () -> Void

    @State private var query = ""

    var body: some View {
        PopupShell(
            icon: "macwindow", title: String(localized: "Apps where fixes are off"),
            subtitle: String(localized: "Diduny does not change what you type in these apps"),
            search: $query, bodyStyle: .list, onClose: onClose
        ) {
            let rows = ChangeLanguagesRows(
                chosen: model.disabledApps, all: model.appIDs, query: query, name: model.appName
            )
            VStack(alignment: .leading, spacing: 0) {
                if rows.isEmpty {
                    PickerMenuGroupHeader(title: PickerMenuModel.nothingFoundTitle, identifier: "popup.empty")
                }
                if !rows.chosen.isEmpty {
                    PickerMenuGroupHeader(title: String(localized: "Fixes are off in"), identifier: "popup.group.chosen")
                    ForEach(rows.chosen, id: \.self) { tickRow($0, isChosen: true) }
                }
                if !rows.rest.isEmpty {
                    PickerMenuGroupHeader(title: String(localized: "Other apps"), identifier: "popup.group.all")
                    ForEach(rows.rest, id: \.self) { tickRow($0, isChosen: false) }
                }
            }
        }
    }

    private func tickRow(_ bundleID: String, isChosen: Bool) -> some View {
        ChangeTickRow(name: model.appName(bundleID), code: bundleID, isChosen: isChosen, isEnabled: true) {
            model.toggleApp(bundleID)
        }
    }
}
