import AppKit
import SwiftUI

/// Meetings > Busy blocks: the rules on the left, and on the right one real day that shows what they place.
struct BusyBlocksSettingsView: View {
    @State private var connection: CalendarConnection
    @State private var meetings: [CalendarMeeting] = []
    @State private var preview = CalendarBlocking.Preview()
    @State private var examplePreview = CalendarBlocking.Preview()
    /// The reload key of the shown preview; a preview for older settings does not count as loaded.
    @State private var loadedKey: String?
    @State private var retries = 0
    @State private var previewFailed = false
    @State private var selectedBlock: String?
    @State private var confirmOn = false
    @State private var confirmOff = false
    @State private var confirmLeftovers = false
    @State private var leftoversRemoved: Int?
    @State private var noteDraft = ""
    @State private var expandedAccountID: String?
    @FocusState private var noteFocused: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    static let rulesWidth: CGFloat = 380
    static let exampleMinWidth: CGFloat = 440

    init(connection: CalendarConnection = .shared) {
        _connection = State(initialValue: connection)
    }

    private var blocking: Bool { connection.configuration.blocking }
    /// Accounts that take part: their meetings block others, or they receive blocks.
    private var columns: [CalendarAccount] {
        connection.accounts.filter { $0.mainCalendarID != nil && (connection.isShown($0) || connection.blocks(into: $0)) }
    }

    /// Source accounts that have at least one eligible target account to block into.
    private var directionSources: [CalendarAccount] {
        connection.blockSourceAccounts.filter { !connection.eligibleBlockTargets(from: $0.id).isEmpty }
    }

    private var maxDirectionCount: Int {
        directionSources.reduce(0) { $0 + connection.eligibleBlockTargets(from: $1.id).count }
    }

    private var activeDirectionCount: Int {
        directionSources.reduce(0) { $0 + connection.activeBlockTargets(from: $1.id).count }
    }

    var body: some View {
        if connection.configuration.connected {
            ViewThatFits(in: .horizontal) {
                HStack(alignment: .top, spacing: DS.Space.xl) {
                    rules.frame(width: Self.rulesWidth)
                    example.frame(minWidth: Self.exampleMinWidth, maxWidth: .infinity)
                }
                VStack(alignment: .leading, spacing: DS.Space.lg) { rules; example }
            }
            .task(id: reloadKey + "#\(retries)") { await reload(reloadKey) }
        } else {
            EmptyState(
                icon: "calendar.badge.plus",
                title: "Connect your calendars",
                message: "Busy blocks need calendars. Connect them on the Calendar tab.",
                compact: true
            ) { EmptyView() }
        }
    }

    /// Everything that changes which blocks are placed.
    private var reloadKey: String {
        let c = connection.configuration
        let targetsKey = c.blockTargets.sorted { $0.key < $1.key }
            .map { $0.key + ":" + $0.value.sorted().joined(separator: ",") }
            .joined(separator: ";")
        return [String(c.skipFree), String(c.skipAllDay), String(c.skipDeclined), String(c.blockWeeks),
                c.noBlockAccounts.sorted().joined(separator: ","), targetsKey, c.selected.sorted().joined(separator: ","),
                c.mainCalendars.sorted { $0.key < $1.key }.map { $0.key + $0.value }.joined(separator: ","),
                String(c.noBlockEvents.count), String(connection.fetchedAt?.timeIntervalSince1970 ?? 0)].joined(separator: "|")
    }

    private var loaded: Bool { loadedKey == reloadKey }

    private func reload(_ key: String) async {
        loadedKey = nil // also when the settings return to an earlier key: wait for this read
        let result = await connection.blockPreview()
        guard !Task.isCancelled else { return }
        meetings = result?.meetings ?? []
        preview = result?.preview ?? .init()
        examplePreview = result?.example ?? .init()
        previewFailed = result == nil
        loadedKey = key
        if !examplePreview.blocks.contains(where: { $0.id == selectedBlock }) { selectedBlock = nil }
    }

    // MARK: - Rules

