import ReelshelfCore
import SwiftUI

/// The shelf, with the bin and settings a step away from its header.
struct MainView: View {
    var body: some View {
        NavigationStack { ShelfView() }
    }
}

/// Room at the bottom of a scrolling list so its last clip clears the floating add button.
let floatingButtonClearance: CGFloat = 88
/// How far the add button lifts to float above the shelf bar, and the extra room the list leaves for the bar.
let shelfBarClearance: CGFloat = 64
