import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// One book's clips, newest first, grouped into gaming nights.
struct BookView: View {
    let book: GameCategory

    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var clips: [Clip] = []
    @State private var page: Int32 = 1
    @State private var totalPages: Int64 = 1
    @State private var loading = false
    @State private var loadFailed = false
    @State private var legends: [LegendCount] = []
    @State private var legend: String?
    @State private var toast: Toast?

    private static let pageSize: Int32 = 48
    private static let pollInterval: Duration = .seconds(5)

    /// Apex Legends books can be filtered by the legend each clip was played as.
    private var showsLegends: Bool {
        book.slug == "apex-legends" || book.name.caseInsensitiveCompare("Apex Legends") == .orderedSame
    }

    /// Clips still on their way: the list checks back until they're ready.
    private var anyProcessing: Bool {
        clips.contains { [.awaitingUpload, .uploaded, .processing].contains($0.video.status) }
    }

    var body: some View {
        let nights = GamingSession.group(clips) { $0.createdAt }
        List {
            if showsLegends, !legends.isEmpty {
                LegendChips(legends: legends, selection: $legend)
                    .listRowInsets(EdgeInsets(top: 8, leading: 0, bottom: 8, trailing: 0))
                    .listRowBackground(Color.clear)
                    .listRowSeparator(.hidden)
            }

            if loadFailed && clips.isEmpty {
                InlineMessage(text: L10n.bookLoadFailed).listRowBackground(Color.clear)
            } else if clips.isEmpty && !loading {
                Text(L10n.bookEmpty)
                    .foregroundStyle(palette.fgSoft)
                    .listRowBackground(Color.clear)
            }

            ForEach(nights) { night in
                Section {
                    ForEach(night.items, id: \.clipId) { clip in
                        NavigationLink {
                            ClipPlayerView(clip: clip) { change in apply(change) }
                        } label: {
                            ClipRow(clip: clip)
                        }
                        .disabled(clip.video.status != .ready)
                        .listRowBackground(palette.surface)
                        .onAppear {
                            if clip.clipId == clips.last?.clipId { Task { await loadMore() } }
                        }
                    }
                } header: {
                    NightHeader(day: night.day, count: night.items.count)
                }
            }

            Color.clear.frame(height: floatingButtonClearance)
                .listRowBackground(Color.clear)
                .listRowSeparator(.hidden)
        }
        .listStyle(.insetGrouped)
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(book.name)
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
        .addClipsButton(bookID: book.id)
    }

    private func reload(quietly: Bool = false) async {
        if !quietly { loading = true }
        defer { loading = false }
        do {
            let response = try await fetch(page: 1)
            clips = response.clips
            totalPages = response.totalPages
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
            categoryId: book.id,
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
            toast = Toast(message: L10n.toastBinned, actionTitle: L10n.toastUndo) {
                Task { await undoBin(clip) }
            }
        }
    }

    private func undoBin(_ clip: Clip) async {
        do {
            _ = try await model.client.restoreClips(body: .json(.init(clipIds: [clip.clipId]))).ok
            await reload(quietly: true)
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
        .textCase(nil)
    }
}

struct ClipRow: View {
    let clip: Clip
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            ZStack(alignment: .bottomTrailing) {
                Rectangle().fill(palette.bgSoft)
                if let url = clip.video.thumbnailUrl.flatMap(URL.init(string:)) {
                    AsyncImage(url: url) { image in
                        image.resizable().aspectRatio(contentMode: .fill)
                    } placeholder: {
                        palette.bgSoft
                    }
                }
                Text(BookStyle.formatDuration(Double(clip.video.durationSeconds)))
                    .font(.caption2.monospacedDigit().weight(.semibold))
                    .padding(.horizontal, 4)
                    .background(.black.opacity(0.6), in: RoundedRectangle(cornerRadius: 3))
                    .foregroundStyle(.white)
                    .padding(4)
            }
            .frame(width: 112, height: 63)
            .clipShape(RoundedRectangle(cornerRadius: 4))

            VStack(alignment: .leading, spacing: 4) {
                Text(clip.video.title)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(2)
                status
            }
        }
        .padding(.vertical, 4)
    }

    @ViewBuilder private var status: some View {
        switch clip.video.status {
        case .ready:
            Text(clip.createdAt.formatted(date: .omitted, time: .shortened))
                .font(.caption)
                .foregroundStyle(palette.fgSoft)
        case .awaitingUpload:
            Label(L10n.clipUploading, systemImage: "arrow.up.circle").statusStyle(palette.info)
        case .uploaded, .processing:
            let progress = clip.video.encodeProgress
            Label(progress > 0 ? L10n.clipGettingReadyProgress(Int(progress)) : L10n.clipGettingReady, systemImage: "hourglass")
                .statusStyle(palette.info)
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
    @Binding var selection: String?
    @Environment(\.palette) private var palette

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                chip(L10n.bookAllLegends, selected: selection == nil) { selection = nil }
                ForEach(legends, id: \.legend) { legend in
                    chip(legend.legend, selected: selection == legend.legend) { selection = legend.legend }
                }
            }
            .padding(.horizontal, 16)
        }
    }

    private func chip(_ title: String, selected: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.subheadline.weight(.medium))
                .padding(.horizontal, 12)
                .frame(minHeight: 32)
                .foregroundStyle(selected ? palette.fillInk : palette.fg)
                .background(selected ? palette.fill : palette.surface, in: Capsule())
                .overlay(Capsule().stroke(selected ? Color.clear : palette.line))
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
