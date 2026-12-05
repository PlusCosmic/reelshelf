import AVKit
import ReelshelfCore
import SwiftUI

/// Picks the part of a clip to keep. `maxLength` keeps the cut within what the plan allows; the cut is made later,
/// without re-encoding.
struct TrimmerView: View {
    let url: URL
    let duration: Double
    let maxLength: Double?
    let initial: TrimRange?
    let onDone: (TrimRange?) -> Void

    @State private var start: Double = 0
    @State private var end: Double = 0
    @State private var player: AVPlayer?
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            VStack(spacing: 20) {
                VideoPlayer(player: player)
                    .aspectRatio(16 / 9, contentMode: .fit)
                    .clipShape(RoundedRectangle(cornerRadius: 8))

                RangeSlider(
                    start: $start,
                    end: $end,
                    bounds: 0...max(duration, 0.1),
                    maxLength: maxLength
                ) { time in
                    player?.seek(to: CMTime(seconds: time, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
                }

                HStack {
                    LabeledTime(label: L10n.trimStart, seconds: start)
                    Spacer()
                    LabeledTime(label: L10n.trimLength, seconds: end - start)
                    Spacer()
                    LabeledTime(label: L10n.trimEnd, seconds: end)
                }

                if let maxLength, duration > maxLength {
                    InlineMessage(text: L10n.trimToFit(BookStyle.formatDuration(maxLength)), isError: false)
                } else {
                    Button(L10n.trimWholeClip) {
                        start = 0
                        end = duration
                    }
                    .buttonStyle(OutlineButtonStyle())
                }

                Spacer()
            }
            .padding(16)
            .background(palette.bg)
            .navigationTitle(L10n.trimTitle)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(L10n.cancel) { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button(L10n.done) {
                        let whole = start <= 0.05 && end >= duration - 0.05
                        onDone(whole ? nil : TrimRange(start: start, end: end))
                        dismiss()
                    }
                    .bold()
                }
            }
        }
        .onAppear {
            start = initial?.start ?? 0
            end = initial?.end ?? min(duration, maxLength ?? duration)
            player = AVPlayer(url: url)
        }
        .onDisappear { player?.pause() }
    }
}

private struct LabeledTime: View {
    let label: String
    let seconds: Double
    @Environment(\.palette) private var palette

    var body: some View {
        VStack(spacing: 2) {
            Text(label).font(.caption).foregroundStyle(palette.fgSoft)
            Text(BookStyle.formatDuration(seconds)).font(.body.monospacedDigit())
        }
    }
}

/// Two handles on one track. Moving one past `maxLength` from the other drags the other along.
struct RangeSlider: View {
    @Binding var start: Double
    @Binding var end: Double
    let bounds: ClosedRange<Double>
    let maxLength: Double?
    let onScrub: (Double) -> Void
    @Environment(\.palette) private var palette

    private let handle: CGFloat = 28

    var body: some View {
        GeometryReader { geometry in
            let width = max(1, geometry.size.width - handle)
            let span = bounds.upperBound - bounds.lowerBound
            let x = { (value: Double) in CGFloat((value - bounds.lowerBound) / span) * width }
            let value = { (position: CGFloat) in bounds.lowerBound + Double(min(max(0, position), width) / width) * span }

            ZStack(alignment: .leading) {
                Capsule().fill(palette.trackBg).frame(height: 6).padding(.horizontal, handle / 2)
                Capsule().fill(palette.accent)
                    .frame(width: max(0, x(end) - x(start)), height: 6)
                    .offset(x: x(start) + handle / 2)
                thumb.offset(x: x(start))
                    .gesture(DragGesture().onChanged { drag in
                        let next = min(value(drag.location.x - handle / 2), end - 1)
                        start = max(bounds.lowerBound, next)
                        if let maxLength, end - start > maxLength { end = start + maxLength }
                        onScrub(start)
                    })
                    .accessibilityLabel(L10n.trimStart)
                    .accessibilityValue(BookStyle.formatDuration(start))
                thumb.offset(x: x(end))
                    .gesture(DragGesture().onChanged { drag in
                        let next = max(value(drag.location.x - handle / 2), start + 1)
                        end = min(bounds.upperBound, next)
                        if let maxLength, end - start > maxLength { start = end - maxLength }
                        onScrub(end)
                    })
                    .accessibilityLabel(L10n.trimEnd)
                    .accessibilityValue(BookStyle.formatDuration(end))
            }
            .frame(height: handle)
        }
        .frame(height: 28)
    }

    private var thumb: some View {
        Circle()
            .fill(palette.surface)
            .overlay(Circle().stroke(palette.accent, lineWidth: 3))
            .frame(width: handle, height: handle)
            .shadow(color: .black.opacity(0.15), radius: 2, y: 1)
    }
}
