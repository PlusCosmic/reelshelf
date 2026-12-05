@preconcurrency import AVFoundation
import ReelshelfCore
import SwiftUI

/// What the upload sheet thinks of one clip, given the clips above it.
struct ClipVerdict: Equatable {
    var decision: TrimDecision
    /// The longest this clip may be, for the trimmer and the passthrough check.
    var limitSeconds: Double?

    var canSend: Bool { decision == .fits }
}

@MainActor @Observable
final class UploadSheetModel {
    var clips: [StagedClip]
    var titles: [UUID: String]
    var trims: [UUID: TrimRange] = [:]
    var bookID: String?
    var books: [GameCategory]
    var budget: PlanBudget?

    init(clips: [StagedClip], books: [GameCategory], bookID: String?, budget: PlanBudget?) {
        self.clips = clips
        self.books = books
        self.bookID = bookID
        self.budget = budget
        titles = Dictionary(uniqueKeysWithValues: clips.map { ($0.id, $0.title) })
    }

    func length(of clip: StagedClip) -> Double {
        trims[clip.id]?.duration ?? clip.info.duration
    }

    /// Each clip's verdict, spending the plan in order. Without a plan (it didn't load) every clip is let through
    /// and the API has the last word.
    var verdicts: [UUID: ClipVerdict] {
        guard var budget else {
            return Dictionary(uniqueKeysWithValues: clips.map { ($0.id, ClipVerdict(decision: .fits, limitSeconds: nil)) })
        }

        var verdicts: [UUID: ClipVerdict] = [:]
        for clip in clips {
            let limit = budget.applicableLimitSeconds.map(Double.init)
            let decision = budget.decision(forDuration: length(of: clip))
            verdicts[clip.id] = ClipVerdict(decision: decision, limitSeconds: limit)
            if decision == .fits {
                budget = budget.adding(duration: length(of: clip))
            }
        }
        return verdicts
    }

    /// No clip can be added: show "Library full" in place of the sheet.
    var libraryFull: Bool {
        guard let budget, let remaining = budget.remainingSeconds else { return false }
        return remaining < budget.minBillableClipSeconds
    }

    /// The first clip that must be trimmed before it can be added.
    var firstNeedingTrim: StagedClip? {
        let verdicts = verdicts
        return clips.first { if case .mustTrim = verdicts[$0.id]?.decision { true } else { false } }
    }

    var sendable: [StagedClip] {
        let verdicts = verdicts
        return clips.filter { verdicts[$0.id]?.canSend == true }
    }

    var canSend: Bool {
        bookID != nil && !sendable.isEmpty && firstNeedingTrim == nil
    }

    func plans() -> [ClipPlan] {
        guard let bookID, let book = UUID(uuidString: bookID) else { return [] }
        let verdicts = verdicts
        return sendable.map { clip in
            let title = titles[clip.id]?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return ClipPlan(
                clip: clip,
                bookID: book,
                title: title.isEmpty ? clip.title : title,
                trim: trims[clip.id],
                limitSeconds: verdicts[clip.id]?.limitSeconds
            )
        }
    }
}

/// Book, titles and trims for clips about to be added; used by the app and the Share Extension.
struct UploadSheet: View {
    @Bindable var model: UploadSheetModel
    var sending: Bool
    let onAddGame: () -> Void
    let onCancel: () -> Void
    let onSend: ([ClipPlan]) -> Void

    @State private var trimming: StagedClip?
    @State private var openedAutomatically = false
    @Environment(\.palette) private var palette

