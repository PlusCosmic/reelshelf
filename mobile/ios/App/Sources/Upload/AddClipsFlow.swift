import PhotosUI
import ReelshelfCore
import SwiftUI

extension View {
    /// The floating + button: pick videos from Photos, then choose their book, titles and trims. In a book, that
    /// book is picked; on the shelf, the last book used.
    /// `lift` raises it clear of a bar along the bottom; `hidden` puts it away while something else has the floor.
    func addClipsButton(bookID: String?, lift: CGFloat = 0, hidden: Bool = false) -> some View {
        modifier(AddClipsFlow(bookID: bookID, lift: lift, hidden: hidden))
    }
}

private struct AddClipsFlow: ViewModifier {
    let bookID: String?
    let lift: CGFloat
    let hidden: Bool

    @Environment(AppModel.self) private var model
    @Environment(UploadCenter.self) private var uploads
    @Environment(\.palette) private var palette
    @State private var picking = false
    @State private var staging = false
    @State private var sheet: UploadSheetModel?
    @State private var sending = false
    @State private var addingGame = false
    @State private var toast: Toast?

    func body(content: Content) -> some View {
        content
            .overlay(alignment: .bottomTrailing) {
                Button {
                    picking = true
                } label: {
                    Group {
                        if staging {
                            ProgressView().tint(palette.fillInk)
                        } else {
                            Image(systemName: "plus").font(.system(size: 22, weight: .semibold))
                        }
                    }
                    .foregroundStyle(palette.fillInk)
                    .frame(width: 52, height: 52)
                    .background(palette.fill, in: Circle())
                    .shadow(color: palette.shadow.opacity(0.3), radius: 8, y: 4)
                }
                .buttonStyle(.plain)
                .disabled(staging)
                .padding(.trailing, 20)
                .padding(.bottom, 16 + lift)
                .opacity(hidden ? 0 : 1)
                .allowsHitTesting(!hidden)
                .accessibilityHidden(hidden)
                .accessibilityLabel(L10n.addClips)
                .animation(.easeOut(duration: 0.18), value: lift)
                .animation(.easeOut(duration: 0.18), value: hidden)
            }
            .sheet(isPresented: $picking) {
                PhotoPicker { providers in
                    picking = false
                    Task { await stage(providers) }
                }
                .ignoresSafeArea()
            }
            .sheet(item: $sheet) { sheetModel in
                UploadSheet(
                    model: sheetModel,
                    sending: sending,
                    onAddGame: { addingGame = true },
                    onCancel: { discard(sheetModel) },
                    onSend: { plans in Task { await send(plans) } }
                )
                .interactiveDismissDisabled(sending)
                .sheet(isPresented: $addingGame) {
                    AddGameView(client: model.client) { book in
                        model.added(book: book)
                        sheetModel.books = model.books
                        sheetModel.bookID = book.id
                    }
                }
                .reelshelfTheme(model.colorScheme, appearance: model.appearance)
            }
            .toast($toast)
    }

    private func stage(_ providers: [NSItemProvider]) async {
        guard !providers.isEmpty else { return }
        staging = true
        defer { staging = false }
        var clips: [StagedClip] = []
        for provider in providers {
            if let clip = try? await ClipStager.stage(provider, store: uploads.store) {
                clips.append(clip)
            }
        }
        guard !clips.isEmpty else {
            toast = Toast(message: L10n.uploadStageFailed)
            return
        }

        await model.refreshPlan()
        let books = RecentBooks.ordered(model.books, recent: model.preferences.recentBookIDs) { $0.id }
        let book = RecentBooks.defaultBook(current: bookID, recent: model.preferences.recentBookIDs, shelf: books.map(\.id))
        sheet = UploadSheetModel(clips: clips, books: books, bookID: book, budget: model.plan.map(PlanBudget.init(plan:)))
    }

    private func send(_ plans: [ClipPlan]) async {
        guard let first = plans.first else { return }
        sending = true
        model.preferences.notePicked(bookID: first.bookID.uuidString.lowercased())
        let leftOver = sheet?.clips.filter { clip in !plans.contains { $0.clip.id == clip.id } } ?? []
        await uploads.enqueue(plans)
        for clip in leftOver {
            try? FileManager.default.removeItem(at: uploads.store.stagedURL(clip.stagedPath))
        }
        sending = false
        sheet = nil
        toast = Toast(message: L10n.uploadQueued(plans.count))
    }

    private func discard(_ sheetModel: UploadSheetModel) {
        for clip in sheetModel.clips {
            try? FileManager.default.removeItem(at: uploads.store.stagedURL(clip.stagedPath))
        }
        sheet = nil
    }
}

extension UploadSheetModel: Identifiable {
    nonisolated var id: ObjectIdentifier { ObjectIdentifier(self) }
}

/// Photos' picker for videos, several at once, handed over as item providers without re-encoding.
struct PhotoPicker: UIViewControllerRepresentable {
    let onPicked: ([NSItemProvider]) -> Void

    func makeUIViewController(context: Context) -> PHPickerViewController {
        var configuration = PHPickerConfiguration(photoLibrary: .shared())
        configuration.filter = .videos
        configuration.selectionLimit = 0
        configuration.preferredAssetRepresentationMode = .current
        let picker = PHPickerViewController(configuration: configuration)
        picker.delegate = context.coordinator
        return picker
    }

    func updateUIViewController(_ controller: PHPickerViewController, context: Context) {}

    func makeCoordinator() -> Coordinator {
        Coordinator(onPicked: onPicked)
    }

    final class Coordinator: NSObject, PHPickerViewControllerDelegate {
        let onPicked: ([NSItemProvider]) -> Void

        init(onPicked: @escaping ([NSItemProvider]) -> Void) {
            self.onPicked = onPicked
        }

        func picker(_ picker: PHPickerViewController, didFinishPicking results: [PHPickerResult]) {
            onPicked(results.map(\.itemProvider))
        }
    }
}
