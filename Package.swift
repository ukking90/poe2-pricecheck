// swift-tools-version:5.10
import PackageDescription

let package = Package(
    name: "PoE2PriceCheck",
    platforms: [.macOS(.v14)],
    products: [
        .executable(name: "PoE2PriceCheck", targets: ["PoE2PriceCheck"]),
        .executable(name: "pricecheck-cli", targets: ["PriceCLI"]),
    ],
    targets: [
        // 게임·화면과 무관한 핵심 로직(파서, 거래소 쿼리, 시세, 레이트리밋). 단위 테스트 대상.
        .target(name: "PriceCore"),
        // 메뉴바 앱(AppKit + SwiftUI).
        .executableTarget(
            name: "PoE2PriceCheck",
            dependencies: ["PriceCore"],
            linkerSettings: [.linkedFramework("Carbon")]
        ),
        // 터미널에서 템 텍스트 파일 하나로 실제 시세 조회를 돌려 보는 도구.
        .executableTarget(name: "PriceCLI", dependencies: ["PriceCore"]),
        .testTarget(
            name: "PriceCoreTests",
            dependencies: ["PriceCore"],
            exclude: ["Fixtures"]
        ),
        // 화면에 글이 잘리지 않는지(창은 띄우지 않고 뷰만 만든다)
        .testTarget(name: "PoE2PriceCheckTests", dependencies: ["PoE2PriceCheck", "PriceCore"]),
    ]
)
