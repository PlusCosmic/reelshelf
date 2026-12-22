import ReelshelfCore
import SwiftUI

/// The Reelshelf bookcase: cloth-bound books standing on a plank, with a dashed slot to add a game. Choosing a
/// book pulls it out and turns it face-out; choosing the pulled-out book puts it back.
struct BookcaseView: View {
    let books: [GameCategory]
    let totals: [String: ClipCategoryTotals]
    let selectedID: String?
    let onSelect: (GameCategory) -> Void
    let onPutBack: () -> Void
    let onAddGame: () -> Void

    @Environment(\.palette) private var palette
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(spacing: 0) {
            ScrollViewReader { proxy in
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(alignment: .bottom, spacing: 7) {
                        ForEach(books, id: \.id) { book in
                            let bookTotals = totals[book.id]
                            let clipCount = Int(bookTotals?.clipCount ?? 0)
                            let unviewedCount = Int(bookTotals?.unviewedCount ?? 0)
                            let pulledOut = book.id == selectedID
                            let description = describe(book, clipCount, unviewedCount)
                            Button {
                                if pulledOut { onPutBack() } else { onSelect(book) }
                            } label: {
                                TurningBookView(
                                    book: book,
                                    clipCount: clipCount,
                                    unviewedCount: unviewedCount,
                                    turn: pulledOut ? 1 : 0
                                )
                            }
                            .accessibilityLabel(pulledOut ? L10n.shelfBookPulledOut(description) : description)
                            .accessibilityAddTraits(pulledOut ? .isSelected : [])
                            .buttonStyle(BookButtonStyle())
                            .id(book.id)
                        }

                        AddBookSpine(onTap: onAddGame)
                    }
                    .padding(.horizontal, 12)
                    .padding(.top, 30)
                    .frame(minHeight: 190, alignment: .bottom)
                }
                // Keep the pulled-out book wholly in view, on arrival and whenever another is chosen.
                .onChange(of: selectedID, initial: true) { _, id in
                    guard let id else { return }
                    withAnimation(reduceMotion ? nil : .easeOut(duration: 0.25)) {
                        proxy.scrollTo(id, anchor: .center)
                    }
                }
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

    private func describe(_ book: GameCategory, _ clipCount: Int, _ unviewedCount: Int) -> String {
        var parts = [book.name, clipCount == 0 ? L10n.shelfBookEmpty : L10n.clipCount(clipCount)]
        if unviewedCount > 0 { parts.append(L10n.newCount(unviewedCount)) }
        return parts.joined(separator: ", ")
    }
}

/// One book on the shelf, anywhere between standing spine-out (`turn` 0) and pulled out to show its cover
/// (`turn` 1). The spine and the cover are two faces of the same book, at a right angle: as it turns on the
/// edge they share, the spine narrows to a hinge while the cover swings round into view, and the shelf makes
/// room at the same rate.
private struct TurningBookView: View, @MainActor Animatable {
    let book: GameCategory
    let clipCount: Int
    let unviewedCount: Int
    var turn: Double

    @Environment(\.palette) private var palette

    var animatableData: Double {
        get { turn }
        set { turn = newValue }
    }

    private static let hingeWidth: CGFloat = 6
    /// How far the cover still leans away once the book is out, in degrees.
    private static let restAngle: Double = 12

