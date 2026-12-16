import SwiftUI

/// Settings > Styles: the instructions for Rewrite in the selected-text menu and after a dictation, and the
/// provider that runs them. Every change is written at once.
struct StylesSettingsView: View {
    private let settings: SettingsStorage

    @State private var styles: [RewriteStyle]
    @State private var expanded: String?
    @State private var deleted: (style: RewriteStyle, index: Int)?
    @State private var provider: RewriteProvider?
    @State private var installed = Set(RewriteProvider.allCases)
    @State private var models: [String] = []
    @State private var model = ""
    @State private var keepsReady: Bool
    @State private var dictationStyle: String
    @State private var offerDictation: [String]
    @State private var offerTranslation: [String]

    init(settings: SettingsStorage = .shared) {
        self.settings = settings
        _styles = State(initialValue: settings.rewriteStyles)
        _provider = State(initialValue: settings.rewriteProvider)
        _model = State(initialValue: settings.rewriteProvider.map(settings.rewriteModel) ?? "")
        _keepsReady = State(initialValue: settings.rewriteKeepsProviderReady)
        _dictationStyle = State(initialValue: settings.rewriteDictationStyleID ?? "")
        _offerDictation = State(initialValue: settings.rewriteOfferStyleIDs(translation: false))
        _offerTranslation = State(initialValue: settings.rewriteOfferStyleIDs(translation: true))
    }

    var body: some View {
        PageScaffold(
            title: "Styles",
            subtitle: "Instructions that Diduny uses to rewrite text. Items marked AI send the text to a language model."
        ) {
            Button("New style", action: addStyle)
                .buttonStyle(.bordered)
                .accessibilityIdentifier("styles.new")
        } content: {
            VStack(alignment: .leading, spacing: 0) {
                if styles.isEmpty {
                    SettingsLineRow(title: "No styles. Create one or restore the standard styles.") { EmptyView() }
                }
                ForEach($styles) { $style in
                    StyleRow(
                        style: $style, isExpanded: expanded == style.id, defaultProvider: provider, installed: installed,
                        onToggle: { expanded = expanded == style.id ? nil : style.id },
                        onDuplicate: { duplicate(style) }, onDelete: { delete(style) }
                    )
                }
                if let deleted {
                    SettingsLineRow(title: "Style “\(deleted.style.name)” deleted", kind: .button) {
                        Button("Put back", action: putBack)
                            .buttonStyle(.bordered)
                            .accessibilityIdentifier("styles.putBack")
                    }
                }
                group("AI")
                providerRows
                group("Dictation")
                SettingsLineRow(
                    title: "Style after dictation",
                    caption: "Diduny rewrites the recognized text with this style before it pastes.",
                    kind: .popUp
                ) {
                    Picker("Style after dictation", selection: $dictationStyle) {
                        Text("No style").tag("")
                        ForEach(styles.filter(\.isUsable)) { Text(verbatim: "\($0.emoji) \($0.name)").tag($0.id) }
                    }
                    .labelsHidden().fixedSize()
                    .accessibilityIdentifier("styles.dictationStyle")
                }
                SettingsLineRow(
                    title: "Offer after dictation",
                    caption: "After the text is pasted, Diduny offers these styles next to it. Press → to open them.",
                    kind: .popUp
                ) { offerMenu($offerDictation, id: "styles.offerDictation") }
                SettingsLineRow(
                    title: "Offer after voice translation",
                    caption: "The same offer after a voice translation is pasted.",
                    kind: .popUp
                ) { offerMenu($offerTranslation, id: "styles.offerTranslation") }
                group("Standard styles")
                SettingsLineRow(
                    title: "Restore standard styles",
                    caption: "Brings back the seven standard styles with their original text. Your own styles stay.",
                    kind: .button, showsHairline: false
                ) {
                    Button("Restore") {
                        styles = RewriteStyle.restoringStandard(styles, ukrainian: RewritePrompt.interfaceIsUkrainian)
                        deleted = nil
                    }
                    .buttonStyle(.bordered)
                    .accessibilityIdentifier("styles.restore")
                }
            }
        }
        .onChange(of: styles) { _, new in
            // The first show writes nothing: the standard styles follow the interface language until a change.
            if new != settings.rewriteStyles { settings.rewriteStyles = new }
        }
        .onChange(of: dictationStyle) { _, new in settings.rewriteDictationStyleID = new.isEmpty ? nil : new }
        .onChange(of: offerDictation) { _, new in settings.setRewriteOfferStyleIDs(new, translation: false) }
        .onChange(of: offerTranslation) { _, new in settings.setRewriteOfferStyleIDs(new, translation: true) }
        .onChange(of: provider) { _, new in
            settings.rewriteProvider = new
            providerChanged()
        }
        .onChange(of: model) { _, new in
            guard let provider, new != settings.rewriteModel(for: provider) else { return }
            settings.setRewriteModel(new, for: provider)
            RewriteService.warm(settings: settings)
        }
        .onChange(of: keepsReady) { _, new in
            settings.rewriteKeepsProviderReady = new
            RewriteService.warm(settings: settings)
        }
        .task {
            installed = await RewriteEngine.shared.installed()
            await loadModels()
        }
    }