    private var rules: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsLineRow(title: "Block time in my other calendars", caption: switchCaption, kind: .toggle, showsHairline: false) {
                SettingsSwitch(title: "Block time in my other calendars", isOn: Binding(
                    get: { blocking },
                    set: { on in
                        if !on { confirmOff = true } else if preview.blocks.isEmpty { connection.setBlocking(true) } else { confirmOn = true }
                    }))
                    // Turning on needs two accounts and a read preview, so the count it confirms is real.
                    // Turning off stays possible, so blocks can always be removed.
                    .disabled(!blocking && (columns.count < 2 || !loaded || previewFailed))
            }
            .sheet(isPresented: $confirmOn) { addSheet }
            .confirmationDialog("Turn off Busy blocks?", isPresented: $confirmOff) {
                Button("Turn Off and Remove \(connection.blockCount) Blocks", role: .destructive) { connection.setBlocking(false) }
            } message: {
                Text("Diduny deletes its blocks from your calendars. People will see this time as free. Turn on again to place them back.")
            }
            if !directionSources.isEmpty {
                directionsGroup
                    .padding(.top, DS.Space.lg)
            }
            AudioSettingsGroup(title: "Rules") {
                SettingsLineRow(title: "What other people see", kind: .popUp) {
                    Picker("What other people see", selection: rule(\.blockNote)) {
                        Text("\"Busy\" and a short note").tag(true)
                        Text("Only \"Busy\"").tag(false)
                    }
                    .labelsHidden().fixedSize()
                }
                if connection.configuration.blockNote {
                    VStack(alignment: .leading, spacing: DS.Space.sm) {
                        VStack(alignment: .leading, spacing: 2) {
                            HStack(alignment: .firstTextBaseline, spacing: DS.Space.sm) {
                                Text("Note")
                                    .font(DS.Font.body)
                                    .foregroundStyle(DS.Palette.text)
                                Spacer(minLength: DS.Space.sm)
                                Text(verbatim: "\(noteDraft.count)/\(CalendarBlocking.noteLimit)")
                                    .font(DS.Font.caption.monospacedDigit())
                                    .foregroundStyle(DS.Palette.secondary)
                            }
                            Text("Everyone who can open the block reads this.")
                                .font(DS.Font.meta)
                                .foregroundStyle(DS.Palette.secondary)
                                .lineSpacing(DS.Font.LineSpacing.rowCaption)
                                .padding(.vertical, DS.Font.LineSpacing.rowCaption / 2)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        TextField("Note", text: $noteDraft, prompt: Text(verbatim: CalendarBlocking.note), axis: .vertical)
                            .textFieldStyle(.roundedBorder)
                            .lineLimit(3 ... 5)
                            .labelsHidden()
                            .focused($noteFocused)
                            .onSubmit(saveNote)
                            .onChange(of: noteDraft) { _, value in
                                if value.count > CalendarBlocking.noteLimit {
                                    noteDraft = String(value.prefix(CalendarBlocking.noteLimit))
                                }
                            }
                            .onChange(of: noteFocused) { _, focused in if !focused { saveNote() } }
                            .onAppear { noteDraft = connection.configuration.blockNoteText }
                            .onDisappear { saveNote() }
                    }
                    .padding(.vertical, 9)
                    .overlay(alignment: .bottom) { Rectangle().fill(DS.Palette.line).frame(height: 1) }
                }
                SettingsLineRow(title: "Ahead", kind: .popUp, showsHairline: false) {
                    Picker("Ahead", selection: rule(\.blockWeeks)) {
                        ForEach(CalendarBlocking.weekChoices, id: \.self) { weeks in
                            Text("\(weeks) weeks").tag(weeks)
                        }
                    }
                    .labelsHidden().fixedSize()
                }
                Text("Do not block").font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
                    .padding(.top, DS.Space.md)
                SettingsLineRow(title: "Events marked Free", kind: .toggle) {
                    SettingsSwitch(title: "Events marked Free", isOn: rule(\.skipFree))
                }
                SettingsLineRow(title: "All-day events", caption: "Vacations, birthdays.", kind: .toggle) {
                    SettingsSwitch(title: "All-day events", isOn: rule(\.skipAllDay))
                }
                SettingsLineRow(title: "Invitations you declined", caption: "Canceled events are never blocked.",
                                kind: .toggle, showsHairline: false) {
                    SettingsSwitch(title: "Invitations you declined", isOn: rule(\.skipDeclined))
                }
            }
            .padding(.top, DS.Space.lg)
            AudioSettingsGroup(title: "In your calendars now") {
                SettingsLineRow(title: "Diduny blocks", caption: countCaption, kind: .button, showsHairline: blocking ? false : true) {
                    if connection.blockSyncing { ProgressView().controlSize(.small) }
                    Text(verbatim: String(blocking ? connection.blockCount : 0)).monospacedDigit().foregroundStyle(DS.Palette.secondary)
                }
                if !blocking {
                    SettingsLineRow(title: "Leftover blocks", caption: leftoversCaption, kind: .button, showsHairline: false) {
                        Button("Remove…", role: .destructive) { confirmLeftovers = true }
                            .buttonStyle(.bordered)
                    }
                    .confirmationDialog("Remove leftover Diduny blocks?", isPresented: $confirmLeftovers) {
                        Button("Remove Blocks", role: .destructive) {
                            Task { leftoversRemoved = await connection.removeLeftoverBlocks() }
                        }
                    } message: {
                        Text("Deletes every Busy block Diduny made, also from another Mac. Your own events do not change.")
                    }
                }
            }
            .padding(.top, DS.Space.lg)
            if let error = connection.blockError {
                Banner(message: Text(verbatim: error)) { EmptyView() }
            }
        }
    }

    private var switchCaption: LocalizedStringKey {
        if columns.count < 2 { return "Needs at least two accounts with a calendar Diduny can write to." }
        return blocking
            ? "A meeting in the main calendar of one account adds \"Busy\" to the main calendar of the others. Blocks update only while Diduny runs."
            : "A meeting in the main calendar of one account will add \"Busy\" to the main calendar of the others. The example shows how. Nothing is written while this is off."
    }

    private var countCaption: LocalizedStringKey {
        blocking ? "For the next \(connection.configuration.blockWeeks) weeks. They move and disappear with their meetings."
            : "Blocking is off."
    }

    private var leftoversCaption: LocalizedStringKey {
        switch leftoversRemoved {
        case nil: "Left by another Mac or an error."
        case 0?: "No blocks found."
        case let count?: "Removed \(count) blocks."
        }
    }

    /// Shown before the first write: how many blocks go to each account.
    private var addSheet: some View {
        VStack(alignment: .leading, spacing: DS.Space.md) {
            VStack(alignment: .leading, spacing: DS.Space.xs) {
                Text("Add \(preview.blocks.count) Busy blocks?").font(DS.Font.groupHeading)
                Text("For the next \(connection.configuration.blockWeeks) weeks. Nothing is written until you choose Add Blocks.")
                    .font(DS.Font.callout).foregroundStyle(DS.Palette.secondary)
            }
            VStack(spacing: 0) {
                ForEach(columns) { account in
                    HStack(spacing: DS.Space.sm) {
                        RoundedRectangle(cornerRadius: 2).fill(Color(rgb: account.colorRGB)).frame(width: 9, height: 9)
                            .accessibilityHidden(true)
                        Text(verbatim: connection.accountName(account)).lineLimit(1).truncationMode(.middle)
                        Spacer(minLength: DS.Space.md)
                        Text(verbatim: String(preview.blocks.filter { $0.accountID == account.id }.count))
                            .monospacedDigit().foregroundStyle(DS.Palette.secondary)
                    }
                    .padding(.vertical, 7)
                    .overlay(alignment: .top) { Rectangle().fill(DS.Palette.separator).frame(height: 1) }
                }
            }
            Text(connection.configuration.blockNote
                 ? "People see \"Busy\" and your note. No guests, no notifications."
                 : "People see only \"Busy\". No guests, no notifications.")
                .font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
            HStack {
                Spacer()
                Button("Not Now") { confirmOn = false }.keyboardShortcut(.cancelAction)
                Button("Add Blocks") { confirmOn = false; connection.setBlocking(true) }
                    .buttonStyle(.borderedProminent).tint(DS.Palette.accent).keyboardShortcut(.defaultAction)
            }
        }
        .padding(DS.Space.xl)
        .frame(width: 420)
    }

    /// Saved when the field is left, so each keystroke does not rewrite every block.
    private func saveNote() {
        let text = String(noteDraft.trimmingCharacters(in: .whitespacesAndNewlines).prefix(CalendarBlocking.noteLimit))
        noteDraft = text
        guard text != connection.configuration.blockNoteText else { return }
        connection.updateBlocking { $0.blockNoteText = text }
    }

    private func rule<T>(_ key: WritableKeyPath<CalendarConfiguration, T>) -> Binding<T> {
        Binding(get: { connection.configuration[keyPath: key] },
                set: { value in connection.updateBlocking { $0[keyPath: key] = value } })
    }

    // MARK: - Directions

    private var directionsGroup: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .firstTextBaseline, spacing: DS.Space.sm) {
                Text("Directions")
                    .font(DS.Font.groupHeading)
                    .foregroundStyle(DS.Palette.text)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: DS.Space.sm)
                Text("\(activeDirectionCount) of \(maxDirectionCount)")
                    .font(DS.Font.caption.monospacedDigit())
                    .foregroundStyle(DS.Palette.secondary)
            }
            .padding(.bottom, DS.Space.xs)
            ForEach(Array(directionSources.enumerated()), id: \.element.id) { index, account in
                directionRow(account, showsHairline: index < directionSources.count - 1)
            }
        }
        .padding(.top, 18)
    }

    private func directionRow(_ account: CalendarAccount, showsHairline: Bool) -> some View {
        let eligible = connection.eligibleBlockTargets(from: account.id)
        let active = connection.activeBlockTargets(from: account.id)
        let isExpanded = expandedAccountID == account.id
        let name = connection.accountName(account)
        return VStack(alignment: .leading, spacing: 0) {
            Button {
                let toggle = { expandedAccountID = isExpanded ? nil : account.id }
                if reduceMotion { toggle() } else { withAnimation(.snappy(duration: 0.2), toggle) }
            } label: {
                HStack(alignment: .center, spacing: DS.Space.md) {
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 6) {
                            RoundedRectangle(cornerRadius: 2).fill(Color(rgb: account.colorRGB)).frame(width: 9, height: 9)
                                .accessibilityHidden(true)
                            Text(verbatim: name)
                                .font(DS.Font.body.weight(.semibold))
                                .foregroundStyle(DS.Palette.text)
                                .lineLimit(1)
                                .truncationMode(.middle)
                        }
                        Text(verbatim: directionSummary(active: active, eligibleCount: eligible.count))
                            .font(DS.Font.meta)
                            .foregroundStyle(DS.Palette.secondary)
                            .lineSpacing(DS.Font.LineSpacing.rowCaption)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    HStack(spacing: DS.Space.xs) {
                        Text(directionButtonLabel(activeCount: active.count, eligibleCount: eligible.count))
                            .font(DS.Font.caption.monospacedDigit())
                            .foregroundStyle(DS.Palette.text)
                        Image(systemName: "chevron.down")
                            .font(.system(size: 9, weight: .semibold))
                            .foregroundStyle(DS.Palette.secondary)
                            .rotationEffect(.degrees(isExpanded ? 180 : 0))
                            .animation(reduceMotion ? nil : DS.Motion.easeOut(DS.Motion.m14Expander.duration), value: isExpanded)
                    }
                    .padding(.horizontal, DS.Space.sm)
                    .padding(.vertical, DS.Space.xs)
                    .background(DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.smallButton, style: .continuous))
                    .overlay(RoundedRectangle(cornerRadius: DS.Radius.smallButton, style: .continuous)
                        .strokeBorder(isExpanded ? DS.Palette.accent : DS.Palette.line, lineWidth: 1))
                }
                .padding(.vertical, 9)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel(Text("\(name) target accounts"))
            .accessibilityValue(Text(verbatim: isExpanded ? "expanded" : "collapsed"))

            if isExpanded {
                VStack(alignment: .leading, spacing: DS.Space.sm) {
                    HStack(alignment: .firstTextBaseline, spacing: DS.Space.sm) {
                        Text("Place Busy blocks into:")
                            .font(DS.Font.caption)
                            .foregroundStyle(DS.Palette.secondary)
                        Spacer(minLength: DS.Space.sm)
                        Button("All") { connection.setAllBlockTargets(from: account.id, enabled: true) }
                            .buttonStyle(.plain)
                            .font(DS.Font.captionStrong)
                            .foregroundStyle(active.count == eligible.count ? DS.Palette.secondary : DS.Palette.accentText)
                            .disabled(active.count == eligible.count)
                        Button("None") { connection.setAllBlockTargets(from: account.id, enabled: false) }
                            .buttonStyle(.plain)
                            .font(DS.Font.captionStrong)
                            .foregroundStyle(active.isEmpty ? DS.Palette.secondary : DS.Palette.accentText)
                            .disabled(active.isEmpty)
                    }
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(eligible) { target in
                            Toggle(isOn: Binding(
                                get: { connection.blocks(from: account.id, into: target.id) },
                                set: { connection.setBlocks(from: account.id, into: target.id, $0) }
                            )) {
                                HStack(spacing: 6) {
                                    RoundedRectangle(cornerRadius: 2).fill(Color(rgb: target.colorRGB)).frame(width: 9, height: 9)
                                        .accessibilityHidden(true)
                                    Text(verbatim: connection.accountName(target))
                                        .font(DS.Font.callout)
                                        .foregroundStyle(DS.Palette.text)
                                        .lineLimit(1)
                                        .truncationMode(.middle)
                                }
                            }
                            .toggleStyle(.checkbox)
                        }
                    }
                }
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.box, style: .continuous))
                .padding(.bottom, 10)
            }

            if showsHairline {
                Rectangle().fill(DS.Palette.line).frame(height: 1)
            }
        }
    }

    private func directionSummary(active: [CalendarAccount], eligibleCount: Int) -> String {
        if active.isEmpty { return String(localized: "Does not block other accounts") }
        if active.count == eligibleCount && eligibleCount > 1 { return String(localized: "Blocks all other accounts") }
        let names = active.map { connection.accountName($0) }.joined(separator: ", ")
        return String(localized: "Blocks \(names)")
    }

    private func directionButtonLabel(activeCount: Int, eligibleCount: Int) -> LocalizedStringKey {
        if activeCount == 0 { return "None" }
        if activeCount == eligibleCount { return "All other" }
        return "\(activeCount) of \(eligibleCount)"
    }

    // MARK: - Example

    @ViewBuilder private var example: some View {
        VStack(alignment: .leading, spacing: DS.Space.md) {
            if columns.count < 2 {
                EmptyState(icon: "calendar", title: "One account connected",
                           message: "Blocks help when meetings are in several accounts. Add a second account in System Settings → Internet Accounts, and an example from your meetings appears here.",
                           compact: true) {
                    Button("Internet Accounts…") {
                        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Internet-Accounts-Settings.extension")!)
                    }.buttonStyle(.bordered)
                }
            } else if loaded && previewFailed {
                EmptyState(icon: "calendar", title: "Could not read your calendars",
                           message: "Diduny needs your meetings to show which blocks it adds.",
                           compact: true) {
                    Button("Retry") { retries += 1 }.buttonStyle(.bordered)
                }
            } else if maxDirectionCount > 0 && activeDirectionCount == 0 {
                EmptyState(icon: "calendar", title: "No directions selected",
                           message: "Choose at least one target account on the left to see where Busy blocks go.",
                           compact: true) { EmptyView() }
            } else if let day = examplePreview.exampleDay() {
                BusyBlocksExampleDay(day: day, accounts: columns, meetings: meetings, preview: examplePreview,
                                     placed: blocking, connection: connection, selected: $selectedBlock)
            } else if loaded {
                EmptyState(icon: "calendar", title: "No meetings to block",
                           message: "No meeting in the next \(connection.configuration.blockWeeks) weeks needs a block. When one appears, you see here which blocks it adds to the other accounts.",
                           compact: true) { EmptyView() }
            } else {
                ProgressView().controlSize(.small).frame(maxWidth: .infinity, minHeight: 120)
            }
        }
        .padding(DS.Space.md)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .background(DS.Palette.card, in: RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: DS.Radius.card, style: .continuous).strokeBorder(DS.Palette.cardBorder))
    }
}

