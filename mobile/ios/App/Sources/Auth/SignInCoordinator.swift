import AuthenticationServices
import ReelshelfAPI
import ReelshelfCore
import UIKit

/// What Sign in with Apple gave the app, ready for `POST /api/app/sessions/apple` or `/api/app/links/apple`.
struct AppleSignInResult {
    var identityToken: String
    var authorizationCode: String
    var fullName: String?
    var nonce: String
}

enum SignInError: Error, Equatable {
    case cancelled
    case failure(AppAuthFailure)
}

/// Runs the two ways into an account: a browser sign-in with PKCE (`ASWebAuthenticationSession`, ending on the https
/// callback `/auth/app/callback`) and native Sign in with Apple.
@MainActor
final class SignInCoordinator: NSObject {
    static let shared = SignInCoordinator()

    private var browserSession: ASWebAuthenticationSession?
    private var browserContinuation: CheckedContinuation<URL, any Error>?
    private var appleContinuation: CheckedContinuation<ASAuthorizationAppleIDCredential, any Error>?
    private var appleController: ASAuthorizationController?

    /// Signs in with a browser provider and redeems the code; the new app session.
    func browserSignIn(_ provider: SignInProvider, client: Client) async throws(SignInError) -> AppSessionResponse {
        let (code, pkce) = try await browserCode(provider, intent: .login)
        let output: Operations.CreateAppSession.Output
        do {
            output = try await client.createAppSession(body: .json(.init(
                code: code, codeVerifier: pkce.verifier, deviceName: UIDevice.current.name
            )))
        } catch {
            throw .failure(.other(nil))
        }
        switch output {
        case let .ok(ok):
            guard let session = try? ok.body.json else { throw .failure(.other(nil)) }
            return session
        case let .badRequest(bad):
            throw .failure(AppAuthFailure(code: try? bad.body.json.error))
        case let .forbidden(forbidden):
            throw .failure(AppAuthFailure(code: try? forbidden.body.json.error))
        case .undocumented:
            throw .failure(.other(nil))
        }
    }

    /// Native Sign in with Apple; the new app session.
    func appleSignIn(client: Client) async throws(SignInError) -> AppSessionResponse {
        let apple = try await appleCredential()
        let output: Operations.CreateAppleAppSession.Output
        do {
            output = try await client.createAppleAppSession(body: .json(.init(
                identityToken: apple.identityToken,
                authorizationCode: apple.authorizationCode,
                nonce: apple.nonce,
                fullName: apple.fullName,
                deviceName: UIDevice.current.name
            )))
        } catch {
            throw .failure(.other(nil))
        }
        switch output {
        case let .ok(ok):
            guard let session = try? ok.body.json else { throw .failure(.other(nil)) }
            return session
        case let .badRequest(bad):
            throw .failure(AppAuthFailure(code: try? bad.body.json.error))
        case let .forbidden(forbidden):
            throw .failure(AppAuthFailure(code: try? forbidden.body.json.error))
        case .notFound, .undocumented:
            throw .failure(.other(nil))
        }
    }

    /// Starts a browser sign-in and waits for the callback's one-time code.
    func browserCode(_ provider: SignInProvider, intent: AppAuthIntent) async throws(SignInError) -> (String, PKCE) {
        let request = AppSignInRequest(provider: provider, intent: intent)
        let callbackURL: URL
        do {
            callbackURL = try await openBrowser(request.url(site: AppInfo.siteURL))
        } catch let error as ASWebAuthenticationSessionError where error.code == .canceledLogin {
            throw .cancelled
        } catch {
            throw .failure(.other(nil))
        }

        switch AppSignInCallback(url: callbackURL) {
        case let .code(code):
            return (code, request.pkce)
        case let .error(error):
            throw .failure(AppAuthFailure(code: error))
        case nil:
            throw .failure(.other(nil))
        }
    }

