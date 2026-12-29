// Draws Gamey's icon and writes it as an .icns:  swift scripts/icon/make-icon.swift scripts/icon/Gamey.icns
// The picture is the app's own: a planet over mountains at dusk, and a glass game controller in front of it.
import AppKit

let space = CGColorSpace(name: CGColorSpace.sRGB)!
func color(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(colorSpace: space, components: [CGFloat(hex >> 16 & 255) / 255, CGFloat(hex >> 8 & 255) / 255, CGFloat(hex & 255) / 255, alpha])!
}
func gradient(_ stops: [(CGFloat, CGColor)]) -> CGGradient { CGGradient(colorsSpace: space, colors: stops.map(\.1) as CFArray, locations: stops.map(\.0))! }

/// Everything is drawn on 1024 × 1024 with y going down; macOS wants the shape itself to be 824 wide.
func draw(_ c: CGContext, small: Bool) {
    let unit = c.ctm.a   // shadows are measured in pixels, whatever the scale
    c.translateBy(x: 0, y: 1024); c.scaleBy(x: 1, y: -1)
    let tile = CGRect(x: 100, y: 100, width: 824, height: 824)
    let shape = CGPath(roundedRect: tile, cornerWidth: 186, cornerHeight: 186, transform: nil)

    c.saveGState()
    c.setShadow(offset: CGSize(width: 0, height: -10 * unit), blur: 24 * unit, color: color(0x000000, 0.35))
    c.addPath(shape); c.setFillColor(color(0x2a1f5c)); c.fillPath()
    c.restoreGState()

    c.saveGState()
    c.addPath(shape); c.clip()
    c.drawLinearGradient(gradient([(0, color(0x35249a)), (0.5, color(0x7a55ea)), (0.8, color(0xe27bb5)), (1, color(0xf5a07c))]), start: CGPoint(x: 512, y: 100), end: CGPoint(x: 512, y: 860), options: [.drawsAfterEndLocation])

    // the planet and its halo
    let center = CGPoint(x: 512, y: 430)
    c.drawRadialGradient(gradient([(0, color(0xff9ad0, 0.6)), (0.5, color(0xc77dff, 0.28)), (1, color(0xc77dff, 0))]), startCenter: center, startRadius: 180, endCenter: center, endRadius: 460, options: [])
    c.saveGState()
    c.addEllipse(in: CGRect(x: center.x - 250, y: center.y - 250, width: 500, height: 500)); c.clip()
    c.drawRadialGradient(gradient([(0, color(0xfff0cf)), (0.45, color(0xffb98a)), (1, color(0xe8648f))]), startCenter: CGPoint(x: 430, y: 330), startRadius: 0, endCenter: center, endRadius: 330, options: [.drawsAfterEndLocation])
    c.restoreGState()

    func hills(_ points: [(CGFloat, CGFloat)], _ top: CGColor, _ bottom: CGColor) {
        c.saveGState()
        c.move(to: CGPoint(x: 80, y: 960)); for p in points { c.addLine(to: CGPoint(x: p.0, y: p.1)) }; c.addLine(to: CGPoint(x: 944, y: 960)); c.closePath(); c.clip()
        c.drawLinearGradient(gradient([(0, top), (1, bottom)]), start: CGPoint(x: 0, y: 520), end: CGPoint(x: 0, y: 924), options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
        c.restoreGState()
    }
    hills([(80, 660), (270, 520), (420, 640), (640, 500), (800, 610), (944, 540)], color(0x5b3fae), color(0x3a2a86))
    hills([(80, 790), (240, 690), (420, 790), (610, 680), (790, 780), (944, 700)], color(0x35247a), color(0x1a1246))

    // the controller
    let pad = CGMutablePath()
    pad.move(to: CGPoint(x: 372, y: 452))
    pad.addCurve(to: CGPoint(x: 652, y: 452), control1: CGPoint(x: 440, y: 470), control2: CGPoint(x: 584, y: 470))
    pad.addCurve(to: CGPoint(x: 812, y: 560), control1: CGPoint(x: 730, y: 428), control2: CGPoint(x: 788, y: 470))
    pad.addCurve(to: CGPoint(x: 776, y: 770), control1: CGPoint(x: 842, y: 676), control2: CGPoint(x: 836, y: 756))
    pad.addCurve(to: CGPoint(x: 640, y: 690), control1: CGPoint(x: 722, y: 782), control2: CGPoint(x: 694, y: 690))
    pad.addLine(to: CGPoint(x: 384, y: 690))
    pad.addCurve(to: CGPoint(x: 248, y: 770), control1: CGPoint(x: 330, y: 690), control2: CGPoint(x: 302, y: 782))
    pad.addCurve(to: CGPoint(x: 212, y: 560), control1: CGPoint(x: 188, y: 756), control2: CGPoint(x: 182, y: 676))
    pad.addCurve(to: CGPoint(x: 372, y: 452), control1: CGPoint(x: 236, y: 470), control2: CGPoint(x: 294, y: 428))
    pad.closeSubpath()
    c.saveGState()
    c.setShadow(offset: CGSize(width: 0, height: -18 * unit), blur: 44 * unit, color: color(0x120a38, 0.6))
    c.addPath(pad); c.setFillColor(color(0xffffff)); c.fillPath()
    c.restoreGState()
    c.saveGState()
    c.addPath(pad); c.clip()
    c.drawLinearGradient(gradient([(0, color(0xffffff)), (1, color(0xd9d0ff))]), start: CGPoint(x: 0, y: 445), end: CGPoint(x: 0, y: 775), options: [])
    c.restoreGState()

    // cross and buttons
    let ink = color(0x3b2a92)
    c.setFillColor(ink)
    let arm: CGFloat = small ? 50 : 42, reach: CGFloat = 66, x: CGFloat = 352, y: CGFloat = 572
    let cross = CGMutablePath()
    cross.addRoundedRect(in: CGRect(x: x - reach, y: y - arm / 2, width: reach * 2, height: arm), cornerWidth: 14, cornerHeight: 14)
    c.addPath(cross); c.fillPath()
    c.addPath(CGPath(roundedRect: CGRect(x: x - arm / 2, y: y - reach, width: arm, height: reach * 2), cornerWidth: 14, cornerHeight: 14, transform: nil)); c.fillPath()
    let r: CGFloat = small ? 29 : 25
    for (dx, dy, tint) in [(0, -45, 0x6d5ff2), (45, 0, 0xe8648f), (0, 45, 0xf08a4a), (-45, 0, 0x2f9e8f)] as [(CGFloat, CGFloat, UInt32)] {
        c.setFillColor(color(tint)); c.fillEllipse(in: CGRect(x: 672 + dx - r, y: 572 + dy - r, width: r * 2, height: r * 2))
    }

    // light on the upper edge, as on the app's glass
    c.addPath(CGPath(roundedRect: tile.insetBy(dx: 3, dy: 3), cornerWidth: 183, cornerHeight: 183, transform: nil))
    c.setLineWidth(6); c.replacePathWithStrokedPath(); c.clip()
    c.drawLinearGradient(gradient([(0, color(0xffffff, 0.55)), (0.4, color(0xffffff, 0.08)), (1, color(0xffffff, 0.18))]), start: CGPoint(x: 0, y: 100), end: CGPoint(x: 0, y: 924), options: [])
    c.restoreGState()
}

func png(_ size: Int) -> Data {
    let c = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0, space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    c.interpolationQuality = .high
    c.scaleBy(x: CGFloat(size) / 1024, y: CGFloat(size) / 1024)
    draw(c, small: size <= 64)
    return NSBitmapImageRep(cgImage: c.makeImage()!).representation(using: .png, properties: [:])!
}

let out = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "Gamey.icns")
if out.pathExtension == "png" { try png(1024).write(to: out); exit(0) }
let set = FileManager.default.temporaryDirectory.appendingPathComponent("Gamey-\(UUID().uuidString).iconset")
try FileManager.default.createDirectory(at: set, withIntermediateDirectories: true)
defer { try? FileManager.default.removeItem(at: set) }
for size in [16, 32, 128, 256, 512] {
    try png(size).write(to: set.appendingPathComponent("icon_\(size)x\(size).png"))
    try png(size * 2).write(to: set.appendingPathComponent("icon_\(size)x\(size)@2x.png"))
}
let tool = Process()
tool.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
tool.arguments = ["-c", "icns", set.path, "-o", out.path]
try tool.run(); tool.waitUntilExit()
guard tool.terminationStatus == 0 else { fatalError("iconutil failed") }
