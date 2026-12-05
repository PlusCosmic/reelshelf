import ReelshelfCore
import SwiftUI

@main
struct ReelshelfApp: App {
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @State private var model = AppModel.shared
    @Environment(\.scenePhase) private var scenePhase

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(model)
                .environment(model.uploads)
                .reelshelfTheme(model.colorScheme, appearance: model.appearance)
                .task { await model.start() }
                .onChange(of: scenePhase) { _, phase in
                    if phase == .active {
                        Task { await model.cameToForeground() }
                    }
                }
        }
    }
}
