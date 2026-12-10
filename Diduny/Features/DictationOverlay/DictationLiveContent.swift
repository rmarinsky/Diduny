import SwiftUI

/// Dictation and dictation translation (Option C compact 2-zone layout): single-row Output + Engine
/// route bar with inline audio level meter, caption line, then a 128 pt transcript or calm box.
struct DictationLiveContent: View {
    let store: LiveDictationOverlayStore
    let onSelectOutput: (DictationOutput) -> Void

    var body: some View {
        let state = store.panelState
        VStack(alignment: .leading, spacing: DS.Panel.blockGap) {
            compactRouteBar
            if let caption = state.caption {
                captionLine(caption)
            }
            if let line = store.dictationSwitchLine {
                LivePanelCaption(text: line)
                    .accessibilityIdentifier("livePanel.engineSwitchLine")
            }
            switch state.body {
            case .transcript:
                TranscriptBox(height: DS.Size.transcriptDictationCompact) {
                    LiveTranscriptContent(store: store)
                }
            case let .calm(title, detail):
                CalmBox(
                    title: LocalizedStringKey(title),
                    detail: LocalizedStringKey(detail),
                    height: DS.Size.transcriptDictationCompact
                )
            }
        }
    }

    private var compactRouteBar: some View {
        HStack(spacing: DS.Space.xs) {
            outputField
            Text("·")
                .font(DS.Font.caption)
                .foregroundStyle(DS.Palette.secondary)
                .accessibilityHidden(true)
            engineField
            Spacer(minLength: DS.Space.xs)
            inlineAudioMeter
        }
        .padding(.horizontal, 6)
        .frame(height: 34)
        .background(DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.box, style: .continuous))
    }

    private var inlineAudioMeter: some View {
        Group {
            if store.phase == .recording {
                LiveAudioMeter(level: store.audioLevel, color: DS.Palette.accent)
                    .frame(width: 26, height: 18)
            } else {
                Image(systemName: phaseSymbol)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(store.phase == .pasted ? DS.Palette.ok : DS.Palette.accent)
                    .frame(width: 26, height: 18)
            }
        }
        .accessibilityElement()
        .accessibilityLabel(Text("Audio level"))
        .accessibilityIdentifier("livePanel.waveform")
    }

    private var phaseSymbol: String {
        switch store.phase {
        case .pasted: "checkmark"
        case .error: "exclamationmark"
        default: store.panelState.icon
        }
    }

    /// Interactive while the caller offers switching (`outputOptions`), else it states the output.
    @ViewBuilder
    private var outputField: some View {
        if !store.outputOptions.isEmpty, store.canStop {
            PickerField(
                label: nil,
                value: store.selectedOutput.label,
                layout: .compactInline,
                identifier: "livePanel.output",
                menu: { store.outputMenu },
                onPick: { id in
                    if let output = DictationOutputMenu.output(forRowID: id) { onSelectOutput(output) }
                }
            )
        } else {
            PickerField(staticLabel: nil, value: outputLabel, layout: .compactInline, identifier: "livePanel.output")
        }
    }

    private var outputLabel: String {
        if store.outputOptions.isEmpty, case let .translation(target) = store.mode {
            return DictationOutput.translation(targetLanguage: target).label
        }
        return store.selectedOutput.label
    }

    /// A picker while the recording runs (WP-64): a pick switches the engine and keeps the text so far.
    @ViewBuilder
    private var engineField: some View {
        if store.canSwitchDictationEngine {
            PickerField(
                label: nil,
                value: store.sessionEngine?.name ?? "",
                layout: .compactInline,
                menuAlignment: .trailing,
                identifier: "livePanel.engine",
                menu: { store.dictationEngineMenu },
                onPick: { store.pickDictationEngine(rowID: $0) }
            )
        } else {
            PickerField(
                staticLabel: nil,
                value: store.sessionEngine?.name ?? "",
                layout: .compactInline,
                identifier: "livePanel.engine"
            )
        }
    }

    /// The caption, and "Set by voice · Undo" after a spoken command (01 Q18 default).
    private func captionLine(_ caption: String) -> some View {
        HStack(spacing: DS.Space.sm) {
            LivePanelCaption(text: caption)
            if store.voiceCommand != nil {
                Spacer(minLength: 0)
                HStack(spacing: 4) {
                    Text("Set by voice ·").foregroundStyle(DS.Palette.secondary)
                    InlineLink(title: "Undo") { onSelectOutput(store.pickedOutput) }
                        .help("Keep the original output; the command words stay in the text.")
                }
                .font(DS.Font.meta)
                .fixedSize()
            }
        }
    }
}

/// Two stacked fields side by side, 0.95 : 1.05, 6 apart (design-spec 3.4 `.pair`).
struct LivePairLayout: Layout {
    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache _: inout ()) -> CGSize {
        let widths = widths(proposal.width ?? 226)
        let height = zip(subviews, widths).map { $0.sizeThatFits(ProposedViewSize(width: $1, height: nil)).height }.max() ?? 0
        return CGSize(width: proposal.width ?? 226, height: height)
    }

    func placeSubviews(in bounds: CGRect, proposal _: ProposedViewSize, subviews: Subviews, cache _: inout ()) {
        var x = bounds.minX
        for (subview, width) in zip(subviews, widths(bounds.width)) {
            subview.place(at: CGPoint(x: x, y: bounds.minY), proposal: ProposedViewSize(width: width, height: bounds.height))
            x += width + 6
        }
    }

    private func widths(_ total: CGFloat) -> [CGFloat] {
        PanelControlsLayout.widths(available: total, weights: [0.95, 1.05], spacing: 6)
    }
}
