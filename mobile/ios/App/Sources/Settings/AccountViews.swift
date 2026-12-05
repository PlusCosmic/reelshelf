import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// The sign-ins linked to the account: link another (natively for Apple, in a browser for the rest) or unlink one.
struct LinkedAccountsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var identities: [LinkedIdentity] = []
    @State private var message: (text: String, error: Bool)?
    @State private var busy: SignInProvider?

    private var unlinked: [SignInProvider] {
        let linked = Set(identities.compactMap { SignInProvider(apiName: $0.provider) })
        return SignInProvider.allCases.filter { !linked.contains($0) }
    }

    var body: some View {
        List {
            Section {
                ForEach(identities, id: \.provider) { identity in
                    HStack(spacing: 12) {
                        if let provider = SignInProvider(apiName: identity.provider) {
                            ProviderMark(provider: provider).frame(width: 24)
                        }
                        VStack(alignment: .leading, spacing: 2) {
                            Text(SignInProvider(apiName: identity.provider)?.displayName ?? identity.provider)
                            Text(identity.displayName ?? identity.username)
                                .font(.footnote)
                                .foregroundStyle(palette.fgSoft)
                        }
                        Spacer()
                        if identity.isPrimary {
                            Text(L10n.linkedPrimary).font(.caption).foregroundStyle(palette.fgSoft)
                        }
                    }
                    .swipeActions {
                        if identities.count > 1 {
                            Button(L10n.linkedUnlink, role: .destructive) { Task { await unlink(identity) } }
                        }
                    }
                }
            } footer: {
                if identities.count == 1 {
                    Text(L10n.linkedCantUnlink)
                }
            }
            .listRowBackground(palette.surface)

            if !unlinked.isEmpty {
                Section {
                    ForEach(unlinked) { provider in
                        Button {
                            Task { await link(provider) }
                        } label: {
                            HStack(spacing: 12) {
                                ProviderMark(provider: provider).frame(width: 24).foregroundStyle(palette.fg)
                                Text(L10n.linkedLink(provider.displayName)).foregroundStyle(palette.fg)
                                Spacer()
                                if busy == provider { ProgressView() }
                            }
                        }
                        .disabled(busy != nil)
                    }
                }
                .listRowBackground(palette.surface)
            }

            if let message {
                InlineMessage(text: message.text, isError: message.error).listRowBackground(Color.clear)
            }
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.settingsLinkedAccounts)
        .task { await load() }
        .refreshable { await load() }
    }

    private func load() async {
        do {
            identities = try await model.client.getMyLinkedIdentities().ok.body.json
        } catch {
            message = (L10n.linkedLoadFailed, true)
        }
    }

    private func link(_ provider: SignInProvider) async {
        busy = provider
        message = nil
        defer { busy = nil }
        do {
            let outcome: Operations.LinkAppIdentity.Output.Ok?
            if provider.isNative {
                let apple = try await SignInCoordinator.shared.appleCredential()
                let output = try await model.client.linkAppleFromApp(body: .json(.init(
                    identityToken: apple.identityToken,
                    authorizationCode: apple.authorizationCode,
                    nonce: apple.nonce,
                    fullName: apple.fullName
                )))
                switch output {
                case .ok: outcome = nil
                case let .conflict(conflict): throw SignInError.failure(AppAuthFailure(code: try? conflict.body.json.error))
                case let .badRequest(bad): throw SignInError.failure(AppAuthFailure(code: try? bad.body.json.error))
                case .notFound, .undocumented: throw SignInError.failure(.other(nil))
                }
            } else {
                let (code, pkce) = try await SignInCoordinator.shared.browserCode(provider, intent: .link)
                let output = try await model.client.linkAppIdentity(body: .json(.init(code: code, codeVerifier: pkce.verifier)))
                switch output {
                case let .ok(ok): outcome = ok
                case let .conflict(conflict): throw SignInError.failure(AppAuthFailure(code: try? conflict.body.json.error))
                case let .badRequest(bad): throw SignInError.failure(AppAuthFailure(code: try? bad.body.json.error))
                case .undocumented: throw SignInError.failure(.other(nil))
                }
            }
            _ = outcome
            message = (L10n.linkedDone(provider.displayName), false)
            await load()
        } catch SignInError.cancelled {
            return
        } catch let SignInError.failure(failure) {
            message = (L10n.linkFailure(failure), true)
        } catch {
            message = (L10n.linkFailure(.other(nil)), true)
        }
    }

    private func unlink(_ identity: LinkedIdentity) async {
        do {
            _ = try await model.client.unlinkMyIdentity(path: .init(provider: identity.provider)).noContent
            await load()
        } catch {
            message = (L10n.linkedUnlinkFailed, true)
        }
    }
}

