import Foundation

/// A language model on this Mac that rewrites and translates text: a command-line tool the person already
/// signed in to, or Ollama. Diduny Cloud is not one of them.
enum RewriteProvider: String, CaseIterable, Identifiable, Sendable {
    case claude, codex, gemini, ollama

    var id: String { rawValue }

    /// Product names; not translated.
    var title: String {
        switch self {
        case .claude: "Claude Code"
        case .codex: "Codex"
        case .gemini: "Gemini CLI"
        case .ollama: "Ollama"
        }
    }
}

enum RewriteError: Error {
    case noProvider, notInstalled, failed
}

/// Runs the providers. Claude Code and Codex stay started ("Keep the provider ready"), so a request does not
/// wait for the tool to start. Requests run one at a time. Never logs the text.
actor RewriteEngine {
    static let shared = RewriteEngine()

    /// A started tool that talks JSON lines over its standard input and output. Used by one request at a time.
    private final class Session: @unchecked Sendable {
        let process: Process
        let model: String
        private let input: FileHandle
        private var lines: AsyncLineSequence<FileHandle.AsyncBytes>.AsyncIterator
        private var lastID = 0

        init?(path: String, arguments: [String], model: String) {
            let process = Process()
            let input = Pipe(), output = Pipe()
            process.executableURL = URL(fileURLWithPath: path)
            process.arguments = arguments
            process.environment = RewriteEngine.environment
            process.currentDirectoryURL = RewriteEngine.workingDirectory
            process.standardInput = input
            process.standardOutput = output
            process.standardError = FileHandle.nullDevice
            guard (try? process.run()) != nil else { return nil }
            self.process = process
            self.model = model
            self.input = input.fileHandleForWriting
            // A tool that quit leaves a closed pipe; the write then fails with an error and does not stop Diduny.
            _ = fcntl(self.input.fileDescriptor, F_SETNOSIGPIPE, 1)
            lines = output.fileHandleForReading.bytes.lines.makeAsyncIterator()
        }

        func send(_ object: [String: Any]) throws {
            var data = try JSONSerialization.data(withJSONObject: object)
            data.append(0x0A)
            try input.write(contentsOf: data)
        }

        /// The next JSON line; nil when the tool closed its output.
        func next() async throws -> [String: Any]? {
            while let line = try await lines.next() {
                if let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] { return object }
            }
            return nil
        }

        /// A JSON-RPC call (Codex): sends it and reads up to its answer.
        func call(_ method: String, _ params: [String: Any]) async throws -> [String: Any] {
            lastID += 1
            try send(["id": lastID, "method": method, "params": params])
            while let message = try await next() {
                guard message["id"] as? Int == lastID, message["method"] == nil else { continue }
                guard let result = message["result"] as? [String: Any] else { throw RewriteError.failed }
                return result
            }
            throw RewriteError.failed
        }
    }

    private var claude: Session?
    private var codex: Session?
    private var tail: Task<Void, Never>?

    // MARK: - Where the tools are

    /// An empty folder the tools start in: the selected text can come from any page, and a tool that it
    /// talks into reading "the project" finds nothing there.
    fileprivate static let workingDirectory: URL = {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("diduny-rewrite", isDirectory: true)
        try? FileManager.default.removeItem(at: url)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }()

    /// The PATH of the person's login shell (where `claude`, `codex`, `gemini` and `node` live), then the usual folders.
    private static let searchPath: String = {
        let shell = ProcessInfo.processInfo.environment["SHELL"] ?? "/bin/zsh"
        let marker = "__DIDUNY_PATH__"
        let printed = output(shell, ["-ilc", "printf '\(marker)%s\(marker)' \"$PATH\""], environment: nil, timeout: 5) ?? ""
        let parts = printed.components(separatedBy: marker)
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        return ((parts.count == 3 ? [parts[1]] : []) + ["\(home)/.local/bin", "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin"])
            .joined(separator: ":")
    }()

    fileprivate static let environment: [String: String] = {
        var environment = ProcessInfo.processInfo.environment
        environment["PATH"] = searchPath
        return environment
    }()

    private static func path(for provider: RewriteProvider) -> String? {
        searchPath.split(separator: ":").map { "\($0)/\(provider.rawValue)" }
            .first { FileManager.default.isExecutableFile(atPath: $0) }
    }

    /// Runs a tool to its end; nil when it could not start, failed or ran past `timeout`. Blocking.
    private static func output(
        _ path: String, _ arguments: [String], input: String? = nil, environment: [String: String]?, timeout: TimeInterval,
        started: (Process) -> Void = { _ in }
    ) -> String? {
        let process = Process()
        let pipe = Pipe()
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = arguments
        if let environment { process.environment = environment }
        process.currentDirectoryURL = RewriteEngine.workingDirectory
        let inputPipe = input.map { _ in Pipe() }
        process.standardInput = inputPipe ?? FileHandle.nullDevice
        process.standardOutput = pipe
        process.standardError = FileHandle.nullDevice
        guard (try? process.run()) != nil else { return nil }
        started(process)
        let stop = DispatchWorkItem { process.terminate() }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: stop)
        if let input, let inputPipe {
            // Off this thread: a tool that does not read its input cannot hold the read below past the timeout.
            _ = fcntl(inputPipe.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
            DispatchQueue.global().async {
                try? inputPipe.fileHandleForWriting.write(contentsOf: Data(input.utf8))
                try? inputPipe.fileHandleForWriting.close()
            }
        }
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        stop.cancel()
        return process.terminationStatus == 0 ? String(bytes: data, encoding: .utf8) : nil
    }

    /// The tool of a request that is running, so a stopped request can stop it.
    private final class Running: @unchecked Sendable {
        private let lock = NSLock()
        private var process: Process?
        private var stopped = false

        func started(_ process: Process) {
            lock.withLock { self.process = process }
            if lock.withLock({ stopped }) { process.terminate() }
        }

        func stop() {
            lock.withLock { stopped = true; return process }?.terminate()
        }
    }

    private static func run(_ path: String, _ arguments: [String], input: String? = nil, timeout: TimeInterval) async -> String? {
        let running = Running()
        return await withTaskCancellationHandler {
            await Task.detached {
                output(path, arguments, input: input, environment: environment, timeout: timeout, started: running.started)
            }.value
        } onCancel: {
            running.stop()
        }
    }

    func installed() async -> Set<RewriteProvider> {
        await Task.detached { Set(RewriteProvider.allCases.filter { Self.path(for: $0) != nil }) }.value
    }

    // MARK: - Models

    /// The models the provider offers; empty when it cannot say.
    func models(for provider: RewriteProvider) async -> [String] {
        switch provider {
        case .claude:
            // Claude Code has no list command; these names always point at its current models.
            return ["haiku", "sonnet", "opus"]
        case .codex:
            return await (try? serialized { try await self.codexModels() }) ?? []
        case .gemini:
            guard let path = Self.path(for: .gemini), let text = await Self.run(path, ["--list-models"], timeout: 15) else { return [] }
            // "gemini-2.5-pro (gemini-2.5-pro)" at the start of a line.
            return text.split(whereSeparator: \.isNewline).compactMap { line in
                guard let first = line.first, !first.isWhitespace, line.contains(" ("), !line.hasSuffix(":") else { return nil }
                return line.split(separator: " ").first.map(String.init)
            }
        case .ollama:
            guard let data = try? await URLSession.shared.data(from: Self.ollama("tags")).0,
                  let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let models = object["models"] as? [[String: Any]]
            else { return [] }
            return models.compactMap { $0["name"] as? String }
        }
    }

    // MARK: - Requests

    /// Starts the provider so the first request does not wait; with `keepReady` off, stops what was started.
    func warm(provider: RewriteProvider?, model: String, keepReady: Bool) async {
        if provider != .claude || !keepReady || claude?.model != model { stop(&claude) }
        if provider != .codex || !keepReady { stop(&codex) }
        guard let provider, keepReady else { return }
        switch provider {
        case .claude:
            if claude == nil { claude = startClaude(model: model) }
        case .codex:
            _ = try? await serialized { _ = try await self.codexSession() }
        case .ollama:
            // A request with no prompt loads the model.
            if !model.isEmpty { _ = try? await ollamaGenerate(["model": model, "keep_alive": "30m"]) }
        case .gemini:
            break
        }
        Log.app.info("[Rewrite] provider ready: \(provider.rawValue, privacy: .public)")
    }

    /// The model's answer to `prompt`, without the space around it.
    func complete(prompt: String, provider: RewriteProvider, model: String, keepReady: Bool) async throws -> String {
        let started = Date()
        let answer = try await serialized {
            switch provider {
            case .claude: try await self.runClaude(prompt, model: model, keepReady: keepReady)
            case .codex: try await self.runCodex(prompt, model: model, keepReady: keepReady)
            case .gemini: try await self.runGemini(prompt, model: model)
            case .ollama: try await self.runOllama(prompt, model: model)
            }
        }
        let cleaned = RewritePrompt.cleaned(answer)
        guard !cleaned.isEmpty else { throw RewriteError.failed }
        let milliseconds = Int(Date().timeIntervalSince(started) * 1000)
        Log.app.info("[Rewrite] \(provider.rawValue, privacy: .public) answered in \(milliseconds, privacy: .public) ms")
        return cleaned
    }

    /// One operation after another: a started tool reads one request at a time.
    private func serialized<T: Sendable>(_ operation: @escaping @Sendable () async throws -> T) async throws -> T {
        let previous = tail
        let task = Task {
            await previous?.value
            return try await operation()
        }
        tail = Task { _ = try? await task.value }
        return try await withTaskCancellationHandler { try await task.value } onCancel: { task.cancel() }
    }

    private func stop(_ session: inout Session?) {
        session?.process.terminate()
        session = nil
    }

    // MARK: - Claude Code

    /// No tools, no slash commands, no MCP servers, no hooks, nothing saved: the text is only rewritten.
    private func startClaude(model: String) -> Session? {
        guard let path = Self.path(for: .claude) else { return nil }
        var arguments = [
            "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--tools", "", "--disable-slash-commands", "--strict-mcp-config", "--permission-mode", "dontAsk",
            "--settings", "{\"disableAllHooks\":true}", "--no-session-persistence",
            "--system-prompt", "You are a text editing engine. Output only the requested text.",
        ]
        if !model.isEmpty { arguments += ["--model", model] }
        return Session(path: path, arguments: arguments, model: model)
    }

    /// A started process keeps what it was asked before, so each request takes the waiting one and a new one starts.
    private func runClaude(_ prompt: String, model: String, keepReady: Bool) async throws -> String {
        let ready = claude?.model == model && claude?.process.isRunning == true ? claude : nil
        if ready == nil { stop(&claude) }
        claude = nil
        guard let session = ready ?? startClaude(model: model) else { throw RewriteError.notInstalled }
        defer {
            session.process.terminate()
            if keepReady, claude == nil { claude = startClaude(model: model) }
        }
        // A request that was stopped or ran out of time stops the tool, so the next request does not wait for it.
        return try await withTaskCancellationHandler {
            try session.send(["type": "user", "message": ["role": "user", "content": prompt]])
            while let message = try await session.next() {
                guard message["type"] as? String == "result" else { continue }
                guard message["is_error"] as? Bool != true, let result = message["result"] as? String else { break }
                return result
            }
            throw RewriteError.failed
        } onCancel: {
            session.process.terminate()
        }
    }

    // MARK: - Codex

    private func codexSession() async throws -> Session {
        if let codex, codex.process.isRunning { return codex }
        guard let path = Self.path(for: .codex), let session = Session(path: path, arguments: ["app-server"], model: "") else {
            throw RewriteError.notInstalled
        }
        _ = try await session.call("initialize", ["clientInfo": ["name": "diduny", "title": "Diduny", "version": "1"]])
        try session.send(["method": "initialized"])
        codex = session
        return session
    }

    /// No commands, no apps, no images, no web search: the model only writes text.
    private static let codexNoTools: [String: Any] = [
        "web_search": "disabled",
        "features": ["shell_tool": false, "unified_exec": false, "apps": false, "view_image": false],
    ]

    private func codexModels() async throws -> [String] {
        let result = try await codexSession().call("model/list", [:])
        return (result["data"] as? [[String: Any]] ?? []).compactMap { $0["id"] as? String }
    }

    /// A new thread for each request (nothing kept between them), with the tools off (`codexNoTools`). The
    /// read-only sandbox with no network stays as the second line.
    private func runCodex(_ prompt: String, model: String, keepReady: Bool) async throws -> String {
        let session = try await codexSession()
        do {
            return try await withTaskCancellationHandler {
                try await self.codexTurn(prompt, model: model, keepReady: keepReady, session: session)
            } onCancel: {
                session.process.terminate()
            }
        } catch {
            // A stopped turn leaves its messages in the pipe; the next request starts a clean server.
            stop(&codex)
            throw error
        }
    }

    private func codexTurn(_ prompt: String, model: String, keepReady: Bool, session: Session) async throws -> String {
        var thread: [String: Any] = [
            "ephemeral": true, "sandbox": "read-only", "approvalPolicy": "never",
            "cwd": Self.workingDirectory.path, "config": Self.codexNoTools,
        ]
        if !model.isEmpty { thread["model"] = model }
        let started = try await session.call("thread/start", thread)
        guard let threadID = (started["thread"] as? [String: Any])?["id"] as? String else { throw RewriteError.failed }
        _ = try await session.call("turn/start", ["threadId": threadID, "input": [["type": "text", "text": prompt]]])
        var answer: String?
        while let message = try await session.next() {
            let params = message["params"] as? [String: Any]
            switch message["method"] as? String {
            case "item/completed":
                if let item = params?["item"] as? [String: Any], item["type"] as? String == "agentMessage" {
                    answer = item["text"] as? String
                }
            case "turn/completed":
                guard (params?["turn"] as? [String: Any])?["status"] as? String == "completed", let answer else {
                    throw RewriteError.failed
                }
                if !keepReady { stop(&codex) }
                return answer
            default:
                break
            }
        }
        throw RewriteError.failed
    }

    // MARK: - Gemini CLI

    private func runGemini(_ prompt: String, model: String) async throws -> String {
        guard let path = Self.path(for: .gemini) else { throw RewriteError.notInstalled }
        // The empty folder is not trusted, so Gemini keeps its default mode: without a person to approve them,
        // commands, edits and web requests are refused. The text goes in on standard input, not in the arguments.
        let arguments = ["--approval-mode", "default", "-o", "json"] + (model.isEmpty ? [] : ["-m", model])
            + ["-p", "Do the task above. Use no tools."]
        guard let text = await Self.run(path, arguments, input: prompt, timeout: 120),
              let object = try? JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any],
              let response = object["response"] as? String
        else { throw RewriteError.failed }
        return response
    }

    // MARK: - Ollama

    private static func ollama(_ endpoint: String) -> URL {
        URL(string: "http://127.0.0.1:11434/api/\(endpoint)")! // swiftlint:disable:this force_unwrapping
    }

    private func ollamaGenerate(_ body: [String: Any]) async throws -> [String: Any] {
        var request = URLRequest(url: Self.ollama("generate"), timeoutInterval: 120)
        request.httpMethod = "POST"
        request.httpBody = try JSONSerialization.data(withJSONObject: body.merging(["stream": false]) { first, _ in first })
        let (data, response) = try await URLSession.shared.data(for: request)
        guard (response as? HTTPURLResponse)?.statusCode == 200,
              let object = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        else { throw RewriteError.failed }
        return object
    }

    private func runOllama(_ prompt: String, model: String) async throws -> String {
        var name = model
        if name.isEmpty { name = await models(for: .ollama).first ?? "" }
        guard !name.isEmpty else { throw RewriteError.notInstalled }
        let result = try await ollamaGenerate(["model": name, "prompt": prompt, "keep_alive": "30m"])
        guard let response = result["response"] as? String else { throw RewriteError.failed }
        return response
    }
}

