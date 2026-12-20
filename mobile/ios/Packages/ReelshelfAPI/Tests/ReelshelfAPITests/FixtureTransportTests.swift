import Foundation
import OpenAPIRuntime
import Testing
@testable import ReelshelfAPI

/// The sample data in `mobile/fixtures` still fits the API's contract: every screen's call decodes.
@Suite struct FixtureTransportTests {
    static let directory = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent() // ReelshelfAPITests
        .deletingLastPathComponent() // Tests
        .deletingLastPathComponent() // ReelshelfAPI
        .deletingLastPathComponent() // Packages
        .deletingLastPathComponent() // ios
        .deletingLastPathComponent() // mobile
        .appendingPathComponent("fixtures", isDirectory: true)

    func client() throws -> Client {
        try Client.reelshelfFixtures(
            directory: Self.directory,
            baseURL: URL(string: "https://reelshelf.app")!,
            context: ReelshelfClientContext(clientHeader: "ios/1.0.0", token: { "fixture" })
        )
    }

    @Test func everyReadDecodes() async throws {
        let client = try client()
        #expect(try await client.getAuthProviders().ok.body.json.providers.count == 4)
        #expect(try await client.getMe().ok.body.json.username == "sample")
        _ = try await client.getMyPlan().ok.body.json
        #expect(try await client.getMyLinkedIdentities().ok.body.json.count == 2)
        #expect(try await client.getMyDevices().ok.body.json.count == 3)
        #expect(try await client.getUserGameCategories().ok.body.json.count == 5)
        #expect(try await client.searchGames(query: .init(query: "de")).ok.body.json.count == 3)
        #expect(try await client.getClipBin().ok.body.json.clips.count == 2)
        #expect(try await client.getClipLegends().ok.body.json.count == 3)

        let library = try await client.getClipLibrary().ok.body.json
        let clips = try await client.getClips(query: .init(page: 1, pageSize: 48)).ok.body.json.clips
        #expect(library.totals.clipCount == Int64(clips.count))
        for clip in clips {
            #expect(try await client.getVideoById(path: .init(clipId: clip.clipId)).ok.body.json.clipId == clip.clipId)
        }
    }

    @Test func clipsFilterByBookAndLegend() async throws {
        let client = try client()
        let library = try await client.getClipLibrary().ok.body.json
        for totals in library.categoryTotals {
            let page = try await client.getClips(query: .init(categoryId: totals.gameCategoryId)).ok.body.json
            #expect(page.totalClips == totals.clipCount)
        }

        let apex = try #require(library.categories.first { $0.slug == "apex-legends" })
        let wraith = try await client.getClips(query: .init(categoryId: apex.id, legend: "Wraith")).ok.body.json
        #expect(wraith.clips.count == 2)
        #expect(wraith.clips.allSatisfy { $0.legend == "Wraith" })
    }

    @Test func writesAreAcknowledged() async throws {
        let client = try client()
        let clip = try #require(try await client.getClips().ok.body.json.clips.first)
        _ = try await client.setMyColorScheme(body: .json(.init(colorScheme: "ink"))).noContent
        _ = try await client.updateClipTitle(path: .init(clipId: clip.clipId), body: .json(.init(title: "New"))).ok
        _ = try await client.binClips(body: .json(.init(clipIds: [clip.clipId]))).ok
        _ = try await client.restoreClips(body: .json(.init(clipIds: [clip.clipId]))).ok
        _ = try await client.markVideoAsViewed(path: .init(clipId: clip.clipId)).ok
        _ = try await client.shareVideo(path: .init(clipId: clip.clipId)).ok
        _ = try await client.signOutCurrentAppSession().noContent
    }

    @Test func mediaPointsAtFilesThatExist() async throws {
        let clips = try await client().getClips().ok.body.json.clips
        let urls = clips.flatMap { [$0.video.thumbnailUrl].compactMap { $0 } + $0.video.sources.map(\.url) }
        #expect(!urls.isEmpty)
        for url in urls {
            let file = try #require(URL(string: url))
            #expect(file.isFileURL && FileManager.default.fileExists(atPath: file.path), "\(url) is missing")
        }
    }

    @Test func anUnknownRouteIsNotFound() throws {
        let transport = try FixtureTransport(directory: Self.directory)
        #expect(transport.route(method: "GET", target: "/api/nothing") == nil)
        #expect(transport.route(method: "GET", target: "/api/clips?page=1&pageSize=10")?.status == 200)
    }
}
