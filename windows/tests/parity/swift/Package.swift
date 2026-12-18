// swift-tools-version:5.10
import PackageDescription

// 맥 앱 계산부(Sources/PriceCore, 심볼릭 링크)를 그대로 돌려 결과를 JSON 으로 뽑는 비교용 도구
let package = Package(
    name: "ParityDump",
    platforms: [.macOS(.v14)],
    targets: [
        .target(name: "PriceCore"),
        .executableTarget(name: "ParityDump", dependencies: ["PriceCore"]),
    ]
)
