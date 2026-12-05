import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// Searches IGDB through the API and adds the picked game to the shelf.
struct AddGameView: View {
    let client: Client
    let onAdded: (GameCategory) -> Void

    @State private var query = ""
    @State private var results: [GameSearchResult] = []
    @State private var searching = false
    @State private var adding: Int64?
    @State private var error: String?
    @Environment(\.dismiss) private var dismiss
    @Environment(\.palette) private var palette

    var body: some View {
        NavigationStack {
            List {
                if let error {
                    InlineMessage(text: error)
                }
                ForEach(results, id: \.igdbId) { game in
                    Button {
                        Task { await add(game) }
                    } label: {
                        HStack(spacing: 12) {
                            AsyncImage(url: game.coverUrl.flatMap(URL.init(string:))) { image in
                                image.resizable().aspectRatio(contentMode: .fill)
                            } placeholder: {
                                palette.bgSoft
                            }
                            .frame(width: 40, height: 53)
                            .clipShape(RoundedRectangle(cornerRadius: 3))
                            Text(game.name).foregroundStyle(palette.fg)
                            Spacer()
                            if adding == game.igdbId {
                                ProgressView()
                            }
                        }
                    }
                    .disabled(adding != nil)
                }
                if !searching, results.isEmpty, query.count >= 2, error == nil {
                    Text(L10n.addGameNoResults).foregroundStyle(palette.fgSoft)
                }
            }
            .scrollContentBackground(.hidden)
            .background(palette.bg)
            .overlay { if searching { ProgressView() } }
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: L10n.addGameSearch)
            .navigationTitle(L10n.addGame)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(L10n.cancel) { dismiss() }
                }
            }
            .task(id: query) { await search() }
        }
    }

    private func search() async {
        let text = query.trimmingCharacters(in: .whitespaces)
        guard text.count >= 2 else {
            results = []
            return
        }

        try? await Task.sleep(for: .milliseconds(300))
        guard !Task.isCancelled else { return }
        searching = true
        defer { searching = false }
        do {
            results = try await client.searchGames(query: .init(query: text)).ok.body.json
            error = nil
        } catch is CancellationError {
        } catch {
            self.error = L10n.addGameSearchFailed
        }
    }

    private func add(_ game: GameSearchResult) async {
        adding = game.igdbId
        defer { adding = nil }
        do {
            let added = try await client.addGameCategoryFromIgdb(body: .json(.init(igdbId: game.igdbId))).ok.body.json
            onAdded(added)
            dismiss()
        } catch {
            self.error = L10n.addGameFailed
        }
    }
}
