import AppKit
import KeyboardShortcuts
import SwiftUI

/// Modes grid columns (design-spec 7.11, D11): 150 / 1.1 fr / 1 fr / 162 / 26, gap 10.
/// Mode rows have no 162 column: their keys are in the "Start" line under the row.
enum ModesGrid {
    static let modeColumn: CGFloat = 150
    static let shortcutColumn: CGFloat = 162
    static let gap: CGFloat = 10
    static let engineShare: CGFloat = 1.1
    /// Expanded options start under the Engine column (`.mdet`).
    static let detailIndent: CGFloat = modeColumn + gap
    static let detailFieldWidth: CGFloat = 200
    static let rowPadding: CGFloat = 10
    static let cellMinHeight: CGFloat = 30

    /// Engine and second-choice widths for the content width (1.1 : 1 of what is left).
    static func flexibleWidths(total: CGFloat, hasShortcutColumn: Bool = true) -> (engine: CGFloat, second: CGFloat) {
        let shortcut = hasShortcutColumn ? shortcutColumn + gap : 0
        let rest = max(total - modeColumn - shortcut - DS.Size.expander - gap * 3, 0)
        let engine = rest * engineShare / (engineShare + 1)
        return (engine, rest - engine)
    }
}

/// One mode row (design-spec 4.11): name, engine field with caption, second choice, expander, and under
/// them the "Start" line. A click on the row opens its options, as the expander does.
struct ModeRow<Second: View>: View {
    let job: STTJob
    let title: String
    let symbol: String
    let widths: (engine: CGFloat, second: CGFloat)
    @Bindable var model: ModesViewModel
    let shortcut: KeyboardShortcuts.Name?
    /// Files and URLs: "⇧⌘B", a fixed menu command, shown disabled (05 2.1).
    var fixedShortcut: String?
    @ViewBuilder var second: () -> Second

    @State private var isHovered = false
    /// Bumped when a shortcut changes in an options row or in the table below.
    @State private var refresh = 0

    private var id: String { "modes.\(job.rawValue)" }

    var body: some View {
        VStack(alignment: .leading, spacing: ModesGrid.rowPadding) {
            columns
            startLine
                .font(DS.Font.meta)
                .foregroundStyle(DS.Palette.secondary)
                .lineLimit(1)
                .padding(.leading, ModesGrid.detailIndent)
        }
        .padding(.vertical, ModesGrid.rowPadding)
        .frame(maxWidth: .infinity, alignment: .leading)
        .contentShape(Rectangle())
        .onTapGesture { model.toggleExpander(job) }
        .onHover { isHovered = $0 }
        .onReceive(NotificationCenter.default.publisher(for: UserDefaults.didChangeNotification).receive(on: DispatchQueue.main)) { _ in
            refresh += 1
        }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("modes.row.\(job.rawValue)")
    }

