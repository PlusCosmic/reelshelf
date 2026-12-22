import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// The bar that takes over from the bookcase once it has scrolled away: which game the list shows, a way to
/// choose another, search, and a way back up to the shelf.
struct ShelfBarView: View {
    let books: [GameCategory]
    let totals: [String: ClipCategoryTotals]
    let libraryTotals: ClipLibraryTotals?
    let selected: GameCategory?
    @Binding var query: String
    /// The bar is showing its search box in place of the game's name.
    @Binding var searching: Bool
    let onChoose: (GameCategory?) -> Void
    let onBackToShelf: () -> Void

    @Environment(\.palette) private var palette
    @State private var choosing = false
    @FocusState private var searchFocused: Bool

    private var newCount: Int {
        Int(selected.map { totals[$0.id]?.unviewedCount ?? 0 } ?? libraryTotals?.unviewedCount ?? 0)
    }

    var body: some View {
        HStack(spacing: 8) {
            if searching {
                ClipSearchField(text: $query, gameName: selected?.name, focused: $searchFocused)
                barButton("xmark", label: L10n.shelfBarCloseSearch) {
                    query = ""
                    searching = false
                }
            } else {
                trigger
                barButton("magnifyingglass", label: L10n.shelfBarSearch) {
                    searching = true
                    searchFocused = true
                }
                barButton("arrow.up", label: L10n.shelfBarBackToShelf, action: onBackToShelf)
            }
        }
        .padding(.horizontal, 10)
        .frame(height: 56)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(palette.line, lineWidth: 1))
        .shadow(color: palette.shadow.opacity(0.18), radius: 10, y: 4)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L10n.shelfBarLabel)
        .sheet(isPresented: $choosing) {
            GameChooser(
                books: books,
                totals: totals,
                libraryTotals: libraryTotals,
                selectedID: selected?.id
            ) { book in
                choosing = false
                onChoose(book)
            }
        }
    }

    private var trigger: some View {
        let name = selected?.name ?? L10n.shelfBarAllGames
        return Button {
            choosing = true
        } label: {
            HStack(spacing: 8) {
                BookMark(book: selected, totals: selected.flatMap { totals[$0.id] })
                Text(name)
                    .font(.system(.headline, design: .serif))
                    .foregroundStyle(palette.fg)
                    .lineLimit(1)
                if newCount > 0 {
                    NewCountLabel(count: newCount)
                        .layoutPriority(1)
                }
                Image(systemName: "chevron.down")
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(palette.fgSoft)
                Spacer(minLength: 0)
            }
            .frame(maxHeight: .infinity)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(
            newCount > 0 ? L10n.shelfBarTriggerNew(name, L10n.newCount(newCount)) : L10n.shelfBarTrigger(name)
        )
    }

    private func barButton(_ symbol: String, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 17, weight: .medium))
                .foregroundStyle(palette.fg)
                .frame(width: 40, height: 40)
                .background(palette.surface, in: RoundedRectangle(cornerRadius: 11))
                .overlay(RoundedRectangle(cornerRadius: 11).stroke(palette.line, lineWidth: 1))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }
}

/// A search box for the clip list: the one under the bookcase and the one in the shelf bar are the same search.
struct ClipSearchField: View {
    @Binding var text: String
    let gameName: String?
    var focused: FocusState<Bool>.Binding?
    var boxed = false

    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 16, weight: .medium))
                .foregroundStyle(palette.fgSoft)
                .accessibilityHidden(true)
            field
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .submitLabel(.search)
                .foregroundStyle(palette.fg)
            if boxed, !text.isEmpty {
                Button {
                    text = ""
                } label: {
                    Image(systemName: "xmark.circle.fill")
                        .font(.system(size: 16))
                        .foregroundStyle(palette.fgSoft)
                        .frame(width: 32, height: 32)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(L10n.shelfBarClearSearch)
            }
        }
        .padding(.leading, boxed ? 12 : 4)
        .padding(.trailing, boxed ? 4 : 0)
        .frame(height: boxed ? 44 : nil)
        .frame(maxWidth: .infinity)
        .background {
            if boxed {
                RoundedRectangle(cornerRadius: 11).fill(palette.surface)
                RoundedRectangle(cornerRadius: 11).stroke(palette.line, lineWidth: 1)
            }
        }
    }

    @ViewBuilder private var field: some View {
        let prompt = gameName.map(L10n.shelfBarSearchGame) ?? L10n.shelfBarSearchAll
        let base = TextField(L10n.shelfBarSearch, text: $text, prompt: Text(prompt))
        if let focused {
            base.focused(focused)
        } else {
            base
        }
    }
}

