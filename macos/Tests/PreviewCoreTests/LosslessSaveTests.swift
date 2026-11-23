import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import PreviewCore

final class LosslessSaveTests: XCTestCase {
    func testCopyLosslesslyDropsGPSAndKeepsPixels() throws {
        let img = makeImage(64, 48, fill: RGBAColor(0.3, 0.6, 0.9), blocks: [(CGRect(x: 5, y: 5, width: 20, height: 10), .red)])
        let gps: [String: Any] = [kCGImagePropertyGPSLatitude as String: 37.3, kCGImagePropertyGPSLatitudeRef as String: "N"]
        let jpeg = try ImageCodec.encode([DecodedFrame(image: img, properties: [kCGImagePropertyGPSDictionary as String: gps])],
                                         as: .jpeg, quality: 0.7)
        let stripped = try ImageCodec.copyLosslessly(jpeg, removingGPS: true)
        let before = try ImageCodec.decode(jpeg), after = try ImageCodec.decode(stripped)
        XCTAssertNotNil(before.frames[0].properties[kCGImagePropertyGPSDictionary as String])
        XCTAssertNil(after.frames[0].properties[kCGImagePropertyGPSDictionary as String])
        // Not re-encoded: decoded pixels are bit-identical (a JPEG re-encode would change them).
        XCTAssertEqual(RGBABuffer(image: before.frames[0].image)!.pixels, RGBABuffer(image: after.frames[0].image)!.pixels)
    }

    func testOrientationDetectionAndComposition() throws {
        let img = makeImage(40, 20, fill: .white, blocks: [(CGRect(x: 0, y: 15, width: 5, height: 5), .red)])
        let (cw, _) = ImageOps.rotate(img, clockwise: true)!
        XCTAssertEqual(ImageCodec.orientation(from: img, to: cw), 6)
        XCTAssertEqual(ImageCodec.orientation(from: img, to: img), 1)
        XCTAssertNil(ImageCodec.orientation(from: img, to: makeImage(20, 40, fill: .black)))
        XCTAssertEqual(ImageCodec.composeOrientation(1, then: 6), 6)
        XCTAssertEqual(ImageCodec.composeOrientation(6, then: 6), 3)   // two quarter turns = 180
        XCTAssertEqual(ImageCodec.composeOrientation(6, then: 8), 1)   // cw then ccw = upright
        // Writing the composed tag reproduces the rotated pixels when decoded.
        let jpeg = try ImageCodec.encode([DecodedFrame(image: img, properties: [:])], as: .png)
        let rotated = try ImageCodec.copyLosslessly(jpeg, removingGPS: false, orientation: 6)
        XCTAssertEqual(try ImageCodec.decode(rotated).frames[0].image.width, 20)
    }
}
