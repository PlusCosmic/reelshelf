import ReelshelfCore
import SwiftUI

/// "Open your shelf.": every provider for a first visit; the last-used one first for a returning visitor.
struct SignInView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var busy: SignInProvider?
    @State private var error: String?
    @State private var legalPage: URL?

    var body: some View {
        ScrollView {
            SignInPanel(
                layout: SignInLayout(lastUsed: model.preferences.lastProvider),
                busy: busy,
                error: error,
                onSignIn: signIn
            )
        }
        .background(palette.bg.ignoresSafeArea())
        .environment(\.openURL, OpenURLAction { url in
            legalPage = url
            return .handled
        })
        .sheet(item: $legalPage) { url in
            SafariView(url: url).ignoresSafeArea()
        }
    }

    private func signIn(_ provider: SignInProvider) {
        busy = provider
        error = nil
        Task {
            defer { busy = nil }
            do throws(SignInError) {
                let session = provider.isNative
                    ? try await SignInCoordinator.shared.appleSignIn(client: model.client)
                    : try await SignInCoordinator.shared.browserSignIn(provider, client: model.client)
                try? await model.signedIn(token: session.token, provider: provider)
            } catch {
                if case let .failure(failure) = error {
                    self.error = L10n.signInFailure(failure)
                }
            }
        }
    }
}

/// The sign-in screen's content: eyebrow, title, the providers in the layout's order, and the legal line.
struct SignInPanel: View {
    let layout: SignInLayout
    let busy: SignInProvider?
    let error: String?
    let onSignIn: (SignInProvider) -> Void
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Spacer(minLength: 96)
            Eyebrow(text: layout.isReturning ? L10n.signInReturningEyebrow : L10n.signInEyebrow)
                .padding(.bottom, 8)
            Text(L10n.signInTitle)
                .font(Typography.display)
                .padding(.bottom, 32)

            switch layout {
            case let .firstVisit(providers):
                VStack(spacing: 8) {
                    ForEach(providers) { provider in
                        ProviderButton(provider: provider, busy: busy == provider) { onSignIn(provider) }
                    }
                }
            case let .returning(lastUsed, others):
                VStack(spacing: 8) {
                    ProviderButton(provider: lastUsed, busy: busy == lastUsed, lastUsed: true) { onSignIn(lastUsed) }
                    OrDivider(text: L10n.signInOtherProviders)
                        .padding(.vertical, 8)
                    HStack(spacing: 8) {
                        ForEach(others) { provider in
                            ProviderButton(provider: provider, busy: busy == provider, iconOnly: true) { onSignIn(provider) }
                        }
                    }
                }
            }

            if let error {
                InlineMessage(text: error).padding(.top, 16)
            }

            Text(legalText)
                .font(.footnote)
                .foregroundStyle(palette.fgSoft)
                .tint(palette.accent)
                .padding(.top, 32)
        }
        .padding(.horizontal, 24)
        .disabled(busy != nil)
    }

    private var legalText: AttributedString {
        (try? AttributedString(markdown: L10n.signInLegal)) ?? AttributedString(L10n.signInLegal)
    }
}

private extension SignInLayout {
    var isReturning: Bool {
        if case .returning = self { true } else { false }
    }
}

extension URL: @retroactive Identifiable {
    public var id: String { absoluteString }
}

/// A provider's 44pt button in its brand colours: full width with its name, or icon-only in the returning row.
struct ProviderButton: View {
    let provider: SignInProvider
    var busy = false
    var lastUsed = false
    var iconOnly = false
    let action: () -> Void

    @Environment(\.colorScheme) private var systemScheme
    @Environment(\.palette) private var palette

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                if busy {
                    ProgressView().tint(foreground)
                } else {
                    ProviderMark(provider: provider)
                        .foregroundStyle(foreground)
                }
                if !iconOnly {
                    Text(L10n.signInContinueWith(provider.displayName))
                        .font(.body.weight(.semibold))
                        .foregroundStyle(foreground)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                    Spacer(minLength: 8)
                    if lastUsed {
                        Text(L10n.signInLastUsed)
                            .font(.caption.weight(.semibold))
                            .padding(.horizontal, 8)
                            .padding(.vertical, 3)
                            .foregroundStyle(foreground)
                            .background(foreground.opacity(0.18), in: Capsule())
                            .fixedSize()
                    }
                }
            }
            .padding(.horizontal, iconOnly ? 0 : 16)
            .frame(maxWidth: .infinity, minHeight: 44)
            .background(background, in: RoundedRectangle(cornerRadius: 8))
            .overlay {
                if provider == .google {
                    RoundedRectangle(cornerRadius: 8).stroke(palette.line)
                }
            }
        }
        .buttonStyle(.plain)
        .accessibilityLabel(L10n.signInContinueWith(provider.displayName))
    }

    private var dark: Bool { systemScheme == .dark }

    private var background: Color {
        switch provider {
        case .discord: Color(hex: "#5865F2")
        case .twitch: Color(hex: "#9146FF")
        case .google: dark ? palette.surface : .white
        case .apple: dark ? .white : .black
        }
    }

    private var foreground: Color {
        switch provider {
        case .discord, .twitch: .white
        case .google: dark ? palette.fg : Color(hex: "#1f1f1f")
        case .apple: dark ? .black : .white
        }
    }
}

struct ProviderMark: View {
    let provider: SignInProvider

    var body: some View {
        switch provider {
        case .apple:
            Image(systemName: "apple.logo").font(.system(size: 18, weight: .medium))
        case .google:
            Image("ProviderGoogle").resizable().frame(width: 18, height: 18)
        case .discord:
            Image("ProviderDiscord").renderingMode(.template).resizable().frame(width: 20, height: 20)
        case .twitch:
            Image("ProviderTwitch").renderingMode(.template).resizable().frame(width: 20, height: 20)
        }
    }
}

struct OrDivider: View {
    let text: String
    @Environment(\.palette) private var palette

    var body: some View {
        HStack(spacing: 12) {
            Rectangle().fill(palette.line).frame(height: 1)
            Text(text).font(.footnote).foregroundStyle(palette.fgSoft).fixedSize()
            Rectangle().fill(palette.line).frame(height: 1)
        }
    }
}
