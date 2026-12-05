import ReelshelfCore
import SwiftUI

/// The horizontal Reelshelf bookcase: cloth-bound books standing on a plank, with a dashed slot to add a game.
struct BookcaseView<Destination: Hashable>: View {
    let books: [GameCategory]
    let totals: [String: ClipCategoryTotals]
    let destination: (GameCategory) -> Destination
    let onAddGame: () -> Void

    @Environment(\.palette) private var palette

    var body: some View {
        VStack(spacing: 0) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(alignment: .bottom, spacing: 7) {
                    ForEach(Array(books.enumerated()), id: \.element.id) { index, book in
                        let bookTotals = totals[book.id]
                        let clipCount = Int(bookTotals?.clipCount ?? 0)
                        let unviewedCount = Int(bookTotals?.unviewedCount ?? 0)
                        NavigationLink(value: destination(book)) {
                            if index == 0 {
                                FeaturedBookView(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                            } else {
                                BookSpineView(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                            }
                        }
                        .buttonStyle(BookButtonStyle())
                        .accessibilityLabel(bookAccessibilityLabel(book.name, clipCount: clipCount))
                    }

                    AddBookSpine(onTap: onAddGame)
                }
                .padding(.horizontal, 12)
                .padding(.top, 14)
                .frame(minHeight: 158, alignment: .bottom)
            }

            VStack(spacing: 0) {
                palette.plankTop.frame(height: 5)
                palette.plankFront.frame(height: 6)
            }
        }
        .background(palette.caseBack)
        .clipShape(RoundedRectangle(cornerRadius: 10))
        .overlay(
            RoundedRectangle(cornerRadius: 10)
                .stroke(palette.caseUpright, lineWidth: 1)
        )
    }

    private func bookAccessibilityLabel(_ name: String, clipCount: Int) -> String {
        clipCount == 0 ? "\(name), \(L10n.shelfBookEmpty)" : "\(name), \(L10n.clipCount(clipCount))"
    }
}

/// The leading book on the shelf, turned face-out in its cloth binding.
private struct FeaturedBookView: View {
    let book: GameCategory
    let clipCount: Int
    let unviewedCount: Int

    @Environment(\.palette) private var palette

    private static let shape = UnevenRoundedRectangle(
        topLeadingRadius: 5,
        bottomLeadingRadius: 1,
        bottomTrailingRadius: 1,
        topTrailingRadius: 5
    )

    var body: some View {
        let binding = BookStyle.binding(id: book.id, clothColor: book.clothColor)
        let empty = clipCount == 0
        let cloth = empty ? palette.emptyCloth : Color(hex: binding.cloth)
        let ink = empty ? palette.fgSoft : Color(hex: binding.ink)

        ZStack(alignment: .leading) {
            ZStack {
                cloth
                if !empty, let coverURL = book.coverUrl.flatMap(URL.init(string:)) {
                    AsyncImage(url: coverURL) { phase in
                        if let image = phase.image {
                            image
                                .resizable()
                                .aspectRatio(contentMode: .fill)
                                .saturation(0)
                                .contrast(binding.light ? 0.85 : 1.25)
                                .blendMode(.luminosity)
                                .opacity(binding.light ? 0.14 : 0.26)
                        }
                    }
                    .allowsHitTesting(false)
                }
            }
            .compositingGroup()

            // Subtle book spine edge shadow & highlight.
            if !empty {
                HStack(spacing: 0) {
                    Color.white.opacity(0.08).frame(width: 2)
                    Spacer()
                    Color.black.opacity(0.18).frame(width: 4)
                }
                .allowsHitTesting(false)
            }

            VStack(alignment: .leading, spacing: 0) {
                RoundedRectangle(cornerRadius: 1)
                    .fill(ink.opacity(empty ? 0.3 : 0.35))
                    .frame(height: 2)

                Spacer(minLength: 8)

                VStack(alignment: .leading, spacing: 3) {
                    Text(book.name)
                        .font(.system(size: 13.5, weight: .semibold, design: .serif))
                        .lineLimit(3)
                        .multilineTextAlignment(.leading)
                        .shadow(color: empty ? .clear : cloth.opacity(0.85), radius: 3)

                    HStack(spacing: 4) {
                        Text(empty ? L10n.shelfBookEmpty : L10n.clipCount(clipCount))
                            .font(.system(size: 10.5, weight: .semibold))
                            .opacity(0.88)
                        if unviewedCount > 0 {
                            UnviewedDot(lightCloth: binding.light)
                        }
                    }
                }
                .foregroundStyle(ink)
            }
            .padding(.horizontal, 8)
            .padding(.top, 9)
            .padding(.bottom, 8)
        }
        .frame(width: 96, height: 142)
        .clipShape(Self.shape)
        .overlay {
            if empty {
                Self.shape.stroke(palette.fgSoft.opacity(0.45), lineWidth: 1.5)
            }
        }
        .shadow(color: empty ? .clear : .black.opacity(0.2), radius: 3, y: 2)
    }
}