/// One day, one column per account: the person's meetings, and the Busy blocks they place in the other accounts.
private struct BusyBlocksExampleDay: View {
    let day: Date
    let accounts: [CalendarAccount]
    let meetings: [CalendarMeeting]
    let preview: CalendarBlocking.Preview
    /// True when blocking is on, so the blocks are in the calendars; false draws them as an outline.
    let placed: Bool
    let connection: CalendarConnection
    @Binding var selected: String?

    private static let hourHeight: CGFloat = 40
    private static let hourColumn: CGFloat = 40
    private static let busyFill = Color.primary.opacity(0.32)

    private var dayEnd: Date { CalendarWeekLayout.nextDay(after: day) }
    private var dayMeetings: [CalendarMeeting] { meetings.filter { $0.end > day && $0.start < dayEnd && !$0.cancelled } }
    private var dayBlocks: [CalendarBlocking.Preview.Block] { preview.blocks.filter { $0.end > day && $0.start < dayEnd } }

    /// Full day (08:00 to 20:00), expanding earlier or later when an event falls outside those hours.
    private var hours: ClosedRange<Int> {
        let times = dayMeetings.filter { !$0.allDay }.map { ($0.start, $0.end) } + dayBlocks.filter { !$0.allDay }.map { ($0.start, $0.end) }
        let first = times.map { Int(CalendarWeekLayout.clockHours($0.0, dayStart: day, dayEnd: dayEnd)) }.min() ?? 8
        let last = times.map { Int(CalendarWeekLayout.clockHours($0.1, dayStart: day, dayEnd: dayEnd).rounded(.up)) }.max() ?? 20
        return min(first, 8) ... min(24, max(last, 20))
    }

