import ReelshelfCore
import SwiftUI

/// The first-sign-in steps: a username for accounts without one, then an email address.
struct OnboardingView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var username = ""
    @State private var email = ""
    @State private var saving = false
    @State private var error: String?

    private var needsUsername: Bool { model.user?.needsUsername == true }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                Spacer(minLength: 96)
                Eyebrow(text: needsUsername ? L10n.onboardingUsernameEyebrow : L10n.onboardingEmailEyebrow)
                    .padding(.bottom, 8)
                Text(needsUsername ? L10n.onboardingUsernameTitle : L10n.onboardingEmailTitle)
                    .font(Typography.display)
                    .padding(.bottom, 32)

                if needsUsername {
                    FieldLabel(L10n.usernameLabel)
                    TextField(L10n.usernameLabel, text: $username)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .textContentType(.username)
                        .fieldStyle()
                    Text(L10n.usernameHint)
                        .font(.footnote)
                        .foregroundStyle(palette.fgSoft)
                        .padding(.top, 6)
                } else {
                    FieldLabel(L10n.emailLabel)
                    TextField(L10n.emailPlaceholder, text: $email)
                        .keyboardType(.emailAddress)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .textContentType(.emailAddress)
                        .fieldStyle()
                }

                if let error {
                    InlineMessage(text: error).padding(.top, 12)
                }

                Button {
                    Task { await save() }
                } label: {
                    if saving {
                        ProgressView().tint(palette.fillInk)
                    } else {
                        Text(needsUsername ? L10n.onboardingUsernameSubmit : L10n.onboardingEmailSubmit)
                    }
                }
                .buttonStyle(FillButtonStyle())
                .disabled(saving || (needsUsername ? username : email).trimmingCharacters(in: .whitespaces).isEmpty)
                .padding(.top, 24)
            }
            .padding(.horizontal, 24)
        }
        .background(palette.bg.ignoresSafeArea())
        .onAppear {
            username = model.user?.username ?? ""
            email = model.user?.email ?? model.user?.suggestedEmail ?? ""
        }
    }

    private func save() async {
        saving = true
        error = nil
        defer { saving = false }
        do {
            if needsUsername {
                _ = try await model.client.setMyUsername(body: .json(.init(username: username.trimmingCharacters(in: .whitespaces)))).noContent
            } else {
                _ = try await model.client.setMyEmail(body: .json(.init(email: email.trimmingCharacters(in: .whitespaces)))).noContent
            }
            await model.loadUser()
        } catch {
            self.error = needsUsername ? L10n.usernameSaveFailed : L10n.emailSaveFailed
        }
    }
}

struct FieldLabel: View {
    let text: String
    @Environment(\.palette) private var palette

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .font(.subheadline.weight(.medium))
            .foregroundStyle(palette.fgSoft)
            .padding(.bottom, 6)
    }
}

private struct FieldStyle: ViewModifier {
    @Environment(\.palette) private var palette

    func body(content: Content) -> some View {
        content
            .padding(.horizontal, 14)
            .frame(minHeight: 44)
            .background(palette.surface, in: RoundedRectangle(cornerRadius: 8))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(palette.line))
    }
}

extension View {
    func fieldStyle() -> some View {
        modifier(FieldStyle())
    }
}