/// What the app asks the engine for, with the person's settings.
@MainActor
enum RewriteService {
    /// Rewrites wait longer than a translation by Diduny Cloud: a model writes the text again.
    static let timeoutSeconds: Double = 60
    static let dictationTimeoutSeconds: Double = 20

    static func provider(for style: RewriteStyle?, settings: SettingsStorage = .shared) -> RewriteProvider? {
        style?.provider.flatMap(RewriteProvider.init) ?? settings.rewriteProvider
    }

    static func context(_ settings: SettingsStorage) -> RewritePrompt.Context {
        .init(vocabulary: settings.speechVocabularyTerms, domain: settings.speechDomain,
              fillerWords: settings.fillerWords, glossary: settings.speechTranslationTerms)
    }

    static func rewrite(
        _ text: String, style: RewriteStyle, fromDictation: Bool = false, settings: SettingsStorage = .shared
    ) async throws -> String {
        let prompt = RewritePrompt.rewrite(
            text: text, instruction: style.instruction, context: context(settings),
            fromDictation: fromDictation, ukrainian: RewritePrompt.interfaceIsUkrainian
        )
        return try await complete(prompt, provider: provider(for: style, settings: settings), settings: settings)
    }

    /// Into the other language of the default pair, as "Translate" does.
    static func translate(_ text: String, settings: SettingsStorage = .shared) async throws -> String {
        let target = InplaceTranslationService.direction(for: text, pair: settings.defaultTranslationLanguagePair).target
        let ukrainian = RewritePrompt.interfaceIsUkrainian
        let name = Locale(identifier: ukrainian ? "uk" : "en").localizedString(forLanguageCode: target) ?? target
        let prompt = RewritePrompt.translation(text: text, targetLanguage: name, context: context(settings), ukrainian: ukrainian)
        return try await complete(prompt, provider: settings.rewriteProvider, settings: settings)
    }