/// Phones and computers signed in to the account; this iPhone is marked.
struct DevicesView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var devices: [DeviceSummary] = []
    @State private var error: String?

    var body: some View {
        List {
            Section {
                ForEach(devices, id: \.id) { device in
                    HStack(spacing: 12) {
                        Image(systemName: icon(for: device)).frame(width: 24).foregroundStyle(palette.fgSoft)
                        VStack(alignment: .leading, spacing: 2) {
                            HStack(spacing: 6) {
                                Text(device.name)
                                if device.isCurrent {
                                    Text(L10n.devicesThisPhone)
                                        .font(.caption.weight(.semibold))
                                        .padding(.horizontal, 6)
                                        .padding(.vertical, 2)
                                        .foregroundStyle(palette.fillInk)
                                        .background(palette.fill, in: Capsule())
                                }
                            }
                            Text(L10n.devicesLastUsed(device.lastUsedAt.formatted(date: .abbreviated, time: .omitted)))
                                .font(.footnote)
                                .foregroundStyle(palette.fgSoft)
                        }
                    }
                    .swipeActions {
                        Button(L10n.devicesRemove, role: .destructive) { Task { await remove(device) } }
                    }
                }
            }
            .listRowBackground(palette.surface)
            if let error {
                InlineMessage(text: error).listRowBackground(Color.clear)
            }
        }
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .navigationTitle(L10n.settingsDevices)
        .task { await load() }
        .refreshable { await load() }
    }

    private func icon(for device: DeviceSummary) -> String {
        switch device.client {
        case "ios": "iphone"
        case "android": "smartphone"
        default: "desktopcomputer"
        }
    }

    private func load() async {
        do {
            devices = try await model.client.getMyDevices().ok.body.json
            error = nil
        } catch {
            self.error = L10n.devicesLoadFailed
        }
    }

    private func remove(_ device: DeviceSummary) async {
        do {
            _ = try await model.client.removeMyDevice(path: .init(deviceId: device.id)).noContent
            if device.isCurrent {
                model.sessionEnded()
            } else {
                await load()
            }
        } catch {
            self.error = L10n.devicesRemoveFailed
        }
    }
}

/// Deleting the account from the app (App Store Guideline 5.1.1(v)), confirmed by typing the API's phrase.
struct DeleteAccountView: View {
    static let phrase = "delete my account"

    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var confirmation = ""
    @State private var deleting = false
    @State private var failed = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Text(L10n.deleteAccountTitle).font(Typography.display)
                Text(L10n.deleteAccountIntro)
                VStack(alignment: .leading, spacing: 8) {
                    ForEach([L10n.deleteAccountClips, L10n.deleteAccountCollections, L10n.deleteAccountPlan, L10n.deleteAccountSignIns], id: \.self) { line in
                        Label(line, systemImage: "minus").labelStyle(BulletLabelStyle())
                    }
                }
                .foregroundStyle(palette.fgSoft)

                FieldLabel(L10n.deleteAccountConfirm(Self.phrase)).padding(.top, 8)
                TextField(Self.phrase, text: $confirmation)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .fieldStyle()

                if failed {
                    InlineMessage(text: L10n.deleteAccountFailed)
                }

                Button {
                    Task { await delete() }
                } label: {
                    if deleting { ProgressView().tint(.white) } else { Text(L10n.deleteAccountSubmit) }
                }
                .buttonStyle(FillButtonStyle(destructive: true))
                .disabled(deleting || confirmation.trimmingCharacters(in: .whitespaces).lowercased() != Self.phrase)
            }
            .padding(24)
        }
        .background(palette.bg)
        .navigationBarTitleDisplayMode(.inline)
    }

    private func delete() async {
        deleting = true
        failed = false
        defer { deleting = false }
        do {
            _ = try await model.client.deleteMyAccount(body: .json(.init(confirmation: confirmation))).noContent
            model.sessionEnded()
        } catch {
            failed = true
        }
    }
}

private struct BulletLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Circle().frame(width: 4, height: 4).alignmentGuide(.firstTextBaseline) { $0[.bottom] + 4 }
            configuration.title
        }
    }
}