/// The sheet for choosing which game's clips to show, without going back up to the shelf.
private struct GameChooser: View {
    let books: [GameCategory]
    let totals: [String: ClipCategoryTotals]
    let libraryTotals: ClipLibraryTotals?
    let selectedID: String?
    let onChoose: (GameCategory?) -> Void

    @Environment(\.palette) private var palette

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                Text(L10n.shelfBarChooseGame)
                    .font(Typography.title)
                    .foregroundStyle(palette.fg)
                    .padding(.horizontal, 20)
                    .padding(.top, 22)
                    .padding(.bottom, 10)

                option(
                    book: nil,
                    name: L10n.shelfBarAllGames,
                    clipCount: Int(libraryTotals?.clipCount ?? 0),
                    newCount: Int(libraryTotals?.unviewedCount ?? 0),
                    current: selectedID == nil
                )
                ForEach(books, id: \.id) { book in
                    option(
                        book: book,
                        name: book.name,
                        clipCount: Int(totals[book.id]?.clipCount ?? 0),
                        newCount: Int(totals[book.id]?.unviewedCount ?? 0),
                        current: book.id == selectedID
                    )
                }
            }
        }
        .background(palette.bg)
        .presentationDetents([.medium, .large])
        .presentationDragIndicator(.visible)
    }

    private func option(book: GameCategory?, name: String, clipCount: Int, newCount: Int, current: Bool) -> some View {
        Button {
            onChoose(book)
        } label: {
            HStack(spacing: 12) {
                BookMark(book: book, totals: book.flatMap { totals[$0.id] })
                VStack(alignment: .leading, spacing: 2) {
                    Text(name)
                        .font(.body.weight(.semibold))
                        .foregroundStyle(clipCount == 0 ? palette.fgSoft : palette.fg)
                        .lineLimit(1)
                    Text(clipCount == 0 ? L10n.shelfNoClipsYet : L10n.clipCount(clipCount))
                        .font(.footnote)
                        .foregroundStyle(palette.fgSoft)
                }
                Spacer(minLength: 8)
                if newCount > 0 {
                    NewCountLabel(count: newCount)
                }
                Image(systemName: "checkmark")
                    .font(.body.weight(.semibold))
                    .foregroundStyle(palette.accent)
                    .opacity(current ? 1 : 0)
                    .accessibilityHidden(true)
            }
            .padding(.horizontal, 20)
            .frame(minHeight: 58)
            .background(current ? palette.accent.opacity(0.1) : .clear)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(current ? .isSelected : [])
        .overlay(alignment: .top) { palette.line.frame(height: 1) }
    }
}

/// A small cover standing in for a game, or three books on a plank for every game.
private struct BookMark: View {
    let book: GameCategory?
    let totals: ClipCategoryTotals?

    @Environment(\.palette) private var palette

    var body: some View {
        Group {
            if let book {
                let empty = (totals?.clipCount ?? 0) == 0
                ZStack {
                    empty ? palette.emptyCloth : Color(hex: BookStyle.binding(id: book.id, clothColor: book.clothColor).cloth)
                    if let coverURL = book.coverUrl.flatMap(URL.init(string:)) {
                        AsyncImage(url: coverURL) { phase in
                            if let image = phase.image {
                                image
                                    .resizable()
                                    .aspectRatio(contentMode: .fill)
                                    .saturation(empty ? 0.2 : 1)
                                    .opacity(empty ? 0.5 : 1)
                            }
                        }
                    }
                }
                .frame(width: 26, height: 35)
                .clipShape(RoundedRectangle(cornerRadius: 3))
            } else {
                VStack(spacing: 0) {
                    HStack(alignment: .bottom, spacing: 2) {
                        RoundedRectangle(cornerRadius: 1).fill(palette.fill).frame(width: 7, height: 26)
                        RoundedRectangle(cornerRadius: 1).fill(palette.accent).frame(width: 6, height: 30)
                        RoundedRectangle(cornerRadius: 1).fill(palette.fill).frame(width: 6, height: 23)
                    }
                    RoundedRectangle(cornerRadius: 1).fill(palette.fg).frame(width: 26, height: 2.5)
                }
                .frame(width: 26, height: 35, alignment: .bottom)
            }
        }
        .accessibilityHidden(true)
    }
}

/// "N new" beside a stitched dot, for clips not yet watched.
private struct NewCountLabel: View {
    let count: Int
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 4) {
            Circle().fill(palette.fill).frame(width: 6, height: 6)
            Text(L10n.newCount(count))
                .font(.footnote.weight(.semibold))
                .foregroundStyle(palette.fill)
                .lineLimit(1)
                .fixedSize()
        }
    }
}