    private var selectedBlock: CalendarBlocking.Preview.Block? {
        dayBlocks.first { $0.id == selected } ?? dayBlocks.first { !$0.allDay } ?? dayBlocks.first
    }

    var body: some View {
        VStack(alignment: .leading, spacing: DS.Space.md) {
            HStack(alignment: .firstTextBaseline, spacing: DS.Space.sm) {
                Text("Example: \(day.formatted(.dateTime.weekday(.wide).day().month(.wide)))").font(DS.Font.headline)
                Text("Your next day with meetings.").font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
                Spacer(minLength: DS.Space.sm)
                Text(placed ? "In your calendars now" : "After you turn it on")
                    .font(DS.Font.captionStrong)
                    .foregroundStyle(placed ? DS.Palette.accentText : DS.Palette.secondary)
                    .padding(.horizontal, 7).padding(.vertical, 2)
                    .background(placed ? DS.Palette.tint : DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.headerLink))
            }
            VStack(spacing: 0) {
                HStack(spacing: 0) {
                    Color.clear.frame(width: Self.hourColumn, height: 0)
                    ForEach(accounts) { account in
                        HStack(spacing: DS.Space.xs) {
                            RoundedRectangle(cornerRadius: 2).fill(Color(rgb: account.colorRGB)).frame(width: 9, height: 9)
                                .accessibilityHidden(true)
                            Text(verbatim: connection.accountName(account)).font(DS.Font.captionStrong).lineLimit(1)
                        }
                        .padding(.horizontal, DS.Space.xs).padding(.bottom, DS.Space.xs)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
                HStack(alignment: .top, spacing: 0) {
                    Color.clear.frame(width: Self.hourColumn, height: 0)
                    ForEach(accounts) { account in allDay(account) }
                }
                HStack(alignment: .top, spacing: 0) {
                    hourLabels
                    ForEach(accounts) { account in column(account) }
                }
            }
            legend
            if let block = selectedBlock { otherPersonSees(block) }
        }
    }

    private var hourLabels: some View {
        VStack(spacing: 0) {
            ForEach(Array(hours), id: \.self) { hour in
                Text(verbatim: String(format: "%02d:00", hour))
                    .font(DS.Font.caption.monospacedDigit()).foregroundStyle(DS.Palette.secondary)
                    .frame(width: Self.hourColumn - DS.Space.xs, height: hour == hours.upperBound ? 0 : Self.hourHeight, alignment: .topTrailing)
                    .offset(y: -6)
            }
        }
        .frame(width: Self.hourColumn, alignment: .leading)
    }

    private func title(_ meeting: CalendarMeeting) -> String {
        connection.configuration.hideNames ? String(localized: "Meeting") : meeting.title
    }

    @ViewBuilder private func allDay(_ account: CalendarAccount) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            ForEach(dayMeetings.filter { $0.allDay && $0.accountID == account.id }) { meeting in
                meetingLabel(meeting, tint: Color(rgb: account.colorRGB)).frame(height: 18)
            }
            ForEach(dayBlocks.filter { $0.allDay && $0.accountID == account.id }) { block in
                blockButton(block).frame(height: 18)
            }
        }
        .padding(.horizontal, 2).padding(.bottom, DS.Space.xs)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func column(_ account: CalendarAccount) -> some View {
        let own = dayMeetings.filter { !$0.allDay && $0.accountID == account.id }
        let blocks = dayBlocks.filter { !$0.allDay && $0.accountID == account.id }
        let spans = own.map { (start: $0.start, end: $0.end) } + blocks.map { (start: $0.start, end: $0.end) }
        let lanes = CalendarWeekLayout.lanes(spans)
        let origin = Double(hours.lowerBound)
        let height = CGFloat(hours.count - 1) * Self.hourHeight
        func frame(_ index: Int, _ width: CGFloat) -> (x: CGFloat, y: CGFloat, w: CGFloat, h: CGFloat) {
            let lane = lanes[index]
            let laneWidth = (width - 4) / CGFloat(lane.count)
            let top = max(0, CalendarWeekLayout.clockHours(spans[index].start, dayStart: day, dayEnd: dayEnd) - origin) * Self.hourHeight
            let bottom = min(Double(height), (CalendarWeekLayout.clockEndHours(start: spans[index].start, end: spans[index].end, dayStart: day, dayEnd: dayEnd) - origin) * Self.hourHeight)
            return (2 + CGFloat(lane.index) * laneWidth, top + 1, max(8, laneWidth - 2), max(14, bottom - top - 2))
        }
        return GeometryReader { geometry in
            ZStack(alignment: .topLeading) {
                VStack(spacing: 0) {
                    ForEach(0..<(hours.count - 1), id: \.self) { _ in
                        Rectangle().fill(DS.Palette.separator).frame(height: 1).frame(maxHeight: .infinity, alignment: .top)
                    }
                }
                Rectangle().fill(DS.Palette.separator).frame(width: 1).frame(maxHeight: .infinity)
                ForEach(Array(own.enumerated()), id: \.element.id) { index, meeting in
                    let f = frame(index, geometry.size.width)
                    meetingLabel(meeting, tint: Color(rgb: account.colorRGB)).frame(width: f.w, height: f.h).offset(x: f.x, y: f.y)
                }
                ForEach(Array(blocks.enumerated()), id: \.element.id) { index, block in
                    let f = frame(own.count + index, geometry.size.width)
                    blockButton(block).frame(width: f.w, height: f.h).offset(x: f.x, y: f.y)
                }
            }
        }
        .frame(height: height)
        .frame(maxWidth: .infinity)
    }

