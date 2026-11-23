// swift-tools-version:6.0
import PackageDescription

let package = Package(
    name: "OpenPreview",
    platforms: [.macOS(.v14)],
    targets: [
        // Platform-neutral-ish document model and image processing (no AppKit).
        .target(name: "PreviewCore"),
        // AppKit shell: documents, windows, menus, tools.
        .executableTarget(name: "OpenPreview", dependencies: ["PreviewCore"]),
        .testTarget(name: "PreviewCoreTests", dependencies: ["PreviewCore"]),
    ],
    swiftLanguageModes: [.v5]
)
