import Photos
import ReelshelfAPI
import ReelshelfCore
import SwiftUI
import UIKit

/// A clip's share link, and the video to save to Photos from the same sheet.
struct ShareRequest: Identifiable {
    let link: URL
    let title: String
    let videoID: String
    var id: String { link.absoluteString }
}

/// The system share sheet for a clip's link, with "Save to Photos" alongside.
struct ShareSheet: UIViewControllerRepresentable {
    let request: ShareRequest
    let client: Client
    let tokens: any SessionTokenStore

    func makeUIViewController(context: Context) -> UIActivityViewController {
        let save = SaveToPhotosActivity(videoID: request.videoID, tokens: tokens)
        let controller = UIActivityViewController(activityItems: [request.link], applicationActivities: [save])
        controller.excludedActivityTypes = [.saveToCameraRoll]
        return controller
    }

    func updateUIViewController(_ controller: UIActivityViewController, context: Context) {}
}

/// "Save to Photos": downloads the clip as H.264 (Photos can't keep AV1 on most phones) and adds it to the library.
final class SaveToPhotosActivity: UIActivity {
    private let videoID: String
    private let tokens: any SessionTokenStore

    init(videoID: String, tokens: any SessionTokenStore) {
        self.videoID = videoID
        self.tokens = tokens
        super.init()
    }

    override class var activityCategory: UIActivity.Category { .action }
    override var activityType: UIActivity.ActivityType? { UIActivity.ActivityType("app.reelshelf.ios.saveToPhotos") }
    override var activityTitle: String? { L10n.saveToPhotosTitle }
    override var activityImage: UIImage? { UIImage(systemName: "square.and.arrow.down") }
    override func canPerform(withActivityItems activityItems: [Any]) -> Bool { true }

    override var activityViewController: UIViewController? {
        // UIKit asks for this on the main thread.
        let activity = FinishingActivity(activity: self)
        let videoID = videoID
        let tokens = tokens
        return MainActor.assumeIsolated {
            let model = SaveToPhotosModel(videoID: videoID, tokens: tokens)
            let view = SaveToPhotosView(model: model) { saved in
                activity.activity.activityDidFinish(saved)
            }
            .reelshelfTheme(AppModel.shared.colorScheme, appearance: AppModel.shared.appearance)
            let controller = UIHostingController(rootView: view)
            controller.sheetPresentationController?.detents = [.medium()]
            return controller
        }
    }
}

/// The activity, handed to the main actor where UIKit already calls it.
private struct FinishingActivity: @unchecked Sendable {
    let activity: UIActivity
}

@MainActor @Observable
final class SaveToPhotosModel {
    enum State: Equatable {
        case downloading(Double)
        case saving
        case saved
        case failed(String)
    }

    private(set) var state: State = .downloading(0)
    let videoID: String
    let tokens: any SessionTokenStore

    init(videoID: String, tokens: any SessionTokenStore) {
        self.videoID = videoID
        self.tokens = tokens
    }

    func run() async {
        let access = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
        guard access == .authorized || access == .limited else {
            state = .failed(L10n.saveToPhotosDenied)
            return
        }

        do {
            let file = try await ClipDownloader.downloadH264(videoID: videoID, token: tokens.read()) { fraction in
                Task { @MainActor in self.state = .downloading(fraction) }
            }
            defer { try? FileManager.default.removeItem(at: file) }
            state = .saving
            try await PHPhotoLibrary.shared().performChanges {
                _ = PHAssetChangeRequest.creationRequestForAssetFromVideo(atFileURL: file)
            }
            state = .saved
        } catch {
            state = .failed(L10n.saveToPhotosFailed)
        }
    }
}

struct SaveToPhotosView: View {
    let model: SaveToPhotosModel
    let onFinish: (Bool) -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(L10n.saveToPhotosTitle).font(Typography.title)
            switch model.state {
            case let .downloading(fraction):
                ProgressView(value: fraction) { Text(L10n.saveToPhotosSaving) }
            case .saving:
                ProgressView { Text(L10n.saveToPhotosSaving) }
            case .saved:
                Label(L10n.saveToPhotosSaved, systemImage: "checkmark.circle.fill").foregroundStyle(palette.accent)
                Button(L10n.done) { onFinish(true) }.buttonStyle(FillButtonStyle())
            case let .failed(message):
                InlineMessage(text: message)
                Button(L10n.close) { onFinish(false) }.buttonStyle(OutlineButtonStyle())
            }
            Spacer()
        }
        .padding(24)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(palette.bg)
        .task { await model.run() }
    }
}

/// Downloads a clip as H.264 from `GET /api/ffmpeg/download/{videoId}?format=h264`, which redirects to a short-lived
/// signed URL. The redirect is followed by hand so the app session's token never goes to another host.
enum ClipDownloader {
    static func downloadH264(
        videoID: String,
        token: String?,
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> URL {
        var components = URLComponents(url: AppInfo.siteURL.appendingPathComponent("api/ffmpeg/download/\(videoID)"), resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "format", value: "h264")]
        var request = URLRequest(url: components.url!)
        request.setValue(AppInfo.clientHeader, forHTTPHeaderField: "X-Reelshelf-Client")
        if let token {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let redirects = RedirectCatcher()
        let session = URLSession(configuration: .ephemeral, delegate: redirects, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        let (_, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse, (300..<400).contains(http.statusCode),
              let location = http.value(forHTTPHeaderField: "Location"),
              let target = URL(string: location, relativeTo: request.url)?.absoluteURL
        else {
            throw URLError(.badServerResponse)
        }

        let (downloaded, fileResponse) = try await URLSession.shared.download(from: target, delegate: DownloadProgress(report: progress))
        guard let fileHTTP = fileResponse as? HTTPURLResponse, (200..<300).contains(fileHTTP.statusCode) else {
            throw URLError(.badServerResponse)
        }

        let destination = FileManager.default.temporaryDirectory.appendingPathComponent("\(videoID).mp4")
        try? FileManager.default.removeItem(at: destination)
        try FileManager.default.moveItem(at: downloaded, to: destination)
        return destination
    }
}

/// Stops at the first redirect so its `Location` can be read.
private final class RedirectCatcher: NSObject, URLSessionTaskDelegate {
    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest
    ) async -> URLRequest? {
        nil
    }
}

private final class DownloadProgress: NSObject, URLSessionDownloadDelegate {
    let report: @Sendable (Double) -> Void

    init(report: @escaping @Sendable (Double) -> Void) {
        self.report = report
    }

    func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didWriteData bytesWritten: Int64,
        totalBytesWritten: Int64,
        totalBytesExpectedToWrite: Int64
    ) {
        guard totalBytesExpectedToWrite > 0 else { return }
        report(Double(totalBytesWritten) / Double(totalBytesExpectedToWrite))
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {}
}
