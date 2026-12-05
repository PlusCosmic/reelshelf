import Foundation

/// Which of a clip's sources the phone plays. `AVPlayer` decodes AV1 only in hardware (A17 Pro and M3 onwards), so
/// a phone without it plays the H.264 stream (HLS) instead, and the API is told so it can count fallbacks.
public struct PlaybackChoice: Equatable, Sendable {
    public var source: PlaybackSource
    /// Set when the phone fell back from the AV1 file: what to send to `POST /api/playback/fallback`.
    public var fallback: PlaybackFallbackRequest?
}

public enum PlaybackDeviceFamily: String, Sendable {
    case iphonePre15Pro = "iphone_pre_15pro"
    case ipad
}

public enum PlaybackSelection {
    public static let hlsType = "application/vnd.apple.mpegurl"

    public static func isHLS(_ source: PlaybackSource) -> Bool {
        source._type.lowercased().hasPrefix(hlsType) || source.url.lowercased().contains(".m3u8")
    }

    public static func isAV1(_ source: PlaybackSource) -> Bool {
        source._type.lowercased().contains("av01")
    }

    /// The source to play, or nil when the clip has none.
    public static func choose(
        from sources: [PlaybackSource],
        hardwareAV1: Bool,
        deviceFamily: PlaybackDeviceFamily
    ) -> PlaybackChoice? {
        let av1 = sources.first(where: isAV1)
        let hls = sources.first(where: isHLS)
        let otherFile = sources.first { !isAV1($0) && !isHLS($0) }

        if hardwareAV1, let av1 {
            return PlaybackChoice(source: av1, fallback: nil)
        }

        if let hls {
            let fallback = av1.map { av1 in
                PlaybackFallbackRequest(
                    platform: "ios",
                    deviceFamily: deviceFamily.rawValue,
                    fpsBucket: fpsBucket(av1.fps),
                    reason: "no_decoder"
                )
            }
            return PlaybackChoice(source: hls, fallback: fallback)
        }

        if let file = otherFile ?? av1 ?? sources.first {
            return PlaybackChoice(source: file, fallback: nil)
        }

        return nil
    }

    /// `<=30`, `>30`, or `unknown` when the encode didn't record its frame rate.
    public static func fpsBucket(_ fps: Int32?) -> String {
        guard let fps, fps > 0 else { return "unknown" }
        return fps <= 30 ? "<=30" : ">30"
    }
}