    /// A meeting that blocks others is filled with its account's colour; one the rules skip is an outline.
    private func meetingLabel(_ meeting: CalendarMeeting, tint: Color) -> some View {
        let blocks = preview.blocking.contains(meeting.id)
        let reason: String? = meeting.declined ? String(localized: "declined") : meeting.free == true ? String(localized: "free") : nil
        return Text(verbatim: [title(meeting), blocks ? nil : reason].compactMap { $0 }.joined(separator: " · "))
            .font(DS.Font.caption.weight(blocks ? .semibold : .regular))
            .foregroundStyle(blocks ? DS.Palette.text : DS.Palette.secondary)
            .lineLimit(1)
            .padding(.leading, 7).padding(.trailing, 4)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            // The same look as the Calendar page: a tinted box with the account's colour on its edge.
            .background(blocks ? tint.opacity(0.18) : Color.clear, in: RoundedRectangle(cornerRadius: 5))
            .overlay(alignment: .leading) { Rectangle().fill(blocks ? tint : Color.clear).frame(width: 3) }
            .clipShape(RoundedRectangle(cornerRadius: 5))
            .overlay(RoundedRectangle(cornerRadius: 5).strokeBorder(blocks ? Color.clear : DS.Palette.line))
            .help(Text(verbatim: title(meeting)))
    }

