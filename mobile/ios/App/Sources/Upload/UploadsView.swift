import ReelshelfCore
import SwiftUI

/// Clips on their way to the shelf, and how the last ones went.
struct UploadsView: View {
    @Environment(UploadCenter.self) private var uploads
    @Environment(\.palette) private var palette

    var body: some View {
        List {
            ForEach(uploads.jobs.reversed()) { job in
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(job.title).font(.subheadline.weight(.medium)).lineLimit(1)
                        Text(L10n.uploadStatus(job))
                            .font(.caption)
                            .foregroundStyle(job.stage.outcome.map { $0 == .uploaded ? palette.accent : palette.danger } ?? palette.fgSoft)
                        if job.stage == .uploading {
                            ProgressView(value: job.progress)
                        }
                    }
                    Spacer()
                }
                .listRowBackground(palette.surface)
                .swipeActions {
                    Button(L10n.uploadRemove, role: .destructive) { Task { await uploads.remove(job) } }
                    if [.failed, .needsBook].contains(job.stage.outcome) {
                        Button(L10n.tryAgain) { Task { await uploads.retry(job) } }.tint(palette.accent)
                    }
                }
            }
        }
        .listStyle(.insetGrouped)
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.uploadsTitle)
        .onAppear { uploads.reload() }
    }
}
