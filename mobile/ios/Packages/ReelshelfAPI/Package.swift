// swift-tools-version: 6.0
// The Reelshelf API client for the iOS app and its Share Extension: Swift OpenAPI Generator output (Generated/,
// committed, never hand-edited) and the middleware every request goes through.
import PackageDescription

let package = Package(
    name: "ReelshelfAPI",
    platforms: [.iOS(.v17), .macOS(.v14)],
    products: [
        .library(name: "ReelshelfAPI", targets: ["ReelshelfAPI"]),
    ],
    dependencies: [
        .package(url: "https://github.com/apple/swift-openapi-runtime", exact: "1.13.4"),
        .package(url: "https://github.com/apple/swift-openapi-urlsession", exact: "1.4.0"),
        .package(url: "https://github.com/apple/swift-http-types", from: "1.3.0"),
    ],
    targets: [
        .target(
            name: "ReelshelfAPI",
            dependencies: [
                .product(name: "OpenAPIRuntime", package: "swift-openapi-runtime"),
                .product(name: "OpenAPIURLSession", package: "swift-openapi-urlsession"),
                .product(name: "HTTPTypes", package: "swift-http-types"),
            ]
        ),
        .testTarget(
            name: "ReelshelfAPITests",
            dependencies: [
                "ReelshelfAPI",
                .product(name: "OpenAPIRuntime", package: "swift-openapi-runtime"),
                .product(name: "HTTPTypes", package: "swift-http-types"),
            ]
        ),
    ]
)
