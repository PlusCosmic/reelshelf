// swift-tools-version: 6.0
// Everything the iOS app and its Share Extension share that isn't a view: the colour schemes, book cloths, gaming
// sessions, sign-in (PKCE and Sign in with Apple's nonce), playback source choice, plan budgeting and trimming, and
// the background upload queue. Builds and tests on macOS with `swift test`.
import PackageDescription

let package = Package(
    name: "ReelshelfCore",
    defaultLocalization: "en",
    platforms: [.iOS(.v17), .macOS(.v14)],
    products: [
        .library(name: "ReelshelfCore", targets: ["ReelshelfCore"]),
    ],
    dependencies: [
        .package(path: "../ReelshelfAPI"),
        .package(url: "https://github.com/apple/swift-openapi-runtime", exact: "1.13.4"),
    ],
    targets: [
        .target(
            name: "ReelshelfCore",
            dependencies: [
                .product(name: "ReelshelfAPI", package: "ReelshelfAPI"),
                .product(name: "OpenAPIRuntime", package: "swift-openapi-runtime"),
            ]
        ),
        .testTarget(
            name: "ReelshelfCoreTests",
            dependencies: ["ReelshelfCore"]
        ),
    ]
)
