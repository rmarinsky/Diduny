import AppKit
import ImageIO

/// Decodes an image file no larger than it is shown (CLIP-1): the history preview decoded the full image
/// for every row the pointer passed.
enum ImageThumbnailLoader {
    /// At most `maxPixelSize` on the longer side; nil when the file is not an image. Runs off the main actor.
    nonisolated static func load(_ url: URL, maxPixelSize: Int) async -> NSImage? {
        decode(url, maxPixelSize: maxPixelSize)
    }

    nonisolated static func decode(_ url: URL, maxPixelSize: Int) -> NSImage? {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary) else {
            return nil
        }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceThumbnailMaxPixelSize: max(1, maxPixelSize)
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        return NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
    }
}
