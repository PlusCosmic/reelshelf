import ReelshelfCore
import SafariServices
import SwiftUI

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette

    var body: some View {
        Group {
            switch model.phase {
            case .launching:
                palette.bg.ignoresSafeArea()
            case .signedOut:
                SignInView()
            case .onboarding:
                OnboardingView()
            case .signedIn:
                MainTabView()
            case let .updateRequired(minimum):
                UpdateRequiredView(minimumVersion: minimum)
            }
        }
        .onContinueUserActivity(NSUserActivityTypeBrowsingWeb) { activity in
            if let url = activity.webpageURL {
                _ = SignInCoordinator.shared.handleUniversalLink(url)
            }
        }
        .onOpenURL { url in
            _ = SignInCoordinator.shared.handleUniversalLink(url)
        }
    }
}

/// The API refused this version (426): nothing works until the app is updated.
struct UpdateRequiredView: View {
    let minimumVersion: String?
    @Environment(\.palette) private var palette
    @Environment(\.openURL) private var openURL

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Spacer()
            Image(systemName: "arrow.down.app")
                .font(.system(size: 44))
                .foregroundStyle(palette.accent)
            Text(L10n.updateTitle).font(Typography.display)
            Text(L10n.updateBody).foregroundStyle(palette.fgSoft)
            Button(L10n.updateButton) { openURL(AppInfo.appStoreURL) }
                .buttonStyle(FillButtonStyle())
                .padding(.top, 8)
            Spacer()
        }
        .padding(24)
        .background(palette.bg.ignoresSafeArea())
    }
}

/// A web page (terms, privacy) in Safari's in-app view.
struct SafariView: UIViewControllerRepresentable {
    let url: URL

    func makeUIViewController(context: Context) -> SFSafariViewController {
        SFSafariViewController(url: url)
    }

    func updateUIViewController(_ controller: SFSafariViewController, context: Context) {}
}
