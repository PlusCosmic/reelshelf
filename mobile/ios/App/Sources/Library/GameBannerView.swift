import ReelshelfCore
import SwiftUI

/// The header for a pulled-out game: its key art behind a scrim, or its cloth laid flat, with the cover beside the
/// title.
struct GameBannerView: View {
    let book: GameCategory
    let totals: ClipCategoryTotals?
    let onPutBack: () -> Void

    @Environment(\.palette) private var palette

    var body: some View {
        let binding = BookStyle.binding(id: book.id, clothColor: book.clothColor)
        let cloth = Color(hex: binding.cloth)
        let art = book.keyArtUrl.flatMap(URL.init(string:))
        let cover = book.coverUrl.flatMap(URL.init(string:))
        let ink = art == nil ? Color(hex: binding.ink) : .white
        let clipCount = Int(totals?.clipCount ?? 0)
        let unviewedCount = Int(totals?.unviewedCount ?? 0)

        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .bottom, spacing: 12) {
                if let cover {
                    AsyncImage(url: cover) { image in
                        image.resizable().aspectRatio(contentMode: .fill)
                    } placeholder: {
                        cloth
                    }
                    .saturation(clipCount == 0 ? 0.3 : 1)
                    .frame(width: 60, height: 80)
                    .clipShape(RoundedRectangle(cornerRadius: 4))
                    .shadow(color: .black.opacity(0.3), radius: 5, y: 2)
                    .accessibilityHidden(true)
                }

                VStack(alignment: .leading, spacing: 4) {
                    Text((book.isCustom ? L10n.bannerCategory : L10n.bannerGame).uppercased())
                        .font(Typography.eyebrow)
                        .tracking(1.2)
                        .opacity(0.8)
                    Text(book.name)
                        .font(Typography.title)
                        .lineLimit(3)
                        .accessibilityAddTraits(.isHeader)
                    Text(stats(clipCount: clipCount, unviewedCount: unviewedCount))
                        .font(.footnote.weight(.medium))
                        .opacity(0.88)
                }
            }

            Button(action: onPutBack) {
                Text(L10n.bannerPutBack)
                    .font(.subheadline.weight(.semibold))
                    .padding(.horizontal, 14)
                    .frame(minHeight: 36)
                    .overlay(RoundedRectangle(cornerRadius: 8).stroke(ink.opacity(0.5)))
            }
            .buttonStyle(.plain)
        }
        .foregroundStyle(ink)
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(14)
        .background {
            ZStack {
                cloth
                if let art {
                    AsyncImage(url: art) { phase in
                        if let image = phase.image {
                            image.resizable().aspectRatio(contentMode: .fill)
                        }
                    }
                    Color.black.opacity(0.64)
                } else if let cover, clipCount > 0 {
                    AsyncImage(url: cover) { phase in
                        if let image = phase.image {
                            image
                                .resizable()
                                .aspectRatio(contentMode: .fill)
                                .saturation(0)
                                .blendMode(.luminosity)
                                .opacity(binding.light ? 0.12 : 0.2)
                        }
                    }
                }
            }
            .compositingGroup()
            .allowsHitTesting(false)
        }
        .clipShape(RoundedRectangle(cornerRadius: 10))
    }

    private func stats(clipCount: Int, unviewedCount: Int) -> String {
        guard clipCount > 0 else { return L10n.bookEmpty }
        var parts = [L10n.clipCount(clipCount), BookStyle.formatShelfDuration(totals?.durationSeconds ?? 0)]
        if unviewedCount > 0 { parts.append(L10n.newCount(unviewedCount)) }
        return parts.joined(separator: " · ")
    }
}