    /// "Style after dictation": the dictated text in that style, or the text itself when no style is set,
    /// no provider is chosen, or the provider fails or is slow. A dictation is never lost to a rewrite.
    static func applyDictationStyle(to text: String, settings: SettingsStorage = .shared) async -> String {
        guard let id = settings.rewriteDictationStyleID,
              let style = settings.rewriteStyles.first(where: { $0.id == id }), style.isUsable,
              provider(for: style, settings: settings) != nil
        else { return text }
        do {
            return try await InplaceTranslationService.withTimeout(seconds: dictationTimeoutSeconds) {
                try await rewrite(text, style: style, fromDictation: true, settings: settings)
            }
        } catch {
            Log.app.error("[Rewrite] dictation style failed: \(String(describing: type(of: error)), privacy: .public)")
            return text
        }
    }

    /// At launch and after a change in Settings > Styles.
    static func warm(settings: SettingsStorage = .shared) {
        let provider = settings.rewriteProvider
        let model = provider.map(settings.rewriteModel) ?? ""
        let keepReady = settings.rewriteKeepsProviderReady
        Task { await RewriteEngine.shared.warm(provider: provider, model: model, keepReady: keepReady) }
    }

    private static func complete(_ prompt: String, provider: RewriteProvider?, settings: SettingsStorage) async throws -> String {
        guard let provider else { throw RewriteError.noProvider }
        return try await RewriteEngine.shared.complete(
            prompt: prompt, provider: provider, model: settings.rewriteModel(for: provider),
            keepReady: settings.rewriteKeepsProviderReady
        )
    }
}
