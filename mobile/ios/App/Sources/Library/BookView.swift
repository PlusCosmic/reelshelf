import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// One book's clips (or all library clips when `book == nil`), newest first, grouped into gaming nights.
struct BookView: View {
    let book: GameCategory?

    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var clips: [Clip] = []
    @State private var page: Int32 = 1
    @State private var totalPages: Int64 = 1
    @State private var totalClips: Int64?
    @State private var loading = false
    @State private var loadFailed = false
    @State private var legends: [LegendCount] = []
    @State private var legend: String?
    @State private var toast: Toast?

    private static let pageSize: Int32 = 48
    private static let pollInterval: Duration = .seconds(5)

    /// Apex Legends books can be filtered by the legend each clip was played as.
    private var showsLegends: Bool {
        guard let book else { return false }
        return book.slug == "apex-legends" || book.name.caseInsensitiveCompare("Apex Legends") == .orderedSame
    }

    /// Clips still on their way: the list checks back until they're ready.
    private var anyProcessing: Bool {
        clips.contains { [.awaitingUpload, .uploaded, .processing].contains($0.video.status) }
    }

    private var allLegendsTotal: Int? {
        if let book, let count = model.totals(for: book.id)?.clipCount {
            return Int(count)
        }
        return totalClips.map(Int.init)
    }

    var body: some View {
        let nights = GamingSession.group(clips) { $0.createdAt }
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 12) {
                Text(book?.name ?? L10n.allClipsTitle)
                    .font(Typography.display)
                    .foregroundStyle(palette.fg)
                    .padding(.horizontal, 16)
                    .padding(.top, 4)

                if showsLegends, !legends.isEmpty {
                    LegendChips(legends: legends, totalCount: allLegendsTotal, selection: $legend)
                        .padding(.vertical, 2)
                }

                if loadFailed && clips.isEmpty {
                    InlineMessage(text: L10n.bookLoadFailed)
                        .padding(.horizontal, 16)
                } else if clips.isEmpty && !loading {
                    Text(book == nil ? L10n.shelfNoRecentClips : L10n.bookEmpty)
                        .foregroundStyle(palette.fgSoft)
                        .padding(.horizontal, 16)
                        .padding(.top, 8)
                }

                ForEach(nights) { night in
                    VStack(alignment: .leading, spacing: 8) {
                        NightHeader(day: night.day, count: night.items.count)
                            .padding(.horizontal, 16)
                            .padding(.top, 6)

                        ForEach(night.items, id: \.clipId) { clip in
                            let gameName = book == nil ? model.bookName(for: clip) : nil
                            let ready = clip.video.status == .ready
                            Group {
                                if ready {
                                    NavigationLink {
                                        ClipPlayerView(clip: clip) { change in apply(change) }
                                    } label: {
                                        ClipCard(clip: clip, gameName: gameName)
                                    }
                                    .buttonStyle(.plain)
                                } else {
                                    ClipCard(clip: clip, gameName: gameName)
                                }
                            }
                            .padding(.horizontal, 16)
                            .onAppear {
                                if clip.clipId == clips.last?.clipId { Task { await loadMore() } }
                            }
                        }
                    }
                }
            }
            .padding(.bottom, floatingButtonClearance)
        }
        .background(palette.bg)
        .navigationTitle("")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar(.visible, for: .navigationBar)
        .refreshable { await reload() }
        .task(id: legend) { await reload() }
        .task {
            if showsLegends {
                legends = (try? await model.client.getClipLegends().ok.body.json) ?? []
            }
        }
        .task(id: anyProcessing) {
            // While clips are getting ready, look again every few seconds.
            while anyProcessing, !Task.isCancelled {
                try? await Task.sleep(for: Self.pollInterval)
                guard !Task.isCancelled else { return }
                await reload(quietly: true)
            }
        }
        .toast($toast)
        .addClipsButton(bookID: book?.id)
    }

    private func reload(quietly: Bool = false) async {
        if !quietly { loading = true }
        defer { loading = false }
        do {
            let response = try await fetch(page: 1)
            clips = response.clips
            totalPages = response.totalPages
            if legend == nil {
                totalClips = response.totalClips
            }
            page = 1
            loadFailed = false
        } catch {
            if !quietly { loadFailed = true }
        }
    }

    private func loadMore() async {
        guard !loading, Int64(page) < totalPages else { return }
        loading = true
        defer { loading = false }
        if let response = try? await fetch(page: page + 1) {
            let known = Set(clips.map(\.clipId))
            clips += response.clips.filter { !known.contains($0.clipId) }
            page += 1
            totalPages = response.totalPages
        }
    }

    private func fetch(page: Int32) async throws -> Components.Schemas.PagedClipsResponse {
        try await model.client.getClips(query: .init(
            page: page,
            pageSize: Self.pageSize,
            categoryId: book?.id,
            legend: legend
        )).ok.body.json
    }

    private func apply(_ change: ClipChange) {
        switch change {
        case let .renamed(clip):
            if let index = clips.firstIndex(where: { $0.clipId == clip.clipId }) {
                clips[index] = clip
            }
        case let .binned(clip):
            clips.removeAll { $0.clipId == clip.clipId }
            Task { await model.refreshShelf() }
            toast = Toast(message: L10n.toastBinned, actionTitle: L10n.toastUndo) {
                Task { await undoBin(clip) }
            }
        }
    }

    private func undoBin(_ clip: Clip) async {
        do {
            _ = try await model.client.restoreClips(body: .json(.init(clipIds: [clip.clipId]))).ok
            await reload(quietly: true)
            await model.refreshShelf()
            toast = Toast(message: L10n.toastRestored)
        } catch {
            toast = Toast(message: L10n.toastUndoFailed)
        }
    }
}

/// What the player did to a clip, for the list it came from.
enum ClipChange {
    case renamed(Clip)
    case binned(Clip)
}

private struct NightHeader: View {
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

/// A rounded clip card used on the shelf's Recent clips and inside each book.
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
