import Foundation
import Network

/// A local WebSocket server that speaks the Diduny realtime proxy's Stop contract (moved from
/// `CloudTranscriptionServiceE2ETests` for DICT-2). It answers the config with `proxy_ready`, `finalize` with
/// `<fin>`, and the empty end-of-stream frame with the last words, `finished` and a close.
final class LocalRealtimeServer: @unchecked Sendable {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "diduny.local-realtime-server")
    private var connections: [NWConnection] = []
    private var live: Set<ObjectIdentifier> = []
    private var configs = 0

    private let sendFinished: Bool
    /// Delay before `proxy_ready`; nil never sends it.
    private let proxyReadyDelay: Duration?
    /// Close code sent right after `proxy_ready` (for example 1001), or nil.
    private let closeAfterReady: UInt16?
    /// The first this many connections are dropped (TCP, no close frame) right after `proxy_ready`.
    private var dropsAfterReady: Int

    init(
        sendFinished: Bool = true,
        proxyReadyDelay: Duration? = .zero,
        closeAfterReady: UInt16? = nil,
        dropsAfterReady: Int = 0
    ) throws {
        self.sendFinished = sendFinished
        self.proxyReadyDelay = proxyReadyDelay
        self.closeAfterReady = closeAfterReady
        self.dropsAfterReady = dropsAfterReady
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        parameters.defaultProtocolStack.applicationProtocols.insert(NWProtocolWebSocket.Options(), at: 0)
        listener = try NWListener(using: parameters)
    }

    /// Connections the server still holds open.
    var openConnections: Int { queue.sync { live.count } }
    /// Config frames received (one per connect that got as far as sending it).
    var configsReceived: Int { queue.sync { configs } }

    func start() async throws -> UInt16 {
        try await withCheckedThrowingContinuation { continuation in
            listener.stateUpdateHandler = { [self] state in
                switch state {
                case .ready:
                    listener.stateUpdateHandler = nil
                    continuation.resume(returning: listener.port!.rawValue)
                case let .failed(error):
                    listener.stateUpdateHandler = nil
                    continuation.resume(throwing: error)
                default: break
                }
            }
            listener.newConnectionHandler = { [self] connection in
                connections.append(connection)
                let id = ObjectIdentifier(connection)
                live.insert(id)
                connection.stateUpdateHandler = { [self] state in
                    switch state {
                    case .failed, .cancelled: live.remove(id)
                    default: break
                    }
                }
                connection.start(queue: queue)
                receive(connection)
            }
            listener.start(queue: queue)
        }
    }

    private func receive(_ connection: NWConnection) {
        connection.receiveMessage { [self] data, context, _, error in
            guard error == nil else {
                connection.cancel()
                return
            }
            let metadata = context?.protocolMetadata(definition: NWProtocolWebSocket.definition) as? NWProtocolWebSocket.Metadata
            if metadata?.opcode == .text {
                let text = String(data: data ?? Data(), encoding: .utf8) ?? ""
                if text.isEmpty {
                    send(#"{"tokens":[{"text":"last words","is_final":true,"language":"en","translation_status":"translation"}]}"#, on: connection)
                    let closeConnection = {
                        let metadata = NWProtocolWebSocket.Metadata(opcode: .close)
                        metadata.closeCode = .protocolCode(.normalClosure)
                        let close = NWConnection.ContentContext(identifier: "close", metadata: [metadata])
                        connection.send(content: nil, contentContext: close, isComplete: true, completion: .contentProcessed { _ in })
                    }
                    if sendFinished {
                        send(#"{"tokens":[],"finished":true}"#, on: connection, completion: closeConnection)
                    } else {
                        closeConnection()
                    }
                } else if text.contains("finalize") {
                    send(#"{"tokens":[{"text":"<fin>","is_final":true}]}"#, on: connection)
                } else {
                    configs += 1
                    if proxyReadyDelay == .zero {
                        send(#"{"type":"proxy_ready"}"#, on: connection) { [self] in afterReady(connection) }
                    } else if let proxyReadyDelay {
                        let seconds = Double(proxyReadyDelay.components.seconds)
                            + Double(proxyReadyDelay.components.attoseconds) / 1e18
                        queue.asyncAfter(deadline: .now() + seconds) { [self] in
                            send(#"{"type":"proxy_ready"}"#, on: connection)
                        }
                    }
                }
            }
            // Empty binary frames are audio, not end-of-stream.
            if metadata?.opcode == .close {
                connection.cancel()
            } else {
                receive(connection)
            }
        }
    }

    /// Runs on `queue` after `proxy_ready` was sent: a close frame or a dropped connection when the test asks for one.
    private func afterReady(_ connection: NWConnection) {
        if let code = closeAfterReady {
            let metadata = NWProtocolWebSocket.Metadata(opcode: .close)
            metadata.closeCode = .protocolCode(NWProtocolWebSocket.CloseCode.Defined(rawValue: code) ?? .goingAway)
            let close = NWConnection.ContentContext(identifier: "close", metadata: [metadata])
            connection.send(content: nil, contentContext: close, isComplete: true, completion: .contentProcessed { _ in })
        } else if dropsAfterReady > 0 {
            dropsAfterReady -= 1
            connection.forceCancel()
        }
    }

    private func send(_ text: String, on connection: NWConnection, completion: (() -> Void)? = nil) {
        let context = NWConnection.ContentContext(identifier: "response", metadata: [NWProtocolWebSocket.Metadata(opcode: .text)])
        connection.send(content: Data(text.utf8), contentContext: context, isComplete: true, completion: .contentProcessed { _ in completion?() })
    }

    func stop() {
        queue.sync {
            listener.cancel()
            connections.forEach { $0.cancel() }
        }
    }
}
