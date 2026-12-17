import AppKit
import SwiftUI

struct HistoryPaletteView: View {
    static let width: CGFloat = 610
    static let listWidth: CGFloat = 360
    static let previewWidth: CGFloat = 250

    @Bindable var model: HistoryPaletteModel
    @FocusState private var searchFocused: Bool
    @State private var copiedEntryID: UUID?

    private var listHeight: CGFloat {
        max(260, CGFloat(model.visibleRows) * ClipboardMenuList.rowHeight)
    }

    var body: some View {
        let entries = model.entries
        let selected = model.selected
        let selectedID = selected?.id
        VStack(spacing: 0) {
            searchBar

            Rectangle()
                .fill(DS.Palette.line)
                .frame(height: 1)

            if model.isOff {
                HStack(spacing: DS.Space.sm) {
                    Text("Clipboard history is off")
                        .foregroundStyle(DS.Palette.secondary)
                    Spacer(minLength: 0)
                    Button("Turn on in Settings") {
                        HistoryPaletteWindowController.shared.closeWindow()
                        MainWindowController.shared.showWindow(section: .general)
                    }
                    .buttonStyle(.pressScale)
                    .foregroundStyle(DS.Palette.accentText)
                }
                .font(DS.Font.caption)
                .padding(.horizontal, DS.Space.md)
                .padding(.vertical, 6)
                Rectangle()
                    .fill(DS.Palette.line)
                    .frame(height: 1)
            }

            HStack(spacing: 0) {
                listColumn(entries: entries, selectedID: selectedID)
                    .frame(width: Self.listWidth, height: listHeight)

                Rectangle()
                    .fill(DS.Palette.line)
                    .frame(width: 1, height: listHeight)

                previewColumn(entry: selected)
                    .frame(width: Self.previewWidth, height: listHeight)
            }

            Rectangle()
                .fill(DS.Palette.line)
                .frame(height: 1)

            footer(count: entries.count)
        }
        .frame(width: Self.width)
        .floatingGlassShell(cornerRadius: DS.Radius.floatingShell)
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("historyPalette")
    }

    private var searchBar: some View {
        HStack(spacing: DS.Space.sm) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(DS.Palette.secondary)
                .accessibilityHidden(true)
            TextField("Search the clipboard", text: $model.query, prompt: Text("Search text and apps"))
                .textFieldStyle(.plain)
                .font(DS.Font.body)
                .foregroundStyle(DS.Palette.text)
                .focused($searchFocused)
                .onAppear { searchFocused = true }
                .onChange(of: model.shownCount) { _, _ in searchFocused = true }
            if !model.query.isEmpty {
                Button {
                    model.query = ""
                } label: {
                    Image(systemName: "xmark.circle.fill")
                        .foregroundStyle(DS.Palette.secondary)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(Text("Clear search"))
            }
            PanelIconButton(kind: .close) {
                HistoryPaletteWindowController.shared.closeWindow()
            }
        }
        .padding(.horizontal, DS.Space.md)
        .padding(.vertical, 10)
        .contentShape(Rectangle())
        .gesture(
            DragGesture(minimumDistance: 3)
                .onChanged { _ in
                    if let event = NSApp.currentEvent, let window = event.window {
                        window.performDrag(with: event)
                    }
                }
        )
    }

