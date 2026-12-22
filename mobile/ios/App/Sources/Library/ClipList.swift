import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// A page-at-a-time list of clips, newest first: the whole library, or one book's, narrowed by legend.
@MainActor @Observable
final class ClipFeed {
    struct Filter: Equatable {
        var bookID: String?
        var legend: String?
        var search: String?
    }

    private(set) var clips: [Clip] = []
    private(set) var loading = false
    private(set) var loadFailed = false
    private var filter = Filter()
    private var page: Int32 = 1
    private var totalPages: Int64 = 1
    /// Counts each fresh load, so an answer for a list that has since changed is dropped.
    private var generation = 0

    private static let pageSize: Int32 = 48

    /// Clips still on their way: the list checks back until they're ready.
    var anyProcessing: Bool {
        clips.contains { [.awaitingUpload, .uploaded, .processing].contains($0.video.status) }
    }

    /// Shows the clips a filter matches. Another book empties the list while its own clips load; narrowing
    /// within a book keeps what is there until the answer arrives, so the list does not collapse mid-search.
    func show(_ filter: Filter, client: Client) async {
        if filter != self.filter {
            if filter.bookID != self.filter.bookID { clips = [] }
            self.filter = filter
        }
        await reload(client: client)
    }

    func reload(client: Client, quietly: Bool = false) async {
        generation += 1
        let current = generation
        if !quietly { loading = true }
        do {
            let response = try await fetch(page: 1, client: client)
            guard current == generation else { return }
            clips = response.clips
            totalPages = response.totalPages
            page = 1
            loading = false
            loadFailed = false
        } catch {
            guard current == generation else { return }
            loading = false
            if !quietly, !Task.isCancelled { loadFailed = true }
        }
    }

    func loadMore(client: Client) async {
        guard !loading, Int64(page) < totalPages else { return }
        loading = true
        let current = generation
        let response = try? await fetch(page: page + 1, client: client)
        guard current == generation else { return }
        loading = false
        if let response {
            let known = Set(clips.map(\.clipId))
            clips += response.clips.filter { !known.contains($0.clipId) }
            page += 1
            totalPages = response.totalPages
        }
    }

    func replace(_ clip: Clip) {
        if let index = clips.firstIndex(where: { $0.clipId == clip.clipId }) {
            clips[index] = clip
        }
    }

    func remove(_ clip: Clip) {
        clips.removeAll { $0.clipId == clip.clipId }
    }

    private func fetch(page: Int32, client: Client) async throws -> Components.Schemas.PagedClipsResponse {
        try await client.getClips(query: .init(
            page: page,
            pageSize: Self.pageSize,
            categoryId: filter.bookID,
            search: filter.search,
            legend: filter.legend
        )).ok.body.json
    }
}

/// What the player did to a clip, for the list it came from.
enum ClipChange {
    case renamed(Clip)
    case binned(Clip)
}

struct NightHeader: View {
    let day: Date
    let count: Int
    @Environment(\.palette) private var palette

    var body: some View {
        HStack {
            Text(day.formatted(.dateTime.weekday(.wide).day().month(.wide)))
            Spacer()
            Text(L10n.clipCount(count))
        }
        .font(.footnote.weight(.medium))
        .foregroundStyle(palette.fgSoft)
    }
}

/// A rounded clip card in the library's list.
struct ClipCard: View {
    let clip: Clip
    var gameName: String?
    @Environment(\.palette) private var palette

    var body: some View {
        ClipRow(clip: clip, gameName: gameName)
            .padding(8)
            .background(palette.surface, in: RoundedRectangle(cornerRadius: 10))
            .overlay(RoundedRectangle(cornerRadius: 10).stroke(palette.line, lineWidth: 1))
    }
}