    /// The styles offered after a paste: any number of them, none turns the offer off.
    private func offerMenu(_ ids: Binding<[String]>, id: String) -> some View {
        let chosen = SelectionActionRules.offeredStyles(ids: ids.wrappedValue, from: styles)
        return Menu {
            ForEach(styles.filter(\.isUsable)) { style in
                Toggle(isOn: Binding(
                    get: { ids.wrappedValue.contains(style.id) },
                    set: { isOn in ids.wrappedValue = ids.wrappedValue.filter { $0 != style.id } + (isOn ? [style.id] : []) }
                )) { Text(verbatim: "\(style.emoji) \(style.name)") }
            }
        } label: {
            if chosen.isEmpty { Text("No style") } else { Text(verbatim: chosen.map { "\($0.emoji) \($0.name)" }.joined(separator: ", ")) }
        }
        .fixedSize()
        .accessibilityIdentifier(id)
    }

    /// Group heading (spec 4.10), as on General.
    private func group(_ title: LocalizedStringKey) -> some View {
        Text(title)
            .font(DS.Font.groupHeading)
            .foregroundStyle(DS.Palette.text)
            .padding(.top, 18)
            .padding(.bottom, 2)
            .accessibilityAddTraits(.isHeader)
    }

    @ViewBuilder private var providerRows: some View {
        SettingsLineRow(title: "AI provider", caption: providerCaption, kind: .popUp) {
            Picker("AI provider", selection: $provider) {
                Text("Not chosen").tag(RewriteProvider?.none)
                ForEach(RewriteProvider.allCases) { item in
                    if installed.contains(item) {
                        Text(verbatim: item.title).tag(RewriteProvider?.some(item))
                    } else {
                        Text("\(item.title) (not installed)").tag(RewriteProvider?.some(item)).disabled(true)
                    }
                }
            }
            .labelsHidden().fixedSize()
            .accessibilityIdentifier("styles.provider")
        }
        if provider != nil {
            SettingsLineRow(
                title: "Model",
                caption: provider == .ollama && models.isEmpty ? "No downloaded models"
                    : "Diduny gets the list of models from the provider.",
                kind: .popUp
            ) {
                Picker("Model", selection: $model) {
                    Text("Default").tag("")
                    ForEach(Array(Set(models + [model]).subtracting([""])).sorted(), id: \.self) { Text(verbatim: $0).tag($0) }
                }
                .labelsHidden().fixedSize()
                .accessibilityIdentifier("styles.model")
            }
            SettingsLineRow(
                title: "Keep the provider ready",
                caption: "Diduny starts it with the app, so the first request does not wait for the start.",
                kind: .toggle
            ) {
                SettingsSwitch(title: "Keep the provider ready", isOn: $keepsReady)
                    .accessibilityIdentifier("styles.keepsReady")
            }
        }
    }

    private var providerCaption: LocalizedStringKey {
        switch provider {
        case nil: "Diduny sends text to no model until you choose a provider."
        case .ollama: "The model runs on this Mac. The text does not leave it."
        case let provider?: "Diduny runs \(provider.title) on this Mac and uses your subscription."
        }
    }

    private func providerChanged() {
        models = []
        model = provider.map(settings.rewriteModel) ?? ""
        RewriteService.warm(settings: settings)
        Task { await loadModels() }
    }

    private func loadModels() async {
        guard let provider else { return }
        model = settings.rewriteModel(for: provider)
        let loaded = await RewriteEngine.shared.models(for: provider)
        if provider == self.provider { models = loaded }
    }