    private func blockButton(_ block: CalendarBlocking.Preview.Block) -> some View {
        // Blocking places only blocks that have not ended yet; earlier ones stay an outline.
        let placed = placed && block.end > Date()
        return Button { selected = block.id } label: {
            Text(verbatim: CalendarBlocking.title)
                .font(DS.Font.caption)
                .foregroundStyle(placed ? Color.white : DS.Palette.secondary)
                .lineLimit(1)
                .padding(.horizontal, 5)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .background(placed ? Self.busyFill : Color.clear, in: RoundedRectangle(cornerRadius: 5))
                .overlay(RoundedRectangle(cornerRadius: 5)
                    .strokeBorder(selectedBlock?.id == block.id ? DS.Palette.accent : placed ? Color.clear : Self.busyFill,
                                  style: StrokeStyle(lineWidth: 1.5, dash: placed || selectedBlock?.id == block.id ? [] : [4, 3])))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text("Busy block, \(block.start.formatted(date: .omitted, time: .shortened))"))
    }

    private var legend: some View {
        HStack(spacing: DS.Space.lg) {
            legendItem("your meeting") {
                RoundedRectangle(cornerRadius: 3).fill(Color(rgb: accounts.first?.colorRGB ?? 0x808080).opacity(0.18))
                    .overlay(alignment: .leading) { Rectangle().fill(Color(rgb: accounts.first?.colorRGB ?? 0x808080)).frame(width: 3) }
                    .clipShape(RoundedRectangle(cornerRadius: 3))
            }
            legendItem("Busy block: \(dayBlocks.count) this day") {
                RoundedRectangle(cornerRadius: 3).fill(placed ? Self.busyFill : Color.clear)
                    .overlay(RoundedRectangle(cornerRadius: 3).strokeBorder(Self.busyFill, style: StrokeStyle(lineWidth: 1.5, dash: placed ? [] : [3, 2])))
            }
            legendItem("does not block") { RoundedRectangle(cornerRadius: 3).strokeBorder(DS.Palette.line) }
        }
        .font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
    }

