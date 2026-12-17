@testable import Diduny
import Foundation
import XCTest

/// MOD-1 on a Mac with the selected Parakeet model downloaded (Apple silicon); skipped elsewhere (CI).
final class ParakeetIdleUnloadTests: XCTestCase {
    private func skipUnlessDownloaded() throws {
        try XCTSkipUnless(ParakeetModelStore.isSupportedHardware, "Needs Apple silicon")
        try XCTSkipUnless(ParakeetModel.selected.isSupported(), "The selected Parakeet model does not run on this macOS")
        try XCTSkipUnless(ParakeetModel.selected.isDownloaded, "Needs the selected Parakeet model downloaded")
    }

    /// Safety net (C1): after a load the store keeps the model: a second request reuses it (load time 0).
    func test_parakeetStaysLoadedAfterTranscription() async throws {
        try skipUnlessDownloaded()
        _ = try await ParakeetModelStore.shared.loaded()
        let (_, secondLoad) = try await ParakeetModelStore.shared.loaded()
        XCTAssertEqual(secondLoad, 0)
    }
}
