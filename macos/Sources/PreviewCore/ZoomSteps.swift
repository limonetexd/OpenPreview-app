import CoreGraphics

/// Zoom In/Out steps observed in Preview (table at 0x100242140, used by sub_100075b87).
public enum ZoomSteps {
    public static let levels: [CGFloat] = [0.05, 0.1, 0.15, 0.2, 0.3, 0.4, 0.5, 0.75, 1, 1.5, 2, 3, 4, 6, 8, 10, 15, 20]
    public static var minimum: CGFloat { levels.first! }
    public static var maximum: CGFloat { levels.last! }

    /// Preview rounds to 3 decimals and treats 0.995...1.005 as exactly 100% before stepping.
    static func normalized(_ z: CGFloat) -> CGFloat {
        let r = (z * 1000).rounded() / 1000
        return (r > 0.995 && r < 1.005) ? 1 : r
    }

    public static func zoomIn(from z: CGFloat) -> CGFloat {
        let n = normalized(z)
        return levels.first { $0 > n } ?? n
    }

    public static func zoomOut(from z: CGFloat) -> CGFloat {
        let n = normalized(z)
        return levels.last { $0 < n } ?? n
    }
}