    private func legendItem(_ text: LocalizedStringKey, @ViewBuilder mark: () -> some View) -> some View {
        HStack(spacing: DS.Space.xs) {
            mark().frame(width: 14, height: 10).accessibilityHidden(true)
            Text(text)
        }
    }

    private func otherPersonSees(_ block: CalendarBlocking.Preview.Block) -> some View {
        VStack(alignment: .leading, spacing: DS.Space.sm) {
            Text("What another person sees when they open the block in \(connection.accountName(id: block.accountID))")
                .font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
            Grid(alignment: .leadingFirstTextBaseline, horizontalSpacing: DS.Space.md, verticalSpacing: 3) {
                fact("Title") { Text(verbatim: CalendarBlocking.title).fontWeight(.semibold) }
                fact("Status") {
                    HStack(alignment: .firstTextBaseline, spacing: DS.Space.xs) {
                        Text("Busy").fontWeight(.semibold).foregroundStyle(DS.Palette.ok)
                        Text("(blocks new invites)").font(DS.Font.caption).foregroundStyle(DS.Palette.secondary)
                    }
                }
                fact("Time") {
                    if block.allDay { Text("All day") } else {
                        Text(verbatim: block.start.formatted(date: .omitted, time: .shortened) + "–" + block.end.formatted(date: .omitted, time: .shortened))
                    }
                }
                fact("Guests") { Text("None") }
                fact("Notes") {
                    if connection.configuration.blockNote { Text(verbatim: connection.configuration.effectiveBlockNote) }
                    else { Text("Empty").foregroundStyle(DS.Palette.secondary) }
                }
            }
            .font(DS.Font.callout)
        }
        .padding(DS.Space.md)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(DS.Palette.box, in: RoundedRectangle(cornerRadius: DS.Radius.box, style: .continuous))
    }

    private func fact(_ label: LocalizedStringKey, @ViewBuilder value: () -> some View) -> some View {
        GridRow {
            Text(label).foregroundStyle(DS.Palette.secondary)
            value()
        }
    }
}
