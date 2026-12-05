import ReelshelfCore
import SwiftUI

/// Small caps label over a title, as the site's eyebrows.
struct Eyebrow: View {
    let text: String
    @Environment(\.palette) private var palette

    var body: some View {
        Text(text.uppercased())
            .font(Typography.eyebrow)
            .tracking(1.2)
            .foregroundStyle(palette.accent)
    }
}

/// The primary filled button.
struct FillButtonStyle: ButtonStyle {
    @Environment(\.palette) private var palette
    @Environment(\.isEnabled) private var isEnabled
    var destructive = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.body.weight(.semibold))
            .frame(maxWidth: .infinity, minHeight: 44)
            .foregroundStyle(destructive ? Color.white : palette.fillInk)
            .background(destructive ? palette.danger : palette.fill, in: RoundedRectangle(cornerRadius: 8))
            .opacity(isEnabled ? (configuration.isPressed ? 0.85 : 1) : 0.5)
    }
}

/// A quiet outlined button.
struct OutlineButtonStyle: ButtonStyle {
    @Environment(\.palette) private var palette

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.body.weight(.medium))
            .frame(maxWidth: .infinity, minHeight: 44)
            .foregroundStyle(palette.fg)
            .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
            .opacity(configuration.isPressed ? 0.8 : 1)
    }
}

/// A calm inline message: an error or a note.
struct InlineMessage: View {
    let text: String
    var isError = true
    @Environment(\.palette) private var palette

    var body: some View {
        Label(text, systemImage: isError ? "exclamationmark.circle" : "info.circle")
            .font(.footnote)
            .foregroundStyle(isError ? palette.danger : palette.fgSoft)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// A brief note at the bottom of the screen, with an optional action (Undo).
struct Toast: Equatable, Identifiable {
    let id = UUID()
    var message: String
    var actionTitle: String?
    var action: (@MainActor () -> Void)?

    static func == (lhs: Toast, rhs: Toast) -> Bool { lhs.id == rhs.id }
}

struct ToastView: View {
    let toast: Toast
    let dismiss: () -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            Text(toast.message)
                .font(.subheadline)
                .foregroundStyle(palette.tipInk)
                .frame(maxWidth: .infinity, alignment: .leading)
            if let title = toast.actionTitle, let action = toast.action {
                Button(title) {
                    action()
                    dismiss()
                }
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(palette.tipInk)
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(palette.tipBg, in: RoundedRectangle(cornerRadius: 10))
        .shadow(color: palette.shadow.opacity(0.25), radius: 10, y: 4)
        .padding(.horizontal, 16)
        .accessibilityElement(children: .combine)
    }
}

extension View {
    /// Shows a toast over the bottom of the view for a few seconds.
    func toast(_ toast: Binding<Toast?>) -> some View {
        overlay(alignment: .bottom) {
            if let current = toast.wrappedValue {
                ToastView(toast: current) { toast.wrappedValue = nil }
                    .padding(.bottom, 96)
                    .transition(.move(edge: .bottom).combined(with: .opacity))
                    .task(id: current.id) {
                        try? await Task.sleep(for: .seconds(5))
                        if toast.wrappedValue?.id == current.id {
                            toast.wrappedValue = nil
                        }
                    }
            }
        }
        .animation(.snappy, value: toast.wrappedValue)
    }
}

/// A book's cover: the IGDB cover when there is one, on the book's cloth.
struct BookCover: View {
    let game: GameCategory
    var width: CGFloat = 96

    var body: some View {
        let binding = BookStyle.binding(id: game.id, clothColor: game.clothColor)
        ZStack {
            Color(hex: binding.cloth)
            if let cover = game.coverUrl.flatMap(URL.init(string:)) {
                AsyncImage(url: cover) { phase in
                    if let image = phase.image {
                        image.resizable().aspectRatio(contentMode: .fill)
                    } else {
                        spine(binding)
                    }
                }
            } else {
                spine(binding)
            }
        }
        .frame(width: width, height: width * 4 / 3)
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .shadow(color: .black.opacity(0.18), radius: 3, y: 2)
        .accessibilityHidden(true)
    }

    private func spine(_ binding: BookBinding) -> some View {
        let title = BookStyle.spineTitle(game.name)
        return VStack(spacing: 2) {
            if let series = title.series {
                Text(series).font(.caption2)
            }
            Text(title.title).font(.system(.footnote, design: .serif).weight(.semibold))
        }
        .multilineTextAlignment(.center)
        .foregroundStyle(Color(hex: binding.ink))
        .padding(8)
    }
}

/// The book an upload goes to, picked from a menu, with a way to add a game.
struct BookPickerRow: View {
    let books: [GameCategory]
    @Binding var selection: String?
    var onAddGame: () -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        Menu {
            ForEach(books, id: \.id) { book in
                Button {
                    selection = book.id
                } label: {
                    if selection == book.id {
                        Label(book.name, systemImage: "checkmark")
                    } else {
                        Text(book.name)
                    }
                }
            }
            Divider()
            Button(L10n.addGame, systemImage: "plus", action: onAddGame)
        } label: {
            HStack {
                Text(L10n.uploadBook).foregroundStyle(palette.fgSoft)
                Spacer()
                Text(books.first { $0.id == selection }?.name ?? L10n.uploadPickBook)
                    .foregroundStyle(palette.fg)
                    .lineLimit(1)
                Image(systemName: "chevron.up.chevron.down")
                    .font(.caption)
                    .foregroundStyle(palette.fgSoft)
            }
            .padding(.horizontal, 14)
            .frame(minHeight: 44)
            .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
        }
    }
}
