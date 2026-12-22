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
                            Group {
                                if book.id == selectedID {
                                    Button(action: onPutBack) {
                                        FaceOutBookView(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                                    }
                                    .accessibilityLabel(L10n.shelfBookPulledOut(describe(book, clipCount, unviewedCount)))
                                    .accessibilityAddTraits(.isSelected)
                                    .transition(
                                        .asymmetric(
                                            insertion: .scale(scale: 0.8, anchor: .bottomLeading).combined(with: .opacity),
                                            removal: .opacity
                                        )
                                    )
                                } else {
                                    Button {
                                        onSelect(book)
                                    } label: {
                                        BookSpineView(book: book, clipCount: clipCount, unviewedCount: unviewedCount)
                                    }
                                    .accessibilityLabel(describe(book, clipCount, unviewedCount))
                                }
                            }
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

/// The pulled-out book, turned face-out on the shelf to show its cover.
private struct FaceOutBookView: View {
    let book: GameCategory
    let clipCount: Int
    let unviewedCount: Int

    @Environment(\.palette) private var palette

    private static let hingeWidth: CGFloat = 6
    private static let coverSize = CGSize(width: 114, height: 152)

    var body: some View {
        let binding = BookStyle.binding(id: book.id, clothColor: book.clothColor)
        let cloth = Color(hex: binding.cloth)
        let empty = clipCount == 0

        HStack(spacing: 0) {
            ZStack(alignment: .trailing) {
                cloth
                Color.black.opacity(0.3).frame(width: 2)
            }
            .frame(width: Self.hingeWidth)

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
            .frame(width: Self.coverSize.width, height: Self.coverSize.height)
            .clipped()
        }
        .frame(height: Self.coverSize.height)
        .clipShape(UnevenRoundedRectangle(topLeadingRadius: 5, topTrailingRadius: 5))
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
        .rotation3DEffect(.degrees(12), axis: (x: 0, y: 1, z: 0), anchor: .leading, perspective: 0.4)
        .shadow(color: palette.shadow.opacity(0.35), radius: 6, x: 5, y: 2)
        .padding(.leading, 5)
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
