import ReelshelfCore
import SwiftUI

struct ShareRootView: View {
    @State var model: ShareModel
    @State private var addingGame = false
    @Environment(\.palette) private var palette

    var body: some View {
        Group {
            switch model.phase {
            case .loading:
                ProgressView(L10n.shareLoading)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            case .signedOut:
                message(L10n.shareSignInFirst)
            case .noClips:
                message(L10n.shareNoClips)
            case .failed:
                message(L10n.uploadStageFailed)
            case .ready, .sending:
                if let sheet = model.sheet {
                    UploadSheet(
                        model: sheet,
                        sending: model.phase == .sending,
                        onAddGame: { addingGame = true },
                        onCancel: { model.cancel() },
                        onSend: { plans in Task { await model.send(plans) } }
                    )
                }
            case let .done(handedOff):
                VStack(alignment: .leading, spacing: 16) {
                    Image(systemName: "checkmark.circle.fill").font(.largeTitle).foregroundStyle(palette.accent)
                    Text(L10n.shareDone).font(Typography.title)
                    if handedOff {
                        Text(L10n.notifyReencodeBody).foregroundStyle(palette.fgSoft)
                    }
                    Button(L10n.done) { model.finish() }.buttonStyle(FillButtonStyle())
                    Spacer()
                }
                .padding(24)
            }
        }
        .background(palette.bg.ignoresSafeArea())
        .task { await model.start() }
        .sheet(isPresented: $addingGame) {
            AddGameView(client: model.client) { model.added(book: $0) }
        }
    }

    private func message(_ text: String) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(text).font(.body)
            Button(L10n.close) { model.cancel() }.buttonStyle(OutlineButtonStyle())
            Spacer()
        }
        .padding(24)
    }
}