    private func listColumn(entries: [ClipboardEntry], selectedID: UUID?) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(spacing: 2) {
                    ForEach(entries) { entry in
                        HistoryPaletteRowView(
                            entry: entry,
                            thumbnailURL: model.thumbnailURL(for: entry),
                            isSelected: entry.id == selectedID,
                            onHoverSelect: { model.select(entry) },
                            onPick: { model.pick(entry) }
                        )
                    }
                }
                .padding(6)
            }
            .onChange(of: selectedID) { _, id in
                if let id { proxy.scrollTo(id) }
            }
        }
        .overlay {
            if entries.isEmpty, !model.isOff || !model.query.isEmpty {
                Text(model.query.isEmpty ? "Nothing copied yet" : "No results")
                    .font(DS.Font.caption)
                    .foregroundStyle(DS.Palette.secondary)
            }
        }
    }

    @ViewBuilder
    private func previewColumn(entry: ClipboardEntry?) -> some View {
        if let entry {
            let row = ClipboardMenuRow(entry)
            VStack(alignment: .leading, spacing: DS.Space.sm) {
                Text(verbatim: row.subtitle)
                    .font(DS.Font.caption)
                    .foregroundStyle(DS.Palette.secondary)
                    .lineLimit(2)

                HistoryPreviewBody(entry: entry, imageURL: model.imageURL(for: entry))
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                    .floatingGlassWell(cornerRadius: DS.Radius.box)

                HStack(spacing: DS.Space.sm) {
                    Button {
                        model.pick(entry)
                    } label: {
                        Text("Paste")
                            .font(DS.Font.calloutStrong)
                            .foregroundStyle(Color.white)
                            .frame(maxWidth: .infinity, minHeight: 30)
                            .background(
                                DS.Palette.accentFill,
                                in: RoundedRectangle(cornerRadius: DS.Radius.panelButton, style: .continuous)
                            )
                    }
                    .buttonStyle(PressScaleButtonStyle())
                    .disabled(!row.isAvailable)

                    Button {
                        if model.copyOnly(entry) {
                            copiedEntryID = entry.id
                            Task {
                                try? await Task.sleep(for: .milliseconds(1200))
                                if copiedEntryID == entry.id { copiedEntryID = nil }
                            }
                        }
                    } label: {
                        Text(copiedEntryID == entry.id ? "Copied" : "Copy")
                            .font(DS.Font.calloutStrong)
                            .foregroundStyle(DS.Palette.text)
                            .padding(.horizontal, 12)
                            .frame(minHeight: 30)
                            .background(
                                DS.Palette.chip,
                                in: RoundedRectangle(cornerRadius: DS.Radius.panelButton, style: .continuous)
                            )
                    }
                    .buttonStyle(PressScaleButtonStyle())
                    .disabled(!row.isAvailable)
                }
            }
            .padding(DS.Panel.padding)
        } else {
            VStack {
                Spacer()
                Text("Select an item to preview")
                    .font(DS.Font.caption)
                    .foregroundStyle(DS.Palette.secondary)
                Spacer()
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .padding(DS.Panel.padding)
        }
    }

    private func footer(count: Int) -> some View {
        HStack(spacing: DS.Space.md) {
            Text("\(count) item(s)")
                .foregroundStyle(DS.Palette.secondary)
                .accessibilityIdentifier("historyPalette.footerCount")
            HStack(spacing: DS.Space.xs) {
                keyHint("↑↓")
                Text("Select")
            }
            .foregroundStyle(DS.Palette.secondary)
            HStack(spacing: DS.Space.xs) {
                keyHint("↵")
                Text("Paste")
            }
            .foregroundStyle(DS.Palette.secondary)
            Spacer()
            Button("View All") {
                HistoryPaletteWindowController.shared.closeWindow()
                MainWindowController.shared.showWindow(section: .clipboard)
            }
            .buttonStyle(.pressScale)
            .foregroundStyle(DS.Palette.accentText)
        }
        .font(DS.Font.caption)
        .padding(.horizontal, DS.Space.md)
        .padding(.vertical, 8)
        .contentShape(Rectangle())
        .onTapGesture {
            searchFocused = false
            NSApp.keyWindow?.makeFirstResponder(nil)
        }
        .simultaneousGesture(
            DragGesture(minimumDistance: 2)
                .onChanged { _ in
                    if let event = NSApp.currentEvent, let window = event.window {
                        window.performDrag(with: event)
                    }
                }
        )
    }

    private func keyHint(_ glyph: String) -> some View {
        Text(verbatim: glyph)
            .font(DS.Font.keycap)
            .foregroundStyle(DS.Palette.text)
            .padding(.horizontal, 5)
            .padding(.vertical, 2)
            .background(DS.Palette.chip, in: RoundedRectangle(cornerRadius: 4, style: .continuous))
    }
}

/// Refined inset row for the floating Clipboard History palette: soft tinted fill and left accent
/// bar on selection so thumbnails and timestamps stay calm and readable.
private struct HistoryPaletteRowView: View {
    let entry: ClipboardEntry
    let thumbnailURL: URL?
    let isSelected: Bool
    let onHoverSelect: () -> Void
    let onPick: () -> Void

    private let row: ClipboardMenuRow
    @State private var isHovered = false

    init(
        entry: ClipboardEntry,
        thumbnailURL: URL?,
        isSelected: Bool,
        onHoverSelect: @escaping () -> Void,
        onPick: @escaping () -> Void
    ) {
        self.entry = entry
        self.thumbnailURL = thumbnailURL
        self.isSelected = isSelected
        self.onHoverSelect = onHoverSelect
        self.onPick = onPick
        row = ClipboardMenuRow(entry)
    }

