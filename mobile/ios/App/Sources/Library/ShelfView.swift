import ReelshelfCore
import SwiftUI

/// The books on the shelf, with their covers and cloth.
struct ShelfView: View {
    @Environment(AppModel.self) private var model
    @Environment(UploadCenter.self) private var uploads
    @Environment(\.palette) private var palette
    @State private var addingGame = false
    @State private var loading = false
    @State private var loadFailed = false

    private let columns = [GridItem(.adaptive(minimum: 100, maximum: 140), spacing: 16, alignment: .top)]

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                if !uploads.active.isEmpty {
                    NavigationLink {
                        UploadsView()
                    } label: {
                        UploadsBanner(count: uploads.active.count)
                    }
                    .buttonStyle(.plain)
                }

                if loadFailed && model.books.isEmpty {
                    InlineMessage(text: L10n.shelfLoadFailed)
                } else if model.books.isEmpty && !loading {
                    EmptyShelf { addingGame = true }
                } else {
                    LazyVGrid(columns: columns, spacing: 20) {
                        ForEach(model.books, id: \.id) { book in
                            NavigationLink(value: book.id) {
                                VStack(alignment: .leading, spacing: 6) {
                                    BookCover(game: book, width: 104)
                                    Text(book.name)
                                        .font(.footnote.weight(.medium))
                                        .lineLimit(2)
                                        .foregroundStyle(palette.fg)
                                }
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }

                Text(L10n.shelfIGDB)
                    .font(.caption)
                    .foregroundStyle(palette.fgSoft)
                    .frame(maxWidth: .infinity)
                    .padding(.top, 12)
            }
            .padding(16)
            .padding(.bottom, floatingButtonClearance)
        }
        .background(palette.bg)
        .navigationTitle(L10n.shelfTitle)
        .navigationDestination(for: String.self) { id in
            if let book = model.books.first(where: { $0.id == id }) {
                BookView(book: book)
            }
        }
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                Button(L10n.addGame, systemImage: "plus.rectangle.on.rectangle") { addingGame = true }
            }
        }
        .refreshable { await refresh() }
        .task { if model.books.isEmpty { await refresh() } }
        .sheet(isPresented: $addingGame) {
            AddGameView(client: model.client) { model.added(book: $0) }
        }
        .addClipsButton(bookID: nil)
    }

    private func refresh() async {
        loading = true
        defer { loading = false }
        let before = model.books
        await model.refreshShelf()
        loadFailed = model.books.isEmpty && before.isEmpty
        await model.refreshPlan()
    }
}

private struct EmptyShelf: View {
    let onAddGame: () -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.shelfEmptyTitle).font(Typography.title)
            Text(L10n.shelfEmptyBody).foregroundStyle(palette.fgSoft)
            Button(L10n.addGame, action: onAddGame)
                .buttonStyle(FillButtonStyle())
                .padding(.top, 8)
        }
        .padding(.vertical, 24)
    }
}

struct UploadsBanner: View {
    let count: Int
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            ProgressView()
            Text(L10n.uploadsBanner(count))
                .font(.subheadline.weight(.medium))
            Spacer()
            Image(systemName: "chevron.right").font(.caption).foregroundStyle(palette.fgSoft)
        }
        .padding(14)
        .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
    }
}
