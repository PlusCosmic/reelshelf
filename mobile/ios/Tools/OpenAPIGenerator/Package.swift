// swift-tools-version: 6.0
// Pins the generator that writes mobile/ios/Packages/ReelshelfAPI/Sources/ReelshelfAPI/Generated. Run it through
// mobile/ios/scripts/generate-api-client.sh, never by hand, so CI's drift check regenerates the same files.
import PackageDescription

let package = Package(
    name: "OpenAPIGenerator",
    platforms: [.macOS(.v14)],
    dependencies: [
        .package(url: "https://github.com/apple/swift-openapi-generator", exact: "1.14.4"),
    ],
    targets: [
        .executableTarget(
            name: "Placeholder",
            dependencies: [],
            path: "Sources/Placeholder"
        ),
    ]
)