    /// Sign in with Apple's sheet: the nonce's SHA-256 goes to Apple, the nonce itself to the API.
    func appleCredential() async throws(SignInError) -> AppleSignInResult {
        let nonce = AppleNonce.generate()
        let request = ASAuthorizationAppleIDProvider().createRequest()
        request.requestedScopes = [.fullName, .email]
        request.nonce = nonce.hashed

        let credential: ASAuthorizationAppleIDCredential
        do {
            credential = try await withCheckedThrowingContinuation { continuation in
                appleContinuation = continuation
                let controller = ASAuthorizationController(authorizationRequests: [request])
                controller.delegate = self
                controller.presentationContextProvider = self
                appleController = controller
                controller.performRequests()
            }
        } catch let error as ASAuthorizationError where error.code == .canceled {
            throw .cancelled
        } catch {
            throw .failure(.invalidAppleToken)
        }

        guard let token = credential.identityToken.flatMap({ String(data: $0, encoding: .utf8) }),
              let code = credential.authorizationCode.flatMap({ String(data: $0, encoding: .utf8) })
        else {
            throw .failure(.invalidAppleToken)
        }

        let name = credential.fullName.map { PersonNameComponentsFormatter().string(from: $0) }
        return AppleSignInResult(
            identityToken: token,
            authorizationCode: code,
            fullName: name?.isEmpty == false ? name : nil,
            nonce: nonce.raw
        )
    }

    /// The callback arrived as a universal link instead (iOS before 17.4, which can't end a session on https).
    func handleUniversalLink(_ url: URL) -> Bool {
        guard AppSignInCallback(url: url) != nil, let continuation = browserContinuation else { return false }
        browserContinuation = nil
        browserSession?.cancel()
        browserSession = nil
        continuation.resume(returning: url)
        return true
    }

    private func openBrowser(_ url: URL) async throws -> URL {
        try await withCheckedThrowingContinuation { continuation in
            browserContinuation = continuation
            let completion: ASWebAuthenticationSession.CompletionHandler = { [weak self] callbackURL, error in
                Task { @MainActor in
                    guard let self, let pending = self.browserContinuation else { return }
                    self.browserContinuation = nil
                    self.browserSession = nil
                    if let callbackURL {
                        pending.resume(returning: callbackURL)
                    } else {
                        pending.resume(throwing: error ?? ASWebAuthenticationSessionError(.canceledLogin))
                    }
                }
            }

            let session: ASWebAuthenticationSession
            if #available(iOS 17.4, *) {
                session = ASWebAuthenticationSession(
                    url: url,
                    callback: .https(host: AppSignInRequest.callbackHost, path: AppSignInRequest.callbackPath),
                    completionHandler: completion
                )
            } else {
                session = ASWebAuthenticationSession(url: url, callbackURLScheme: nil, completionHandler: completion)
            }
            session.presentationContextProvider = self
            session.prefersEphemeralWebBrowserSession = false
            browserSession = session
            if !session.start() {
                browserContinuation = nil
                browserSession = nil
                continuation.resume(throwing: ASWebAuthenticationSessionError(.presentationContextInvalid))
            }
        }
    }

    fileprivate static func keyWindow() -> UIWindow {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        if let window = scenes.flatMap(\.windows).first(where: \.isKeyWindow) {
            return window
        }
        if let scene = scenes.first {
            return UIWindow(windowScene: scene)
        }
        preconditionFailure("No window scene to present sign-in from")
    }
}

extension SignInCoordinator: ASWebAuthenticationPresentationContextProviding {
    nonisolated func presentationAnchor(for session: ASWebAuthenticationSession) -> ASPresentationAnchor {
        MainActor.assumeIsolated { SignInCoordinator.keyWindow() }
    }
}

extension SignInCoordinator: ASAuthorizationControllerPresentationContextProviding {
    nonisolated func presentationAnchor(for controller: ASAuthorizationController) -> ASPresentationAnchor {
        MainActor.assumeIsolated { SignInCoordinator.keyWindow() }
    }
}

extension SignInCoordinator: ASAuthorizationControllerDelegate {
    nonisolated func authorizationController(
        controller: ASAuthorizationController,
        didCompleteWithAuthorization authorization: ASAuthorization
    ) {
        let credential = authorization.credential as? ASAuthorizationAppleIDCredential
        let box = UncheckedCredential(credential: credential)
        MainActor.assumeIsolated {
            let continuation = appleContinuation
            appleContinuation = nil
            appleController = nil
            if let credential = box.credential {
                continuation?.resume(returning: credential)
            } else {
                continuation?.resume(throwing: ASAuthorizationError(.failed))
            }
        }
    }

    nonisolated func authorizationController(controller: ASAuthorizationController, didCompleteWithError error: any Error) {
        MainActor.assumeIsolated {
            let continuation = appleContinuation
            appleContinuation = nil
            appleController = nil
            continuation?.resume(throwing: error)
        }
    }
}

private struct UncheckedCredential: @unchecked Sendable {
    let credential: ASAuthorizationAppleIDCredential?
}