/// A cloth-bound book standing spine-out on the shelf.
private struct BookSpineView: View {
    let book: GameCategory
    let clipCount: Int
    let unviewedCount: Int

    @Environment(\.palette) private var palette

    private static let shape = UnevenRoundedRectangle(
        topLeadingRadius: 5,
        bottomLeadingRadius: 1,
        bottomTrailingRadius: 1,
        topTrailingRadius: 5
    )

    var body: some View {
        let binding = BookStyle.binding(id: book.id, clothColor: book.clothColor)
        let size = BookStyle.spineSize(id: book.id, clipCount: clipCount)
        let empty = clipCount == 0
        let cloth = empty ? palette.emptyCloth : Color(hex: binding.cloth)
        let ink = empty ? palette.fgSoft : Color(hex: binding.ink)
        let splitTitle = BookStyle.spineTitle(book.name)
        let innerWidth = max(22, size.width - 10)
        let titleSpan = max(52, size.height - 48)

        ZStack {
            ZStack {
                cloth
                if !empty, let coverURL = book.coverUrl.flatMap(URL.init(string:)) {
                    AsyncImage(url: coverURL) { phase in
                        if let image = phase.image {
                            image
                                .resizable()
                                .aspectRatio(contentMode: .fill)
                                .saturation(0)
                                .contrast(binding.light ? 0.85 : 1.25)
                                .blendMode(.luminosity)
                                .opacity(binding.light ? 0.14 : 0.26)
                        }
                    }
                    .allowsHitTesting(false)
                }
            }
            .compositingGroup()

            if !empty {
                HStack(spacing: 0) {
                    Color.white.opacity(0.08).frame(width: 1.5)
                    Spacer()
                    Color.black.opacity(0.18).frame(width: 4)
                }
                .allowsHitTesting(false)
            }

            VStack(spacing: 0) {
                RoundedRectangle(cornerRadius: 1)
                    .fill(ink.opacity(empty ? 0.3 : 0.35))
                    .frame(width: size.width * 0.64, height: 2)

                Spacer(minLength: 4)

                VStack(spacing: 1) {
                    if let series = splitTitle.series {
                        Text(series)
                            .font(.system(size: 8.5, weight: .semibold))
                            .opacity(0.82)
                            .lineLimit(1)
                    }
                    Text(splitTitle.title)
                        .font(.system(size: 11.5, weight: .semibold, design: .serif))
                        .lineLimit(1)
                }
                .foregroundStyle(ink)
                .shadow(color: empty ? .clear : cloth.opacity(0.85), radius: 2)
                .frame(width: titleSpan, height: innerWidth)
                .rotationEffect(.degrees(-90))
                .frame(width: innerWidth, height: titleSpan)

                Spacer(minLength: 4)

                HStack(spacing: 3) {
                    Text(empty ? L10n.shelfBookEmpty : clipCount.formatted())
                        .font(.system(size: empty ? 9.5 : 11, weight: .semibold, design: empty ? .default : .serif))
                        .monospacedDigit()
                        .lineLimit(1)
                    if unviewedCount > 0 {
                        UnviewedDot(lightCloth: binding.light)
                    }
                }
                .foregroundStyle(ink.opacity(0.9))
            }
            .padding(.top, 8)
            .padding(.bottom, 7)
        }
        .frame(width: size.width, height: size.height)
        .clipShape(Self.shape)
        .overlay {
            if empty {
                Self.shape.stroke(palette.fgSoft.opacity(0.45), lineWidth: 1.5)
            }
        }
        .shadow(color: empty ? .clear : .black.opacity(0.18), radius: 3, y: 2)
    }
}

/// The dashed outline book at the end of the shelf for adding a new game.
private struct AddBookSpine: View {
    let onTap: () -> Void
    @Environment(\.palette) private var palette

    private static let shape = UnevenRoundedRectangle(
        topLeadingRadius: 5,
        bottomLeadingRadius: 1,
        bottomTrailingRadius: 1,
        topTrailingRadius: 5
    )

    var body: some View {
        Button(action: onTap) {
            Image(systemName: "plus")
                .font(.system(size: 17, weight: .medium))
                .foregroundStyle(palette.fgSoft)
                .frame(width: 44, height: 104)
                .background(Color.clear)
                .overlay(
                    Self.shape.stroke(
                        palette.fgSoft.opacity(0.45),
                        style: StrokeStyle(lineWidth: 1.5, dash: [5, 4])
                    )
                )
        }
        .buttonStyle(BookButtonStyle())
        .accessibilityLabel(L10n.addGame)
    }
}

/// Small stitched dot indicating unwatched clips on a book.
private struct UnviewedDot: View {
    let lightCloth: Bool

    var body: some View {
        let color: Color = lightCloth ? Color(hex: "#1f6b45") : Color(hex: "#97cca8")
        Circle()
            .fill(color)
            .frame(width: 5, height: 5)
            .accessibilityHidden(true)
    }
}

private struct BookButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .offset(y: configuration.isPressed ? -5 : 0)
            .animation(.easeOut(duration: 0.14), value: configuration.isPressed)
    }
}