    var body: some View {
        NavigationStack {
            Group {
                if model.libraryFull {
                    LibraryFullView(onClose: onCancel)
                } else {
                    form
                }
            }
            .background(palette.bg)
            .navigationTitle(L10n.uploadTitle)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(L10n.cancel, action: onCancel)
                }
            }
        }
        .sheet(item: $trimming) { clip in
            let verdict = model.verdicts[clip.id]
            TrimmerView(
                url: UploadJobStore.shared().stagedURL(clip.stagedPath),
                duration: clip.info.duration,
                maxLength: verdict?.limitSeconds,
                initial: model.trims[clip.id]
            ) { range in
                model.trims[clip.id] = range
            }
            .presentationDetents([.large])
        }
        .task {
            // The trimmer opens by itself for the first clip that's too long for the plan.
            guard !openedAutomatically, let clip = model.firstNeedingTrim else { return }
            openedAutomatically = true
            trimming = clip
        }
    }

    private var form: some View {
        VStack(spacing: 0) {
            ScrollView {
                VStack(spacing: 12) {
                    BookPickerRow(books: model.books, selection: $model.bookID, onAddGame: onAddGame)
                    let verdicts = model.verdicts
                    ForEach(model.clips) { clip in
                        ClipPlanRow(
                            clip: clip,
                            title: Binding(
                                get: { model.titles[clip.id] ?? clip.title },
                                set: { model.titles[clip.id] = $0 }
                            ),
                            length: model.length(of: clip),
                            trimmed: model.trims[clip.id] != nil,
                            verdict: verdicts[clip.id]
                        ) {
                            trimming = clip
                        }
                    }
                }
                .padding(16)
            }

            Button {
                onSend(model.plans())
            } label: {
                if sending {
                    ProgressView().tint(palette.fillInk)
                } else {
                    Text(L10n.uploadSend(model.sendable.count))
                }
            }
            .buttonStyle(FillButtonStyle())
            .disabled(!model.canSend || sending)
            .padding(16)
        }
    }
}

private struct ClipPlanRow: View {
    let clip: StagedClip
    @Binding var title: String
    let length: Double
    let trimmed: Bool
    let verdict: ClipVerdict?
    let onTrim: () -> Void

    @State private var thumbnail: UIImage?
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 12) {
                ZStack(alignment: .bottomTrailing) {
                    Rectangle().fill(palette.bgSoft)
                    if let thumbnail {
                        Image(uiImage: thumbnail).resizable().aspectRatio(contentMode: .fill)
                    }
                    Text(BookStyle.formatDuration(length))
                        .font(.caption2.monospacedDigit().weight(.semibold))
                        .padding(.horizontal, 4)
                        .background(.black.opacity(0.6), in: RoundedRectangle(cornerRadius: 3))
                        .foregroundStyle(.white)
                        .padding(4)
                }
                .frame(width: 96, height: 54)
                .clipShape(RoundedRectangle(cornerRadius: 4))

                TextField(L10n.renamePlaceholder, text: $title)
                    .textFieldStyle(.plain)
                    .font(.body)

                Button(action: onTrim) {
                    Image(systemName: "timeline.selection")
                        .frame(width: 44, height: 44)
                }
                .accessibilityLabel(L10n.trimTitle)
            }

            switch verdict?.decision {
            case let .mustTrim(maxSeconds):
                InlineMessage(text: L10n.trimToFit(BookStyle.formatDuration(maxSeconds)))
            case .libraryFull:
                InlineMessage(text: L10n.uploadNoRoom)
            default:
                if trimmed {
                    InlineMessage(text: L10n.uploadTrimmedTo(BookStyle.formatDuration(length)), isError: false)
                }
            }
        }
        .padding(12)
        .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
        .task(id: clip.id) {
            thumbnail = await Thumbnails.first(of: UploadJobStore.shared().stagedURL(clip.stagedPath))
        }
    }
}

/// No room for more clips. Deliberately no prices or plan links (App Store Guideline 3.1.1).
struct LibraryFullView: View {
    let onClose: () -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Image(systemName: "books.vertical")
                .font(.largeTitle)
                .foregroundStyle(palette.accent)
            Text(L10n.libraryFullTitle).font(Typography.title)
            Text(L10n.libraryFullBody).foregroundStyle(palette.fgSoft)
            Button(L10n.close, action: onClose).buttonStyle(OutlineButtonStyle())
            Spacer()
        }
        .padding(24)
    }
}

enum Thumbnails {
    /// A small frame from near the start of a video.
    static func first(of url: URL) async -> UIImage? {
        let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 320, height: 320)
        guard let image = try? await generator.image(at: CMTime(seconds: 0.5, preferredTimescale: 600)).image else {
            return nil
        }
        return UIImage(cgImage: image)
    }
}