    private func addStyle() {
        let style = RewriteStyle(id: UUID().uuidString, emoji: RewriteStyle.newEmoji, name: String(localized: "New style"), instruction: "")
        styles.append(style)
        expanded = style.id
    }

    private func duplicate(_ style: RewriteStyle) {
        guard let index = styles.firstIndex(of: style) else { return }
        let copy = style.copy
        styles.insert(copy, at: index + 1)
        expanded = copy.id
    }

    private func delete(_ style: RewriteStyle) {
        guard let index = styles.firstIndex(of: style) else { return }
        deleted = (styles.remove(at: index), index)
        if dictationStyle == style.id { dictationStyle = "" }
    }

    private func putBack() {
        guard let deleted else { return }
        styles.insert(deleted.style, at: min(deleted.index, styles.count))
        self.deleted = nil
    }
}

/// One style: emoji and name, and under the expander its editor.
private struct StyleRow: View {
    @Binding var style: RewriteStyle
    let isExpanded: Bool
    let defaultProvider: RewriteProvider?
    let installed: Set<RewriteProvider>
    let onToggle: () -> Void
    let onDuplicate: () -> Void
    let onDelete: () -> Void

    @FocusState private var emojiFocused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: DS.Space.md) {
                Text(verbatim: style.emoji)
                    .font(.system(size: 16))
                    .frame(width: 22)
                Text(verbatim: style.name)
                    .font(DS.Font.body)
                    .foregroundStyle(DS.Palette.text)
                    .lineLimit(1)
                Spacer(minLength: DS.Space.lg)
                Text(style.showsInMenu && style.isUsable ? LocalizedStringKey("In the menu") : LocalizedStringKey("Hidden"))
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
                ExpanderButton(isExpanded: isExpanded, accessibilityLabel: "\(style.name) options", action: onToggle)
            }
            .padding(.vertical, 9)
            .contentShape(Rectangle())
            .onTapGesture(perform: onToggle)
            .accessibilityIdentifier("styles.row.\(style.id)")
            if isExpanded { editor }
            Rectangle().fill(DS.Palette.line).frame(height: 1)
        }
    }

    private var editor: some View {
        VStack(alignment: .leading, spacing: DS.Space.sm) {
            HStack(spacing: DS.Space.sm) {
                // One emoji; a click opens the system emoji panel.
                TextField("Style emoji", text: Binding(
                    get: { style.emoji }, set: { style.emoji = $0.last.map(String.init) ?? "" }
                ))
                .multilineTextAlignment(.center)
                .frame(width: 40)
                .focused($emojiFocused)
                .onChange(of: emojiFocused) { _, focused in
                    if focused { NSApp.orderFrontCharacterPalette(nil) }
                }
                .accessibilityIdentifier("styles.emoji")
                TextField("Style name", text: $style.name)
                    .accessibilityIdentifier("styles.name")
            }
            TextField("Describe what to do with the text", text: $style.instruction, axis: .vertical)
                .lineLimit(3 ... 10)
                .accessibilityIdentifier("styles.instruction")
            if !style.isUsable {
                Text("A style with no instruction does not show in the menu.")
                    .font(DS.Font.meta)
                    .foregroundStyle(DS.Palette.secondary)
            }
            SettingsLineRow(title: "Show in the selected-text menu", caption: "The style is in the Rewrite list.", kind: .toggle) {
                SettingsSwitch(title: "Show in the selected-text menu", isOn: $style.showsInMenu)
            }
            SettingsLineRow(title: "Provider for this style", kind: .popUp, showsHairline: false) {
                Picker("Provider for this style", selection: $style.provider) {
                    if let defaultProvider {
                        Text("Default (\(defaultProvider.title))").tag(String?.none)
                    } else {
                        Text("Default").tag(String?.none)
                    }
                    ForEach(RewriteProvider.allCases.filter(installed.contains)) { Text(verbatim: $0.title).tag(String?.some($0.rawValue)) }
                }
                .labelsHidden().fixedSize()
            }
            HStack(spacing: DS.Space.sm) {
                Button("Duplicate", action: onDuplicate)
                Button("Delete", action: onDelete)
            }
            .buttonStyle(.bordered)
        }
        .textFieldStyle(.roundedBorder)
        .padding(.leading, 22 + DS.Space.md)
        .padding(.bottom, DS.Space.md)
    }
}