    var body: some View {
        let turn = min(max(turn, 0), 1)
        let spine = BookStyle.spineSize(id: book.id, clipCount: clipCount)
        let cover = BookCoverFace.size
        // The book grows to cover height as it comes out.
        let height = spine.height + (cover.height - spine.height) * turn
        let coverScale = height / cover.height
        // The spine turns away until only a hinge's width of it is left.
        let spineAngle = acos(Self.hingeWidth / spine.width) * turn
        let spineWidth = spine.width * cos(spineAngle)
        // The cover starts edge-on and stops leaning slightly away.
        let coverAngle = 90 - (90 - Self.restAngle) * turn
        let coverWidth = cover.width * coverScale * cos(coverAngle * .pi / 180) / cos(Self.restAngle * .pi / 180)

        HStack(alignment: .bottom, spacing: 0) {
            BookSpineView(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                .overlay {
                    ZStack(alignment: .trailing) {
                        Color(hex: BookStyle.binding(id: book.id, clothColor: book.clothColor).cloth)
                        Color.black.opacity(0.3).frame(width: 2 * spine.width / Self.hingeWidth)
                    }
                    .opacity(turn)
                }
                .scaleEffect(x: spineWidth / spine.width, y: height / spine.height, anchor: .bottomLeading)
                .frame(width: spineWidth, height: height, alignment: .bottomLeading)

            if turn > 0.001 {
                BookCoverFace(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                    .scaleEffect(coverScale, anchor: .bottomLeading)
                    .rotation3DEffect(
                        .degrees(coverAngle),
                        axis: (x: 0, y: 1, z: 0),
                        anchor: .bottomLeading,
                        perspective: 0.4
                    )
                    .shadow(color: palette.shadow.opacity(0.35 * turn), radius: 6, x: 5, y: 2)
                    .frame(width: coverWidth, height: height, alignment: .bottomLeading)
            }
        }
        .padding(.leading, 5 * turn)
        .contentShape(Rectangle())
    }
}

/// The front cover of a pulled-out book, with its "N new" bookmark.
private struct BookCoverFace: View {
    let book: GameCategory
    let clipCount: Int
    let unviewedCount: Int

    @Environment(\.palette) private var palette

    static let size = CGSize(width: 114, height: 152)

    var body: some View {
        let binding = BookStyle.binding(id: book.id, clothColor: book.clothColor)
        let cloth = Color(hex: binding.cloth)
        let empty = clipCount == 0

        Group {
            ZStack {
                cloth
                if let coverURL = book.coverUrl.flatMap(URL.init(string:)) {
                    AsyncImage(url: coverURL) { phase in
                        if let image = phase.image {
                            image
                                .resizable()
                                .aspectRatio(contentMode: .fill)
                                .saturation(empty ? 0.3 : 1)
                                .brightness(empty ? -0.25 : 0)
                        }
                    }
                } else {
                    Text(book.name)
                        .font(.system(size: 15, weight: .semibold, design: .serif))
                        .foregroundStyle(Color(hex: "#f4f7f4"))
                        .multilineTextAlignment(.center)
                        .padding(10)
                }
                if empty {
                    ZStack(alignment: .bottomLeading) {
                        Color.black.opacity(0.5)
                        Text(L10n.shelfNoClipsYet)
                            .font(.system(size: 14, weight: .semibold, design: .serif))
                            .foregroundStyle(.white)
                            .padding(9)
                    }
                }
            }
            .frame(width: Self.size.width, height: Self.size.height)
            .clipped()
        }
        .clipShape(UnevenRoundedRectangle(topTrailingRadius: 5))
        .background(alignment: .topTrailing) {
            if unviewedCount > 0 {
                // A bookmark tab standing above the cover, as on the site.
                Text(L10n.newCount(unviewedCount))
                    .font(.system(size: 10.5, weight: .bold))
                    .foregroundStyle(palette.fillInk)
                    .padding(.horizontal, 7)
                    .padding(.top, 5)
                    .padding(.bottom, 16)
                    .background(palette.fill, in: UnevenRoundedRectangle(topLeadingRadius: 2, topTrailingRadius: 2))
                    .fixedSize()
                    .offset(x: -12, y: -17)
            }
        }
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
            // The title is laid out sideways and then turned, so its own box is wider than the spine and would
            // take taps meant for the books either side.
            .allowsHitTesting(false)
        }
        .frame(width: size.width, height: size.height)
        .clipShape(Self.shape)
        .contentShape(Self.shape)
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
