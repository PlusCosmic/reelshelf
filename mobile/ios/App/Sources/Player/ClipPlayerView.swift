import AVKit
import ReelshelfAPI
import ReelshelfCore
import SwiftUI
import VideoToolbox

/// Plays a clip with the system player (AirPlay, picture in picture), with rename, share and move to bin.
struct ClipPlayerView: View {
    let onChange: (ClipChange) -> Void

    @State private var clip: Clip
    @State private var player: AVPlayer?
    @State private var renaming = false
    @State private var newTitle = ""
    @State private var sharing: ShareRequest?
    @State private var working = false
    @State private var toast: Toast?
    @State private var mutedObservation: NSKeyValueObservation?
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    init(clip: Clip, onChange: @escaping (ClipChange) -> Void) {
        _clip = State(initialValue: clip)
        self.onChange = onChange
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Group {
                if let player {
                    SystemPlayer(player: player)
                } else {
                    ZStack {
                        Color.black
                        Text(L10n.playerUnavailable).foregroundStyle(.white.opacity(0.8))
                    }
                }
            }
            .aspectRatio(16 / 9, contentMode: .fit)
            .clipShape(RoundedRectangle(cornerRadius: 8))

            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(clip.video.title).font(Typography.title)
                    Text(metadataLine)
                        .font(.footnote)
                        .foregroundStyle(palette.fgSoft)
                }
                Spacer()
                HStack(spacing: 8) {
                    iconButton(L10n.playerRename, systemImage: "pencil") {
                        newTitle = clip.video.title
                        renaming = true
                    }
                    iconButton(L10n.playerShare, systemImage: "square.and.arrow.up") {
                        Task { await share() }
                    }
                    iconButton(L10n.playerMoveToBin, systemImage: "trash", destructive: true) {
                        Task { await moveToBin() }
                    }
                }
                .disabled(working)
            }
            Spacer()
        }
        .padding(16)
        .background(palette.bg)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar(.visible, for: .navigationBar)
        .task { await start() }
        .onDisappear {
            player?.pause()
            mutedObservation = nil
        }
        .alert(L10n.renameTitle, isPresented: $renaming) {
            TextField(L10n.renamePlaceholder, text: $newTitle)
            Button(L10n.cancel, role: .cancel) {}
            Button(L10n.save) { Task { await rename() } }
        }
        .sheet(item: $sharing) { request in
            ShareSheet(request: request, client: model.client, tokens: model.tokens)
                .presentationDetents([.medium, .large])
                .ignoresSafeArea()
        }
        .toast($toast)
    }

    private var metadataLine: String {
        var parts = [clip.createdAt.formatted(.relative(presentation: .named))]
        if let legend = clip.legend, !legend.isEmpty {
            parts.append(legend)
        }
        parts.append(BookStyle.formatDuration(Double(clip.video.durationSeconds)))
        return parts.joined(separator: " · ")
    }

    private func iconButton(_ label: String, systemImage: String, destructive: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: 16, weight: .medium))
                .foregroundStyle(destructive ? palette.danger : palette.fg)
                .frame(width: 38, height: 38)
                .background(
                    destructive ? palette.danger.opacity(0.08) : palette.surface,
                    in: RoundedRectangle(cornerRadius: 8)
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 8)
                        .stroke(destructive ? palette.danger.opacity(0.35) : palette.line, lineWidth: 1)
                )
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }

    /// Picks the source (AV1 with hardware, else the H.264 stream) and remembers the mute setting.
    private func start() async {
        guard player == nil else { return }
        let hardwareAV1 = VTIsHardwareDecodeSupported(kCMVideoCodecType_AV1)
        let family: PlaybackDeviceFamily = UIDevice.current.userInterfaceIdiom == .pad ? .ipad : .iphonePre15Pro
        guard let choice = PlaybackSelection.choose(from: clip.video.sources, hardwareAV1: hardwareAV1, deviceFamily: family),
              let url = URL(string: choice.source.url)
        else {
            return
        }

        let client = model.client
        let clipID = clip.clipId
        if let fallback = choice.fallback {
            Task.detached { _ = try? await client.reportPlaybackFallback(body: .json(fallback)) }
        }
        if !clip.isViewed {
            Task.detached { _ = try? await client.markVideoAsViewed(path: .init(clipId: clipID)) }
        }

        let player = AVPlayer(url: url)
        player.isMuted = model.preferences.playerMuted
        player.volume = model.preferences.playerVolume
        let preferences = model.preferences
        mutedObservation = player.observe(\.isMuted, options: [.new]) { player, _ in
            let muted = player.isMuted
            Task { @MainActor in preferences.playerMuted = muted }
        }
        self.player = player
        player.play()
    }

    private func rename() async {
        let title = newTitle.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty, title != clip.video.title else { return }
        working = true
        defer { working = false }
        do {
            let updated = try await model.client.updateClipTitle(
                path: .init(clipId: clip.clipId),
                body: .json(.init(title: title))
            ).ok.body.json
            clip = updated
            onChange(.renamed(updated))
        } catch {
            toast = Toast(message: L10n.renameFailed)
        }
    }

    private func share() async {
        working = true
        defer { working = false }
        do {
            let response = try await model.client.shareVideo(path: .init(clipId: clip.clipId)).ok.body.json
            let link = URL(string: response.sharePath, relativeTo: AppInfo.siteURL)?.absoluteURL ?? AppInfo.siteURL
            sharing = ShareRequest(link: link, title: clip.video.title, videoID: clip.videoId)
        } catch {
            toast = Toast(message: L10n.shareFailed)
        }
    }

    private func moveToBin() async {
        working = true
        defer { working = false }
        do {
            _ = try await model.client.binClips(body: .json(.init(clipIds: [clip.clipId]))).ok
            player?.pause()
            onChange(.binned(clip))
            dismiss()
        } catch {
            toast = Toast(message: L10n.toastBinFailed)
        }
    }
}

/// `AVPlayerViewController`, for the system controls, AirPlay and picture in picture.
private struct SystemPlayer: UIViewControllerRepresentable {
    let player: AVPlayer

    func makeUIViewController(context: Context) -> AVPlayerViewController {
        let controller = AVPlayerViewController()
        controller.player = player
        controller.allowsPictureInPicturePlayback = true
        controller.canStartPictureInPictureAutomaticallyFromInline = true
        return controller
    }

    func updateUIViewController(_ controller: AVPlayerViewController, context: Context) {
        if controller.player !== player {
            controller.player = player
        }
    }
}
