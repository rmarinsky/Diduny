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

    /// MOD-1: an idle model is freed (here through critical memory pressure, which also covers "Keep loaded");
    /// the next transcription loads it again and reports the load time.
    func test_parakeetUnloadsWhenIdleAndReloads() async throws {
        try skipUnlessDownloaded()
        let clip = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures/speech-tts.m4a")
        _ = try await ParakeetBenchmarkEngine().transcribe(clip, language: "en")
        var loaded = await ParakeetModelStore.shared.isLoadedForTesting
        XCTAssertTrue(loaded)

        await ParakeetModelStore.unloader.unloadNowIfIdle(force: true)
        loaded = await ParakeetModelStore.shared.isLoadedForTesting
        XCTAssertFalse(loaded)

        let again = try await ParakeetBenchmarkEngine().transcribe(clip, language: "en")
        XCTAssertGreaterThan(again.loadSeconds, 0)
        XCTAssertFalse(again.text.isEmpty)
    }

    /// A use in progress keeps the model through memory pressure.
    func test_parakeetInUseIsNotUnloaded() async throws {
        try skipUnlessDownloaded()
        ParakeetModelStore.unloader.beginUse()
        defer { ParakeetModelStore.unloader.endUse() }
        _ = try await ParakeetModelStore.shared.loaded()
        await ParakeetModelStore.unloader.unloadNowIfIdle(force: true)
        let loaded = await ParakeetModelStore.shared.isLoadedForTesting
        XCTAssertTrue(loaded)
    }
}
