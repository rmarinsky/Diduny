import SwiftUI

struct HistoryPaletteView: View {
    static let width: CGFloat = 420

    @Bindable var model: HistoryPaletteModel
    @State private var listVisible = false
    @FocusState private var searchFocused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let entries = model.entries
        let selectedID = model.selected?.id
        VStack(spacing: 0) {
            // Search field
            HStack(spacing: DS.Space.sm) {
                Image(systemName: "magnifyingglass")
                    .foregroundStyle(DS.Palette.secondary)
                    .accessibilityHidden(true)
                TextField("Search the clipboard", text: $model.query, prompt: Text("Search text and apps"))
                    .textFieldStyle(.plain)
                    .font(DS.Font.body)
                    .focused($searchFocused)
                    .onSubmit { model.pickSelected() }
                    // The panel is kept between openings, so the field takes the keys each time it becomes key.
                    .onReceive(NotificationCenter.default.publisher(for: NSWindow.didBecomeKeyNotification)) { _ in
                        searchFocused = true
                    }
                    .onAppear { searchFocused = true }
                if !model.query.isEmpty {
                    Button {
                        model.query = ""
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(DS.Palette.secondary)
                    }
                    .buttonStyle(.pressScale)
                }
            }
            .padding(.horizontal, DS.Space.md)
            .padding(.vertical, 10)

            Divider()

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
                Divider()
            }

            // Results
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(entries) { entry in
                            ClipboardMenuRowView(
                                entry: entry, thumbnailURL: model.thumbnailURL(for: entry), isSelected: entry.id == selectedID
                            ) { model.pick(entry) }
                        }
                    }
                    .padding(.horizontal, DS.Space.xs + 1)
                }
                .onChange(of: selectedID) { _, id in
                    if let id { proxy.scrollTo(id) }
                }
                .opacity(listVisible ? 1 : 0)
                .onAppear {
                    withAnimation(reduceMotion ? nil : .easeOut(duration: 0.12)) { listVisible = true }
                }
            }
            .frame(height: CGFloat(model.visibleRows) * ClipboardMenuList.rowHeight)
            .overlay {
                if entries.isEmpty, !model.isOff || !model.query.isEmpty {
                    Text(model.query.isEmpty ? "Nothing copied yet" : "No results")
                        .font(DS.Font.caption)
                        .foregroundStyle(DS.Palette.secondary)
                }
            }

            Divider()

            // Footer
            HStack {
                Text("\(entries.count) item(s)")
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
            .padding(.vertical, 6)
        }
        .frame(width: Self.width)
    }
}
