import ReelshelfAPI
import ReelshelfCore
import SwiftUI

/// Clips waiting to be permanently deleted: put back, or delete now.
struct BinView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.palette) private var palette
    @State private var clips: [Clip] = []
    @State private var retentionDays: Int32 = 28
    @State private var selection = Set<String>()
    @State private var editMode: EditMode = .inactive
    @State private var loading = false
    @State private var error: String?
    @State private var confirming: DeleteRequest?
    @State private var toast: Toast?

    private enum DeleteRequest: Identifiable {
        case selected([String])
        case all
        var id: String {
            switch self {
            case let .selected(ids): ids.joined()
            case .all: "all"
            }
        }
    }

    var body: some View {
        List(selection: $selection) {
            Section {
                Text(L10n.binIntro(Int(retentionDays)))
                    .font(.footnote)
                    .foregroundStyle(palette.fgSoft)
                    .listRowBackground(Color.clear)
                if let error {
                    InlineMessage(text: error).listRowBackground(Color.clear)
                }
                if clips.isEmpty && !loading && error == nil {
                    Text(L10n.binEmpty).foregroundStyle(palette.fgSoft).listRowBackground(Color.clear)
                }
            }

            Section {
                ForEach(clips, id: \.clipId) { clip in
                    ClipRow(clip: clip)
                        .tag(clip.clipId)
                        .listRowBackground(palette.surface)
                        .swipeActions(edge: .leading) {
                            Button(L10n.binRestore) { Task { await restore([clip.clipId]) } }
                                .tint(palette.accent)
                        }
                        .swipeActions(edge: .trailing) {
                            Button(L10n.binDeleteNow, role: .destructive) { confirming = .selected([clip.clipId]) }
                        }
                }
            }
        }
        .listStyle(.insetGrouped)
        .scrollContentBackground(.hidden)
        .background(palette.bg)
        .environment(\.editMode, $editMode)
        .navigationTitle(L10n.binTitle)
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                if !clips.isEmpty {
                    Button(editMode.isEditing ? L10n.done : L10n.binSelect) {
                        editMode = editMode.isEditing ? .inactive : .active
                        selection = []
                    }
                }
            }
            ToolbarItemGroup(placement: .bottomBar) {
                if editMode.isEditing {
                    Button(L10n.binRestoreSelected(selection.count)) { Task { await restore(Array(selection)) } }
                        .disabled(selection.isEmpty)
                    Spacer()
                    Button(L10n.binDeleteSelected(selection.count), role: .destructive) {
                        confirming = .selected(Array(selection))
                    }
                    .disabled(selection.isEmpty)
                } else if !clips.isEmpty {
                    Spacer()
                    Button(L10n.binEmptyBin, role: .destructive) { confirming = .all }
                }
            }
        }
        .confirmationDialog(
            confirmTitle,
            isPresented: Binding(get: { confirming != nil }, set: { if !$0 { confirming = nil } }),
            titleVisibility: .visible,
            presenting: confirming
        ) { request in
            Button(L10n.binDeletePermanently, role: .destructive) {
                Task { await delete(request) }
            }
        } message: { _ in
            Text(L10n.binConfirmBody)
        }
        .refreshable { await load() }
        .task { await load() }
        .toast($toast)
    }

    private var confirmTitle: String {
        switch confirming {
        case .all: L10n.binConfirmEmptyTitle
        case let .selected(ids): L10n.binConfirmDeleteTitle(ids.count)
        case nil: ""
        }
    }

    private func load() async {
        loading = true
        defer { loading = false }
        do {
            let response = try await model.client.getClipBin(query: .init(page: 1, pageSize: 100)).ok.body.json
            clips = response.clips
            retentionDays = response.retentionDays
            error = nil
        } catch {
            self.error = L10n.binLoadFailed
        }
    }

    private func restore(_ ids: [String]) async {
        do {
            _ = try await model.client.restoreClips(body: .json(.init(clipIds: ids))).ok
            clips.removeAll { ids.contains($0.clipId) }
            selection = []
            editMode = .inactive
            toast = Toast(message: L10n.toastRestoredCount(ids.count))
        } catch {
            toast = Toast(message: L10n.binRestoreFailed)
        }
    }

    private func delete(_ request: DeleteRequest) async {
        let ids: [String]? = switch request {
        case let .selected(ids): ids
        case .all: nil
        }
        do {
            // Emptying the whole bin goes a part at a time, until nothing (or only held clips) remains.
            var held = Set<String>()
            for _ in 0..<50 {
                let result = try await model.client.deleteBinnedClips(body: .json(.init(clipIds: ids))).ok.body.json
                let deleted = Set(result.deletedIds)
                clips.removeAll { deleted.contains($0.clipId) }
                held.formUnion(result.heldIds)
                if ids != nil || result.remaining <= held.count || deleted.isEmpty { break }
            }
            selection = []
            editMode = .inactive
            if !held.isEmpty {
                toast = Toast(message: L10n.binHeld(held.count))
            }
            await model.refreshPlan()
        } catch {
            toast = Toast(message: L10n.binDeleteFailed)
        }
    }
}
