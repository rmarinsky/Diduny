import Foundation

/// The optional enrolled voice for speaker labels (spec FR-4): only a normalised voice fingerprint
/// and the date it was saved, kept on this Mac. No audio is stored; nothing is uploaded.
struct VoiceProfileStore {
    struct Profile: Codable, Equatable {
        let embedding: [Float]
        let savedAt: Date
    }

    static let shared = VoiceProfileStore()

    /// The decoded profile per file, kept after the first read (SET-1): views read it in property
    /// initializers. `save` and `delete` update it; nothing else in the process writes the file.
    private final class Memo: @unchecked Sendable {
        private let lock = NSLock()
        private var values: [URL: Profile?] = [:]
        #if DEBUG
            private(set) var reads = 0
        #endif

        func value(for url: URL, read: () -> Profile?) -> Profile? {
            lock.lock()
            defer { lock.unlock() }
            if let known = values[url] { return known }
            let value = read()
            #if DEBUG
                reads += 1
            #endif
            values[url] = .some(value)
            return value
        }

        func set(_ value: Profile?, for url: URL) {
            lock.lock()
            values[url] = .some(value)
            lock.unlock()
        }
    }

    private static let memo = Memo()
    #if DEBUG
        /// File reads so far, for tests.
        static var fileReads: Int { memo.reads }
    #endif

    let fileURL: URL

    init(directory: URL? = nil) {
        let base = directory ?? FileManager.default
            .urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent(Bundle.main.bundleIdentifier ?? "Diduny")
        fileURL = base.appendingPathComponent("voice-profile.json")
    }

    func load() -> Profile? {
        Self.memo.value(for: fileURL) {
            guard let data = try? Data(contentsOf: fileURL) else { return nil }
            let decoder = JSONDecoder()
            decoder.dateDecodingStrategy = .iso8601
            return try? decoder.decode(Profile.self, from: data)
        }
    }

    func save(embedding: [Float], at date: Date = Date()) throws {
        try FileManager.default.createDirectory(
            at: fileURL.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        let profile = Profile(embedding: embedding, savedAt: date)
        try encoder.encode(profile).write(to: fileURL, options: .atomic)
        Self.memo.set(profile, for: fileURL)
    }

    func delete() throws {
        guard FileManager.default.fileExists(atPath: fileURL.path) else { Self.memo.set(nil, for: fileURL); return }
        try FileManager.default.removeItem(at: fileURL)
        Self.memo.set(nil, for: fileURL)
    }
}