    private var columns: some View {
        HStack(alignment: .top, spacing: ModesGrid.gap) {
            HStack(spacing: DS.Space.sm) {
                Image(systemName: symbol)
                    .font(.system(size: DS.Size.symbolTile))
                    .foregroundStyle(DS.Palette.accent)
                    .accessibilityHidden(true)
                Text(verbatim: title)
                    .font(DS.Font.headline)
                    .foregroundStyle(DS.Palette.text)
                    .accessibilityAddTraits(.isHeader)
            }
            .frame(width: ModesGrid.modeColumn, alignment: .leading)
            .frame(minHeight: ModesGrid.cellMinHeight)

            VStack(alignment: .leading, spacing: 3) {
                engineField
                Text(verbatim: model.caption(for: job))
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .accessibilityIdentifier("\(id).engine.caption")
                if job == .meetingTranslation {
                    Text("Only Diduny Cloud translates meetings live. Needs a subscription.")
                        .font(DS.Font.meta)
                        .foregroundStyle(DS.Palette.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .accessibilityIdentifier("\(id).engine.note")
                }
            }
            .frame(width: widths.engine, alignment: .leading)

            // Color.clear keeps the column when a mode has no second choice (EmptyView takes no space).
            ZStack(alignment: .leading) {
                Color.clear.frame(height: 1)
                second()
            }
            .frame(width: widths.second, alignment: .leading)

            if job == .file {
                Color.clear.frame(width: DS.Size.expander, height: DS.Size.expander)
            } else {
                ExpanderButton(isExpanded: model.expandedJob == job, accessibilityLabel: "\(title) options", isHighlighted: isHovered) {
                    model.toggleExpander(job)
                }
                .padding(.top, 2)
                .accessibilityIdentifier("\(id).expand")
            }
        }
    }

    @ViewBuilder private var engineField: some View {
        let segment = job == .meeting ? model.startsIn : nil
        let value = model.engineName(model.engine(for: job))
        if job == .meeting {
            PickerField(label: nil, value: value, identifier: "\(id).engine") {
                model.meetingMenu()
            } onPick: { model.pickMeeting($0) }
        } else if model.isStatic(job: job, segment: segment) {
            PickerField(staticLabel: nil, value: value, identifier: "\(id).engine")
        } else {
            PickerField(label: nil, value: value, identifier: "\(id).engine") {
                model.engineMenu(job: job, segment: segment)
            } onPick: { model.pickEngine($0, job: job) }
        }
    }

    /// "Start: [keys]". Dictation and Translation show the quick key (`ModeStartLine`); their long
    /// shortcut is set in the options. The meeting modes keep the recorder here.
    @ViewBuilder private var startLine: some View {
        HStack(spacing: DS.Space.sm) {
            if job == .dictation || job == .dictationTranslation {
                quickStart
            } else {
                Text("Start:")
                if let fixedShortcut {
                    ShortcutField(shortcut: fixedShortcut, rowLabel: title)
                        .disabled(true)
                        .accessibilityIdentifier("\(id).shortcut")
                } else if let shortcut {
                    ModeShortcutRecorder(name: shortcut, rowLabel: title)
                        .fixedSize(horizontal: true, vertical: false)
                        .accessibilityIdentifier("\(id).shortcut")
                }
            }
        }
    }

    private var quickStart: some View {
        let _ = refresh
        let store = SettingsShortcutsStore()
        let parts = ModeStartLine.parts(
            pushToTalk: model.pushToTalk(for: job),
            shortcut: shortcut.flatMap { KeyboardShortcuts.getShortcut(for: $0)?.description },
            send: ModeStartLine.sendKeys(
                store.keys(for: .forceSubmit), pressCount: store.pressCount(for: .forceSubmit), enabled: store.isEnabled(.forceSubmit)
            )
        )
        return HStack(spacing: DS.Space.sm) {
            ForEach(Array(parts.enumerated()), id: \.offset) { _, part in
                switch part {
                case .start: Text("Start:")
                // In a narrow window the words are cut, not the keys.
                case let .key(keys): ShortcutField(shortcut: keys, rowLabel: title).layoutPriority(1)
                case .setShortcut: ShortcutField(shortcut: nil, rowLabel: title).layoutPriority(1)
                case .orHold: Text("or hold")
                case .hold: Text("hold")
                case .stopSameKey: Text("· Stop: same key")
                case .stopRelease: Text("· Stop: release")
                case .send: Text("· Send:")
                }
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("\(id).shortcut")
    }
}

/// `ShortcutField` with the invisible `KeyboardShortcuts` recorder laid over it (spec 4.14 building blocks).
/// The recorder handles Escape (keeps the old value) and ignores a modifier alone.
struct ModeShortcutRecorder: View {
    let name: KeyboardShortcuts.Name
    let rowLabel: String
    var onChange: () -> Void = {}

    @State private var isRecording = false
    @State private var refresh = 0

    var body: some View {
        let _ = refresh
        ShortcutField(shortcut: KeyboardShortcuts.getShortcut(for: name)?.description, rowLabel: rowLabel, isRecording: isRecording)
            .overlay {
                RecorderOverlay(name: name, isRecording: $isRecording) {
                    refresh += 1
                    onChange()
                }
                .accessibilityHidden(true)
            }
            // The same shortcut can be set in another field of the page.
            .onReceive(NotificationCenter.default.publisher(for: UserDefaults.didChangeNotification).receive(on: DispatchQueue.main)) { _ in
                refresh += 1
            }
    }

    private struct RecorderOverlay: NSViewRepresentable {
        let name: KeyboardShortcuts.Name
        @Binding var isRecording: Bool
        let onChange: () -> Void

        func makeNSView(context _: Context) -> Container {
            Container(name: name, onRecording: { isRecording = $0 }, onChange: onChange)
        }

        func updateNSView(_ view: Container, context _: Context) {
            view.recorder.shortcutName = name
        }

        final class Container: NSView {
            let recorder: KeyboardShortcuts.RecorderCocoa
            private var observers: [NSObjectProtocol] = []
            private let onRecording: (Bool) -> Void

            init(name: KeyboardShortcuts.Name, onRecording: @escaping (Bool) -> Void, onChange: @escaping () -> Void) {
                recorder = KeyboardShortcuts.RecorderCocoa(for: name) { _ in onChange() }
                self.onRecording = onRecording
                super.init(frame: .zero)
                recorder.alphaValue = 0.01
                recorder.focusRingType = .none
                addSubview(recorder)
                let center = NotificationCenter.default
                observers = [
                    center.addObserver(forName: NSControl.textDidBeginEditingNotification, object: recorder, queue: .main) { _ in onRecording(true) },
                    center.addObserver(forName: NSControl.textDidEndEditingNotification, object: recorder, queue: .main) { _ in onRecording(false) },
                ]
            }

            @available(*, unavailable)
            required init?(coder _: NSCoder) { fatalError("init(coder:) is not used") }

            deinit { observers.forEach(NotificationCenter.default.removeObserver) }

            override var mouseDownCanMoveWindow: Bool { false }
            override func hitTest(_ point: NSPoint) -> NSView? {
                bounds.contains(convert(point, from: superview)) ? self : nil
            }

            override func mouseDown(with _: NSEvent) {
                if window?.makeFirstResponder(recorder) == true { onRecording(true) }
            }

            override func layout() {
                super.layout()
                recorder.frame = bounds
            }
        }
    }
}