    var body: some View {
        Button(action: onPick) {
            HStack(spacing: DS.Space.sm) {
                leading
                VStack(alignment: .leading, spacing: 1) {
                    Text(verbatim: row.title)
                        .font(isSelected ? DS.Font.headline : DS.Font.body)
                        .foregroundStyle(row.isAvailable ? DS.Palette.text : DS.Palette.secondary)
                        .lineLimit(1)
                    Text(verbatim: row.subtitle)
                        .font(DS.Font.caption)
                        .foregroundStyle(DS.Palette.secondary)
                        .lineLimit(1)
                }
                Spacer(minLength: 0)
            }
            .padding(.leading, 10)
            .padding(.trailing, DS.Space.sm)
            .frame(height: ClipboardMenuList.rowHeight)
            .background(rowBackground)
            .overlay(alignment: .leading) {
                if isSelected && row.isAvailable {
                    RoundedRectangle(cornerRadius: 2, style: .continuous)
                        .fill(DS.Palette.accent)
                        .frame(width: 3, height: 24)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(!row.isAvailable)
        .onHover { hovering in
            isHovered = hovering
            // Selects at once; a rest before selecting (P-04-3) waits for the owner.
            if hovering && row.isAvailable {
                onHoverSelect()
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(row.title)
        .accessibilityValue(row.subtitle)
    }

    @ViewBuilder
    private var rowBackground: some View {
        let shape = RoundedRectangle(cornerRadius: DS.Radius.field, style: .continuous)
        if isSelected && row.isAvailable {
            shape.fill(DS.Palette.tint)
        } else if isHovered && row.isAvailable {
            shape.fill(DS.Palette.chip.opacity(0.6))
        } else {
            Color.clear
        }
    }

    @ViewBuilder
    private var leading: some View {
        switch entry.kind {
        case .image:
            HistoryRowThumbnail(url: thumbnailURL)
        case .files:
            Image(nsImage: NSWorkspace.shared.icon(forFile: entry.filePaths?.first ?? ""))
                .resizable()
                .frame(width: 24, height: 24)
                .frame(width: 36)
                .opacity(row.isAvailable ? 1 : 0.4)
        case .text, .diduny:
            Image(systemName: entry.kind == .diduny ? "waveform" : "doc.text")
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(isSelected ? DS.Palette.accent : DS.Palette.secondary)
                .frame(width: 36, height: 24)
                .background(
                    DS.Palette.box,
                    in: RoundedRectangle(cornerRadius: 4, style: .continuous)
                )
        }
    }
}

private struct HistoryRowThumbnail: View {
    let url: URL?
    @State private var image: NSImage?

    private var shape: RoundedRectangle {
        RoundedRectangle(cornerRadius: 4, style: .continuous)
    }

    var body: some View {
        ZStack {
            DS.Palette.box
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
            }
        }
        .frame(width: 36, height: 24)
        .clipShape(shape)
        .overlay(shape.strokeBorder(DS.Palette.line, lineWidth: 1))
        .task(id: url) {
            guard let url else { return }
            image = await Task.detached(priority: .utility) { NSImage(contentsOf: url) }.value
        }
    }
}

/// Live preview panel for the currently selected clipboard entry.
private struct HistoryPreviewBody: View {
    let entry: ClipboardEntry
    let imageURL: URL?

    @State private var fullImage: NSImage?
    /// Size of the image area, so the decode matches it.
    @State private var previewSize: CGSize = .zero

    var body: some View {
        switch entry.kind {
        case .image:
            VStack(alignment: .leading, spacing: DS.Space.sm) {
                ZStack {
                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                        .fill(DS.Palette.panel)
                    if let fullImage {
                        Image(nsImage: fullImage)
                            .resizable()
                            .aspectRatio(contentMode: .fit)
                            .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                    } else {
                        Image(systemName: "photo")
                            .font(.system(size: 22))
                            .foregroundStyle(DS.Palette.secondary)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(GeometryReader { proxy in
                    Color.clear
                        .onAppear { previewSize = proxy.size }
                        .onChange(of: proxy.size) { previewSize = proxy.size }
                })
                if let w = entry.pixelWidth, let h = entry.pixelHeight {
                    Text(verbatim: "\(w) × \(h) px")
                        .font(DS.Font.caption)
                        .foregroundStyle(DS.Palette.secondary)
                }
            }
            .padding(10)
            .task(id: entry.id) {
                fullImage = nil
                guard let imageURL else { return }
                // Decoded at the size it is shown (CLIP-1); a decode for a row left behind is dropped.
                let longest = max(previewSize.width, previewSize.height)
                let scale = NSScreen.main?.backingScaleFactor ?? 2
                let maxPixels = longest > 0 ? Int(longest * scale) : 1200
                let loaded = await ImageThumbnailLoader.load(imageURL, maxPixelSize: maxPixels)
                guard !Task.isCancelled else { return }
                fullImage = loaded
            }

        case .text, .diduny:
            // Up to 100 000 characters: TextKit 2 in its own scroll view, with the find bar (LIB-6).
            SelectableTextView(text: entry.text ?? "", font: DS.Font.contentNSFont, color: DS.Palette.textNSColor,
                               lineSpacing: DS.Font.LineSpacing.content, sizing: .scrolls, inset: 10)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)

        case .files:
            ScrollView(.vertical) {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(entry.filePaths ?? [], id: \.self) { path in
                        HStack(spacing: 6) {
                            Image(nsImage: NSWorkspace.shared.icon(forFile: path))
                                .resizable()
                                .frame(width: 18, height: 18)
                            Text(verbatim: URL(fileURLWithPath: path).lastPathComponent)
                                .font(DS.Font.callout)
                                .foregroundStyle(DS.Palette.text)
                                .lineLimit(1)
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(10)
            }
        }
    }
}
