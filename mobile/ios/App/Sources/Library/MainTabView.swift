import ReelshelfCore
import SwiftUI

/// Shelf, Bin and Settings.
struct MainTabView: View {
    @Environment(\.palette) private var palette

    var body: some View {
        TabView {
            NavigationStack { ShelfView() }
                .tabItem { Label(L10n.tabShelf, systemImage: "books.vertical") }
            NavigationStack { BinView() }
                .tabItem { Label(L10n.tabBin, systemImage: "trash") }
            NavigationStack { SettingsView() }
                .tabItem { Label(L10n.tabSettings, systemImage: "gearshape") }
        }
    }
}

/// Room at the bottom of a scrolling list so its last clip clears the floating add button.
let floatingButtonClearance: CGFloat = 88
