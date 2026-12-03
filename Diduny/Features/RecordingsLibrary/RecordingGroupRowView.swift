import SwiftUI

/// A group made with "Group" as one row of the List. The triangle shows its parts; the row opens the group.
struct RecordingGroupRowView: View {
    let name: String
    let parts: [Recording]
    let isExpanded: Bool
    let onToggleExpanded: () -> Void
    let onOpen: () -> Void
    var isOpenInDetail = false
    /// Set in selection mode: how many parts are selected.
    var selectedCount: Int?
    var onToggleSelection: (() -> Void)?

    private var duration: String {
        RecordingRowView.durationText(parts.reduce(0) { $0 + $1.effectiveDurationSeconds })
    }

    var body: some View {
        HStack(spacing: 12) {
            Button(action: onToggleExpanded) {
                Image(systemName: "chevron.right")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundColor(.secondary)
                    .rotationEffect(.degrees(isExpanded ? 90 : 0))
                    .frame(width: 16, height: 16)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help(isExpanded ? "Hide parts" : "Show parts")
            .accessibilityLabel(Text(isExpanded ? "Hide parts" : "Show parts"))
            .accessibilityIdentifier("recordings.group.disclosure")

            if let selectedCount { selectionButton(selectedCount) }

            Button(action: onOpen) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(name)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(.primary)
                        .lineLimit(1)
                    Text("\(parts.count) parts, \(duration) in total")
                        .font(.system(size: 12))
                        .foregroundColor(.secondary)
                        .lineLimit(1)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
            }
            .buttonStyle(.pressScale)

            Spacer(minLength: 8)

            VStack(alignment: .trailing, spacing: 2) {
                Text(duration)
                    .font(.system(size: 12, weight: .medium, design: .monospaced))
                    .foregroundColor(.primary)
                if let first = parts.first {
                    Text(RecordingRowView.dayText(first.createdAt))
                        .font(.system(size: 11))
                        .foregroundColor(.secondary)
                }
            }
            .frame(width: 76, alignment: .trailing)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 11)
        .background(isOpenInDetail ? DS.Palette.tint : Color.clear)
        .contentShape(Rectangle())
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(isOpenInDetail ? .isSelected : [])
        .accessibilityIdentifier("recordings.group.row")
    }

    private func selectionButton(_ selectedCount: Int) -> some View {
        let all = selectedCount == parts.count
        return Button {
            onToggleSelection?()
        } label: {
            Image(systemName: all ? "checkmark.circle.fill" : selectedCount > 0 ? "minus.circle.fill" : "circle")
                .font(.system(size: 17, weight: .semibold))
                .foregroundColor(selectedCount > 0 ? Color("BrandAccentDeep") : .secondary)
                .frame(width: 24, height: 24)
        }
        .buttonStyle(.pressScale)
        .help(all ? "Deselect all parts" : "Select all parts")
        .accessibilityLabel(Text(all ? "Deselect all parts" : "Select all parts"))
    }
}
