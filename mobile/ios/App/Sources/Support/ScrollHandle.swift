import SwiftUI
import UIKit

/// A hold on the scroll view behind a SwiftUI `ScrollView`, for the one thing `ScrollViewReader` cannot do:
/// take over from a scroll that is still coasting.
@MainActor
final class ScrollHandle {
    fileprivate weak var scrollView: UIScrollView?

    /// Stops the scroll where it is and goes to the top. Returns false when the scroll view was never found.
    func scrollToTop(animated: Bool) -> Bool {
        guard let scrollView else { return false }
        // Setting the offset it already has ends any deceleration, so the jump is not carried off.
        scrollView.setContentOffset(scrollView.contentOffset, animated: false)
        let top = CGPoint(x: scrollView.contentOffset.x, y: -scrollView.adjustedContentInset.top)
        scrollView.setContentOffset(top, animated: animated)
        return true
    }
}

extension View {
    /// Points `handle` at the scroll view this view scrolls in. Put it on content that is never unloaded.
    func scrollHandle(_ handle: ScrollHandle) -> some View {
        background(ScrollHandleFinder(handle: handle).accessibilityHidden(true))
    }
}

private struct ScrollHandleFinder: UIViewRepresentable {
    let handle: ScrollHandle

    func makeUIView(context: Context) -> FinderView {
        let view = FinderView()
        view.handle = handle
        view.isUserInteractionEnabled = false
        return view
    }

    func updateUIView(_ view: FinderView, context: Context) {
        view.handle = handle
    }

    final class FinderView: UIView {
        var handle: ScrollHandle?

        override func didMoveToWindow() {
            super.didMoveToWindow()
            var ancestor = superview
            while let view = ancestor {
                if let scrollView = view as? UIScrollView {
                    handle?.scrollView = scrollView
                    return
                }
                ancestor = view.superview
            }
        }
    }
}
