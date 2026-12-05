import ReelshelfCore
import UIKit
import UserNotifications

final class AppDelegate: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate {
    func application(
        _ application: UIApplication,
        didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil
    ) -> Bool {
        UNUserNotificationCenter.current().delegate = self
        return true
    }

    /// iOS relaunched the app for a background upload session's events (the app's, or the Share Extension's).
    func application(
        _ application: UIApplication,
        handleEventsForBackgroundURLSession identifier: String,
        completionHandler: @escaping () -> Void
    ) {
        guard AppGroup.uploadSessionIdentifiers.contains(identifier) else {
            completionHandler()
            return
        }

        let completion = UncheckedCompletion(handler: completionHandler)
        MainActor.assumeIsolated {
            AppModel.shared.uploads.handleEvents(forSession: identifier) { completion.handler() }
        }
    }

    /// Upload summaries show while the app is open, too.
    nonisolated func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        willPresent notification: UNNotification
    ) async -> UNNotificationPresentationOptions {
        [.banner, .list]
    }
}

/// iOS's completion handler, carried to the main actor.
private struct UncheckedCompletion: @unchecked Sendable {
    let handler: () -> Void
}
