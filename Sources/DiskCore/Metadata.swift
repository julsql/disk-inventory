import AVFoundation
import Foundation
import ImageIO

struct MediaMetadata {
    var takenAt: String?
    var camera: String?
    var width: Int?
    var height: Int?
    var latitude: Double?
    var longitude: Double?
    var duration: Double?
    var codec: String?

    static let images: Set<String> = [
        "jpg", "jpeg", "png", "heic", "heif", "tif", "tiff", "gif", "bmp", "webp",
        "dng", "cr2", "cr3", "nef", "arw", "raf", "orf", "rw2",
    ]
    static let audioVideo: Set<String> = [
        "mov", "mp4", "m4v", "avi", "3gp", "mts", "m2ts", "mp3", "m4a", "wav", "aac", "aiff",
        "flac",
    ]

    static func read(_ url: URL) async -> MediaMetadata {
        let ext = url.pathExtension.lowercased()
        if images.contains(ext) { return image(url) }
        if audioVideo.contains(ext) { return await media(url) }
        return MediaMetadata()
    }

    private static func image(_ url: URL) -> MediaMetadata {
        var result = MediaMetadata()
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil)
                as? [CFString: Any] else { return result }
        result.width = properties[kCGImagePropertyPixelWidth] as? Int
        result.height = properties[kCGImagePropertyPixelHeight] as? Int
        let exif = properties[kCGImagePropertyExifDictionary] as? [CFString: Any]
        result.takenAt = exif?[kCGImagePropertyExifDateTimeOriginal] as? String
        let tiff = properties[kCGImagePropertyTIFFDictionary] as? [CFString: Any]
        let camera = [tiff?[kCGImagePropertyTIFFMake], tiff?[kCGImagePropertyTIFFModel]]
            .compactMap { $0 as? String }.joined(separator: " ")
        result.camera = camera.isEmpty ? nil : camera
        if let gps = properties[kCGImagePropertyGPSDictionary] as? [CFString: Any] {
            if let lat = gps[kCGImagePropertyGPSLatitude] as? Double {
                let south = gps[kCGImagePropertyGPSLatitudeRef] as? String == "S"
                result.latitude = south ? -lat : lat
            }
            if let lon = gps[kCGImagePropertyGPSLongitude] as? Double {
                let west = gps[kCGImagePropertyGPSLongitudeRef] as? String == "W"
                result.longitude = west ? -lon : lon
            }
        }
        return result
    }

    private static func media(_ url: URL) async -> MediaMetadata {
        var result = MediaMetadata()
        let asset = AVURLAsset(url: url)
        if let duration = try? await asset.load(.duration), duration.seconds.isFinite {
            result.duration = duration.seconds
        }
        if let item = try? await asset.load(.creationDate),
           let date = try? await item.load(.stringValue) {
            result.takenAt = date
        }
        let video = try? await asset.loadTracks(withMediaType: .video).first
        let audio = try? await asset.loadTracks(withMediaType: .audio).first
        if let video, let size = try? await video.load(.naturalSize) {
            result.width = Int(abs(size.width))
            result.height = Int(abs(size.height))
        }
        if let track = video ?? audio,
           let format = try? await track.load(.formatDescriptions).first {
            let code = CMFormatDescriptionGetMediaSubType(format)
            let bytes = [24, 16, 8, 0].map { UInt8((code >> $0) & 0xff) }
            result.codec = String(bytes: bytes, encoding: .ascii)?
                .trimmingCharacters(in: .whitespacesAndNewlines.union(.controlCharacters))
        }
        return result
    }
}
