import SwiftUI

struct RecordingRowView: View {
    let recording: Recording
    let onOpen: () -> Void
    let onTranscribe: () -> Void
    let onDelete: () -> Void
    var onProcessRecovery: (() -> Void)?
    var onSaveRecoveryAudio: (() -> Void)?
    var isSelectionMode = false
    var isSelected = false
    var onToggleSelection: (() -> Void)?
    var isOpenInDetail = false
    /// "Part 2" under its group row in the List; the row then shows no type badge.
    var partTitle: String?
    /// The group this recording is in, shown in a searched or filtered List.
    var groupName: String?

    @State private var playbackService = AudioPlaybackService.shared
    @State private var queueService = RecordingQueueService.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var didCopy = false
    @State private var copyConfirmation: Task<Void, Never>?

    /// Progress while this recording is the queue's current item.
    private var queueProgress: QueueProgress? {
        guard recording.status == .processing else { return nil }
        return queueService.progress(for: recording.id) ?? board.work(for: recording.id, kind: .transcription)?.progress
    }

    @State private var board = ProcessingBoard.shared

    /// "Writing notes, part 1 of 2." while notes are written for this recording.
    private var notesWork: String? {
        guard let work = board.work(for: recording.id, kind: .notes) else { return nil }
        if case let .writing(part, total) = work.notes, total > 1 {
            return String(localized: "Writing notes, part \(part) of \(total).")
        }
        return work.notes == .checking ? String(localized: "Checking the notes against the transcript.") : String(localized: "Writing notes.")
    }

    private var isPlaying: Bool {
        playbackService.playingRecordingId == recording.id && playbackService.isPlaying
    }

    var body: some View {
        HStack(spacing: 12) {
            if isSelectionMode {
                selectionButton
            }

            playButton

            Button(action: onOpen) {
                rowContent
            }
            .buttonStyle(.pressScale)

            if !isSelectionMode {
                actionButtons
            }

            Spacer(minLength: 8)

            metaColumn
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 11)
        .background(isOpenInDetail ? DS.Palette.tint : Color.clear)
        .contentShape(Rectangle())
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(isOpenInDetail ? .isSelected : [])
    }

    // MARK: - Subviews