struct ClipRow: View {
    let clip: Clip
    var gameName: String?
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            ZStack {
                Rectangle().fill(palette.bgSoft)
                if let url = clip.video.thumbnailUrl.flatMap(URL.init(string:)) {
                    AsyncImage(url: url) { image in
                        image.resizable().aspectRatio(contentMode: .fill)
                    } placeholder: {
                        palette.bgSoft
                    }
                }
                if isProcessing {
                    let progress = Int(clip.video.encodeProgress)
                    if progress > 0 {
                        Text("\(progress)%")
                            .font(.caption.monospacedDigit().weight(.bold))
                            .foregroundStyle(palette.accent)
                    } else {
                        ProgressView().tint(palette.accent)
                    }
                } else {
                    VStack {
                        Spacer()
                        HStack {
                            Spacer()
                            Text(BookStyle.formatDuration(Double(clip.video.durationSeconds)))
                                .font(.caption2.monospacedDigit().weight(.semibold))
                                .padding(.horizontal, 5)
                                .padding(.vertical, 1.5)
                                .background(.black.opacity(0.72), in: RoundedRectangle(cornerRadius: 4))
                                .foregroundStyle(.white)
                                .padding(4)
                        }
                    }
                }
            }
            .frame(width: 106, height: 60)
            .clipShape(RoundedRectangle(cornerRadius: 6))

            VStack(alignment: .leading, spacing: 4) {
                Text(clip.video.title)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(palette.fg)
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                status
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var isProcessing: Bool {
        [.awaitingUpload, .uploaded, .processing].contains(clip.video.status)
    }

    private var readyMetadata: String {
        var parts: [String] = []
        if let gameName, !gameName.isEmpty {
            parts.append(gameName)
        }
        if let legend = clip.legend, !legend.isEmpty {
            parts.append(legend)
        }
        parts.append(clip.createdAt.formatted(.relative(presentation: .named)))
        return parts.joined(separator: " · ")
    }

    @ViewBuilder private var status: some View {
        switch clip.video.status {
        case .ready:
            Text(readyMetadata)
                .font(.caption)
                .foregroundStyle(palette.fgSoft)
                .lineLimit(1)
        case .awaitingUpload:
            Label(L10n.clipUploading, systemImage: "arrow.up.circle").statusStyle(palette.info)
        case .uploaded, .processing:
            let progress = Int(clip.video.encodeProgress)
            VStack(alignment: .leading, spacing: 5) {
                Text(progress > 0 ? L10n.clipGettingReadyProgress(progress) : L10n.clipGettingReady)
                    .font(.caption)
                    .foregroundStyle(palette.fgSoft)
                if progress > 0 {
                    ProgressView(value: min(1, Double(progress) / 100.0))
                        .tint(palette.accent)
                }
            }
        case .encodeFailed:
            Label(L10n.clipProcessingFailed, systemImage: "exclamationmark.triangle").statusStyle(palette.danger)
        case .uploadFailed:
            Label(L10n.clipUploadFailed, systemImage: "exclamationmark.triangle").statusStyle(palette.danger)
        }
    }
}

private extension Label where Title == Text, Icon == Image {
    func statusStyle(_ color: Color) -> some View {
        font(.caption).foregroundStyle(color)
    }
}

/// Apex Legends: filter the book by legend.
struct LegendChips: View {
    let legends: [LegendCount]
    var totalCount: Int?
    @Binding var selection: String?
    @Environment(\.palette) private var palette

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                let allTitle = totalCount.map { L10n.bookAllLegendsCount($0) } ?? L10n.bookAllLegends
                chip(allTitle, selected: selection == nil) { selection = nil }
                ForEach(legends, id: \.legend) { legend in
                    chip(L10n.bookLegendCount(legend.legend, Int(legend.count)), selected: selection == legend.legend) {
                        selection = legend.legend
                    }
                }
            }
            .padding(.horizontal, 16)
        }
    }

    private func chip(_ title: String, selected: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.footnote.weight(.semibold))
                .padding(.horizontal, 12)
                .frame(minHeight: 32)
                .foregroundStyle(selected ? palette.accentInk : palette.fgSoft)
                .background(selected ? palette.accent.opacity(0.16) : palette.surface, in: Capsule())
                .overlay(Capsule().stroke(selected ? palette.accent : palette.line, lineWidth: 1))
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
