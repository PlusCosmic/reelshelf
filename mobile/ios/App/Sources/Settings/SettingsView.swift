import ReelshelfAPI
import ReelshelfCore
import SwiftUI

struct SettingsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var confirmingSignOut = false
    @State private var legalPage: URL?

    var body: some View {
        @Bindable var model = model
        Form {
            Section(L10n.settingsAccount) {
                NavigationLink(L10n.usernameLabel) { UsernameSettings() }
                    .badgeText(model.user?.username)
                NavigationLink(L10n.settingsEmail) { EmailSettings() }
                    .badgeText(model.user?.email)
            }
            .listRowBackground(palette.surface)

            Section(L10n.settingsAppearance) {
                Picker(L10n.settingsTheme, selection: $model.appearance) {
                    Text(L10n.settingsThemeSystem).tag(ReelshelfAppearance.system)
                    Text(L10n.settingsThemeLight).tag(ReelshelfAppearance.light)
                    Text(L10n.settingsThemeDark).tag(ReelshelfAppearance.dark)
                }
                NavigationLink(L10n.settingsColourScheme) { ColorSchemeSettings() }
                    .badgeText(L10n.schemeName(model.colorScheme))
            }
            .listRowBackground(palette.surface)

            if let plan = model.plan {
                Section(L10n.settingsPlan) {
                    PlanUsageView(plan: plan)
                }
                .listRowBackground(palette.surface)
            }

            Section {
                NavigationLink(L10n.settingsLinkedAccounts) { LinkedAccountsView() }
                NavigationLink(L10n.settingsDevices) { DevicesView() }
            }
            .listRowBackground(palette.surface)

            Section {
                Button(L10n.settingsTerms) { legalPage = AppInfo.termsURL }
                Button(L10n.settingsPrivacy) { legalPage = AppInfo.privacyURL }
            }
            .listRowBackground(palette.surface)

            Section {
                Button(L10n.settingsSignOut) { confirmingSignOut = true }
                NavigationLink { DeleteAccountView() } label: {
                    Text(L10n.deleteAccountOpen).foregroundStyle(palette.danger)
                }
            } footer: {
                Text(L10n.settingsVersion(AppInfo.version))
            }
            .listRowBackground(palette.surface)
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.settingsTitle)
        .confirmationDialog(L10n.settingsSignOutConfirm, isPresented: $confirmingSignOut, titleVisibility: .visible) {
            Button(L10n.settingsSignOut, role: .destructive) { Task { await model.signOut() } }
        }
        .sheet(item: $legalPage) { url in SafariView(url: url).ignoresSafeArea() }
        .refreshable {
            await model.loadUser()
        }
    }
}

private extension View {
    func badgeText(_ text: String?) -> some View {
        badge(Text(text ?? ""))
    }
}

/// Minutes used against the plan, read-only. No prices or plan changes here (App Store Guideline 3.1.1).
struct PlanUsageView: View {
    let plan: AccountPlan
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(L10n.planName(plan.tier)).font(.headline)
            meter(used: Int(plan.usedSeconds), limit: plan.limitSeconds.map(Int.init), label: L10n.planUsage)
            if let windowLimit = plan.newSecondsLimit {
                meter(used: Int(plan.newSecondsLast30Days), limit: Int(windowLimit), label: L10n.planWindowUsage)
            }
        }
        .padding(.vertical, 4)
    }

    private func meter(used: Int, limit: Int?, label: (String, String?) -> String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            if let limit, limit > 0 {
                ProgressView(value: min(1, Double(used) / Double(limit)))
                    .tint(Double(used) / Double(limit) > 0.9 ? palette.warning : palette.accent)
                Text(label(minutes(used), minutes(limit)))
            } else {
                Text(label(minutes(used), nil))
            }
        }
        .font(.footnote)
        .foregroundStyle(palette.fgSoft)
    }

    private func minutes(_ seconds: Int) -> String {
        (seconds / 60).formatted()
    }
}

struct UsernameSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var username = ""
    @State private var message: (text: String, error: Bool)?
    @State private var saving = false

    var body: some View {
        Form {
            Section {
                TextField(L10n.usernameLabel, text: $username)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .disabled(model.user?.canSetUsername == false)
            } footer: {
                Text(L10n.usernameHint)
            }
            .listRowBackground(palette.surface)
            if let message {
                InlineMessage(text: message.text, isError: message.error).listRowBackground(Color.clear)
            }
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.usernameLabel)
        .toolbar {
            Button(L10n.save) { Task { await save() } }
                .disabled(saving || username.isEmpty || username == model.user?.username || model.user?.canSetUsername == false)
        }
        .onAppear { username = model.user?.username ?? "" }
    }

    private func save() async {
        saving = true
        defer { saving = false }
        do {
            _ = try await model.client.setMyUsername(body: .json(.init(username: username))).noContent
            message = (L10n.saved, false)
            await model.loadUser()
        } catch {
            message = (L10n.usernameSaveFailed, true)
        }
    }
}

/// The account email. Deliberately nothing under the field.
struct EmailSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var email = ""
    @State private var message: (text: String, error: Bool)?
    @State private var saving = false

    var body: some View {
        Form {
            Section {
                TextField(L10n.emailPlaceholder, text: $email)
                    .keyboardType(.emailAddress)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .textContentType(.emailAddress)
            }
            .listRowBackground(palette.surface)
            if let message {
                InlineMessage(text: message.text, isError: message.error).listRowBackground(Color.clear)
            }
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.settingsEmail)
        .toolbar {
            Button(L10n.save) { Task { await save() } }
                .disabled(saving || email.isEmpty || email == model.user?.email)
        }
        .onAppear { email = model.user?.email ?? "" }
    }

    private func save() async {
        saving = true
        defer { saving = false }
        do {
            _ = try await model.client.setMyEmail(body: .json(.init(email: email.trimmingCharacters(in: .whitespaces)))).noContent
            message = (L10n.saved, false)
            await model.loadUser()
        } catch {
            message = (L10n.emailSaveFailed, true)
        }
    }
}

/// The five colour schemes, synced to the account.
struct ColorSchemeSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @Environment(\.colorScheme) private var systemScheme
    @State private var failed = false

    var body: some View {
        List {
            ForEach(ReelshelfColorScheme.allCases) { scheme in
                Button {
                    Task { failed = !(await model.setColorScheme(scheme)) }
                } label: {
                    HStack(spacing: 14) {
                        SchemeSwatch(palette: Palette.of(scheme, dark: systemScheme == .dark))
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L10n.schemeName(scheme)).foregroundStyle(palette.fg)
                            Text(L10n.schemeDescription(scheme)).font(.footnote).foregroundStyle(palette.fgSoft)
                        }
                        Spacer()
                        if model.colorScheme == scheme {
                            Image(systemName: "checkmark").foregroundStyle(palette.accent)
                        }
                    }
                }
                .listRowBackground(palette.surface)
                .accessibilityAddTraits(model.colorScheme == scheme ? .isSelected : [])
            }
            if failed {
                InlineMessage(text: L10n.schemeSaveFailed).listRowBackground(Color.clear)
            }
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.settingsColourScheme)
    }
}

private struct SchemeSwatch: View {
    let palette: Palette

    var body: some View {
        HStack(spacing: 0) {
            palette.bg
            palette.fill
            palette.accent
        }
        .frame(width: 42, height: 28)
        .clipShape(RoundedRectangle(cornerRadius: 4))
        .overlay(RoundedRectangle(cornerRadius: 4).stroke(palette.line))
        .accessibilityHidden(true)
    }
}