    private var rowContent: some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 6) {
                Text(rowTitle)
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundColor(.primary)
                    .lineLimit(1)
                if partTitle == nil { typeBadge }
                if recording.recoverySource != nil {
                    recoveredBadge
                }
                if recording.status == .needsRecovery {
                    needsProcessingBadge
                }
                if recording.status == .recording {
                    recordingBadge
                }
                if recording.status == .processing {
                    ProgressView()
                        .controlSize(.small)
                        .scaleEffect(0.7)
                        .frame(width: 14, height: 14)
                }
            }
            if let meeting = recording.calendarMeeting {
                calendarLine(meeting)
            }
            if let groupName {
                Text("Group: \(groupName)")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)
                    .lineLimit(1)
            }
            if let queueProgress {
                progressLine(queueProgress)
            } else if let notesWork {
                Text(notesWork)
                    .font(.system(size: 12))
                    .foregroundColor(.secondary)
                    .lineLimit(1)
            } else {
                Text(previewText)
                    .font(.system(size: 12))
                    .foregroundColor(previewColor)
                    .lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .contentShape(Rectangle())
    }

    private func progressLine(_ progress: QueueProgress) -> some View {
        let line = QueueProgressFormatter.rowLine(progress)
        let fraction = QueueProgressFormatter.barFraction(progress)
        return VStack(alignment: .leading, spacing: 3) {
            Text(line)
                .font(.system(size: 12))
                .foregroundColor(.secondary)
                .monospacedDigit()
                .lineLimit(1)
            if let fraction {
                ProgressView(value: fraction)
                    .progressViewStyle(.linear)
                    .controlSize(.mini)
                    .tint(Color("BrandAccentDeep"))
                    .frame(maxWidth: 240)
                    .animation(reduceMotion ? nil : .easeOut(duration: 0.3), value: fraction)
                    .accessibilityHidden(true)
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityLabel(Text(line))
    }

    private var isReadOnly: Bool {
        RecordingsLibraryStorage.shared.isOtherBuildRecording(recording.id)
    }

    private var selectionButton: some View {
        Button {
            onToggleSelection?()
        } label: {
            Label {
                Text(isSelected ? "Deselect recording" : "Select recording")
            } icon: {
                Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                    .font(.system(size: 17, weight: .semibold))
                    .foregroundColor(isSelected ? Color("BrandAccentDeep") : .secondary)
                    .frame(width: 24, height: 24)
            }
            .labelStyle(.iconOnly)
        }
        .buttonStyle(.pressScale)
        // The other build's recordings are read-only here, so they cannot be selected.
        .disabled(isReadOnly)
        .help(isReadOnly ? "Recorded in the other Diduny build. It cannot be selected here."
            : isSelected ? "Deselect recording" : "Select recording")
        .accessibilityLabel(Text(isSelected ? "Deselect recording" : "Select recording"))
        .accessibilityHint(isReadOnly ? Text("Recorded in the other Diduny build. It cannot be selected here.") : Text(""))
        .accessibilityIdentifier(isSelected ? "Recording selected" : "Recording not selected")
    }

    private var playButton: some View {
        let canPlay = RecordingsLibraryStorage.shared.hasPlayableAudio(for: recording)
        let label = isPlaying ? String(localized: "Pause recording") : String(localized: "Play recording")
        return Button {
            guard canPlay else { return }
            playbackService.togglePlayback(
                recordingId: recording.id,
                fileURL: RecordingsLibraryStorage.shared.audioFileURL(for: recording),
                trimRange: recording.trimRange
            )
        } label: {
            Label {
                Text(label)
            } icon: {
                ZStack {
                    Circle()
                        .fill(Color(.quaternaryLabelColor).opacity(0.12))
                        .frame(width: 32, height: 32)
                    Image(systemName: isPlaying ? "pause.fill" : "play.fill")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundColor(canPlay ? Color("BrandAccentDeep") : .secondary)
                        .offset(x: isPlaying ? 0 : 1)
                }
            }
            .labelStyle(.iconOnly)
        }
        .buttonStyle(.pressScale)
        .disabled(!canPlay)
        .help(canPlay ? label : String(localized: "Audio not ready yet"))
        .accessibilityLabel(Text(canPlay ? label : String(localized: "Audio not ready yet")))
        .accessibilityIdentifier(label)
    }

    private var typeBadge: some View {
        Text(recording.libraryDisplayName)
            .font(.system(size: 11, weight: .medium))
            .foregroundColor(recording.libraryBrandColor)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(recording.libraryBrandColor.opacity(0.12), in: Capsule())
    }

    private var recoveredBadge: some View {
        Text("Recovered")
            .font(.system(size: 11, weight: .medium))
            .foregroundColor(.orange)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(Color.orange.opacity(0.12), in: Capsule())
    }

    private var needsProcessingBadge: some View {
        Text("Needs processing")
            .font(.system(size: 11, weight: .medium))
            .foregroundColor(.red)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(Color.red.opacity(0.12), in: Capsule())
    }

    private var recordingBadge: some View {
        Text("Recording")
            .font(.system(size: 11, weight: .medium))
            .foregroundColor(.green)
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(Color.green.opacity(0.12), in: Capsule())
    }

    /// Calendar colour, calendar name and the people of the linked meeting.
    private func calendarLine(_ meeting: CalendarMeeting) -> some View {
        HStack(spacing: 5) {
            Circle().fill(meeting.calendarColorRGB.map { Color(rgb: $0) } ?? Color.secondary)
                .frame(width: 7, height: 7).accessibilityHidden(true)
            Text(verbatim: [meeting.calendarTitle, meeting.attendees.map { CalendarMeeting.attendeeSummary($0) }]
                .compactMap { $0 }.joined(separator: " · "))
                .lineLimit(1)
        }
        .font(.system(size: 11))
        .foregroundColor(.secondary)
    }

    private var actionButtons: some View {
        HStack(spacing: 4) {
            if recording.status == .needsRecovery {
                if let onProcessRecovery {
                    RecordingActionButton(
                        systemName: "arrow.triangle.2.circlepath",
                        label: String(localized: "Process recovery"),
                        action: onProcessRecovery
                    )
                }
                if let onSaveRecoveryAudio {
                    RecordingActionButton(
                        systemName: "square.and.arrow.down",
                        label: String(localized: "Save audio only"),
                        action: onSaveRecoveryAudio
                    )
                }
            } else {
                switch Self.primaryAction(for: recording) {
                case .copy:
                    RecordingActionButton(
                        systemName: didCopy ? "checkmark" : "doc.on.doc",
                        label: didCopy ? String(localized: "Copied") : String(localized: "Copy transcript")
                    ) {
                        // The text is built when pressed, not on every row render (LIB-2).
                        guard let text = Self.copyText(for: recording) else { return }
                        ClipboardService.shared.copy(text: text, behavior: recording.type.clipboardCopyBehavior)
                        copyConfirmation?.cancel()
                        withAnimation(reduceMotion ? nil : .easeOut(duration: 0.16)) { didCopy = true }
                        copyConfirmation = Task { @MainActor in
                            try? await Task.sleep(for: .seconds(1.2))
                            guard !Task.isCancelled else { return }
                            withAnimation(reduceMotion ? nil : .easeOut(duration: 0.16)) { didCopy = false }
                        }
                    }
                case .transcribe:
                    RecordingActionButton(
                        systemName: "text.bubble",
                        label: String(localized: "Transcribe recording"),
                        action: onTranscribe
                    )
                case .hidden:
                    EmptyView()
                }
            }

            RecordingActionButton(
                systemName: "trash",
                label: String(localized: "Delete recording"),
                isDestructive: true,
                action: onDelete
            )
        }
    }

    private var metaColumn: some View {
        VStack(alignment: .trailing, spacing: 2) {
            Text(formattedDuration)
                .font(.system(size: 12, weight: .medium, design: .monospaced))
                .foregroundColor(.primary)
            Text(relativeDay)
                .font(.system(size: 11))
                .foregroundColor(.secondary)
        }
        .frame(width: 76, alignment: .trailing)
    }

    // MARK: - Computed

    enum PrimaryAction: Equatable {
        case hidden
        case transcribe
        case copy
    }

    /// The row's main action button, next to Delete. Builds no text.
    static func primaryAction(for recording: Recording) -> PrimaryAction {
        switch recording.status {
        case .processing, .recording, .needsRecovery: .hidden
        default: recording.hasDisplayTranscript ? .copy : .transcribe
        }
    }

    /// What Copy puts on the clipboard: the transcript as shown, built at press time.
    static func copyText(for recording: Recording) -> String? {
        recording.displayTranscriptText
    }

    private var rowTitle: String { partTitle ?? Self.title(for: recording) }

    /// The recording's own name (the person's title, the linked meeting, the imported file);
    /// otherwise its type and the time it was recorded.
    static func title(for recording: Recording) -> String {
        if let specificTitle = recording.specificTitle { return specificTitle }
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm"
        let start = formatter.string(from: recording.createdAt)
        let timeRange: String = if recording.status == .recording {
            "\(start)–…"
        } else if let ended = recording.resolvedEndedAt {
            "\(start)–\(formatter.string(from: ended))"
        } else {
            start
        }
        switch recording.type {
        case .voice: return "Voice note — \(timeRange)"
        case .translation: return "Translation — \(timeRange)"
        case .meeting: return "Meeting — \(timeRange)"
        case .meetingTranslation: return "Meeting translation — \(timeRange)"
        case .fileTranscription: return "File — \(timeRange)"
        }
    }

    private var previewText: String {
        if recording.status == .recording {
            return recording.statusDetail ?? String(localized: "Recording…")
        }
        if recording.status == .needsRecovery {
            return recording.recoveryFailureMessage ?? String(localized: "Needs processing — recover audio from this session")
        }
        if recording.status == .processing {
            return queueService.isQueued(recording.id)
                ? String(localized: "Queued")
                : String(localized: "Transcribing...")
        }
        if recording.status == .failed {
            return recording.errorMessage ?? String(localized: "Transcription failed")
        }
        if let text = recording.transcriptionText, !text.isEmpty {
            return text
        }
        return "No transcription yet"
    }

    private var previewColor: Color {
        recording.status == .failed || recording.recoveryFailureMessage != nil
            ? .red
            : .secondary
    }

    private var formattedDuration: String { Self.durationText(recording.effectiveDurationSeconds) }

    static func durationText(_ seconds: Double) -> String {
        let total = Int(seconds)
        let h = total / 3600
        let m = (total % 3600) / 60
        let s = total % 60
        if h > 0 { return String(format: "%d:%02d:%02d", h, m, s) }
        return String(format: "%d:%02d", m, s)
    }

    private var relativeDay: String { Self.dayText(recording.createdAt) }

    static func dayText(_ date: Date) -> String {
        let cal = Calendar.current
        let now = Date()
        if cal.isDateInToday(date) {
            let f = DateFormatter()
            f.dateFormat = "HH:mm"
            return "Today, \(f.string(from: date))"
        }
        if cal.isDateInYesterday(date) { return "Yesterday" }
        let daysAgo = cal.dateComponents([.day], from: date, to: now).day ?? 0
        if daysAgo < 7 {
            let f = DateFormatter()
            f.dateFormat = "EEE"
            return f.string(from: date)
        }
        let f = DateFormatter()
        f.dateStyle = .short
        f.timeStyle = .none
        return f.string(from: date)
    }
}

private struct RecordingActionButton: View {
    let systemName: String
    let label: String
    var isDestructive = false
    let action: () -> Void

    private var tint: Color {
        isDestructive ? .red : Color("BrandAccentDeep")
    }

    var body: some View {
        Button(role: isDestructive ? .destructive : nil, action: action) {
            Label {
                Text(label)
            } icon: {
                Image(systemName: systemName)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(tint)
                    .contentTransition(.symbolEffect(.replace))
                    .frame(width: 28, height: 28)
                    .background(Color(.quaternaryLabelColor).opacity(0.10), in: Circle())
            }
            .labelStyle(.iconOnly)
        }
        .buttonStyle(.pressScale)
        .help(label)
        .accessibilityLabel(Text(label))
        .accessibilityIdentifier(label)
    }
}
