import ReelshelfCore
import SwiftUI
import UIKit

/// The Share Extension's entry: hosts the SwiftUI flow for the movies shared to Reelshelf.
final class ShareViewController: UIViewController {
    override func viewDidLoad() {
        super.viewDidLoad()
        let preferences = SharedPreferences()
        let model = ShareModel(context: extensionContext)
        let root = ShareRootView(model: model)
            .reelshelfTheme(preferences.colorScheme, appearance: preferences.appearance)
        let host = UIHostingController(rootView: root)
        addChild(host)
        host.view.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(host.view)
        NSLayoutConstraint.activate([
            host.view.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            host.view.trailingAnchor.constraint(equalTo: view.trailingAnchor),
            host.view.topAnchor.constraint(equalTo: view.topAnchor),
            host.view.bottomAnchor.constraint(equalTo: view.bottomAnchor),
        ])
        host.didMove(toParent: self)
    }
}
