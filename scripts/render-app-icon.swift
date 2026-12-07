// Renders the iOS app icon (light, dark and tinted) into the asset catalog,
// or, with --macos, the same mark on the macOS icon grid at every size.
// Usage: swift scripts/render-app-icon.swift apps/apple/iOS/Assets.xcassets/AppIcon.appiconset
//        swift scripts/render-app-icon.swift --macos apps/apple/macOS/Assets.xcassets/AppIcon.appiconset
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

let side = 1024
let center = CGPoint(x: 512, y: 512)
let radius: CGFloat = 300
let stroke: CGFloat = 116

enum Variant: String, CaseIterable { case light, dark, tinted }

func rgb(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(
        srgbRed: CGFloat((hex >> 16) & 0xFF) / 255,
        green: CGFloat((hex >> 8) & 0xFF) / 255,
        blue: CGFloat(hex & 0xFF) / 255,
        alpha: alpha
    )
}

func render(_ variant: Variant) -> CGImage {
    let opaque = variant == .light
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let info = opaque ? CGImageAlphaInfo.noneSkipLast.rawValue : CGImageAlphaInfo.premultipliedLast.rawValue
    let ctx = CGContext(
        data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: 0,
        space: space, bitmapInfo: info
    )!
    // Draw in a y-down space so angles read like a clock face.
    ctx.translateBy(x: 0, y: CGFloat(side))
    ctx.scaleBy(x: 1, y: -1)
    let full = CGRect(x: 0, y: 0, width: side, height: side)

    // Background
    switch variant {
    case .light:
        let bg = CGGradient(colorsSpace: space, colors: [rgb(0x262041), rgb(0x100D1D)] as CFArray, locations: [0, 1])!
        ctx.drawLinearGradient(bg, start: CGPoint(x: 0, y: 0), end: CGPoint(x: 0, y: 1024), options: [])
        // A soft glow behind the played half keeps the dark field from feeling flat.
        let glow = CGGradient(colorsSpace: space, colors: [rgb(0xFF8A3D, 0.22), rgb(0xFF8A3D, 0)] as CFArray, locations: [0, 1])!
        ctx.drawRadialGradient(glow, startCenter: CGPoint(x: 620, y: 560), startRadius: 0,
                               endCenter: CGPoint(x: 620, y: 560), endRadius: 520, options: [])
    case .dark, .tinted:
        ctx.clear(full)
    }

    let top = -CGFloat.pi / 2
    let bottom = CGFloat.pi / 2

    // Ring and arc share a layer so the gap around the mark can be cut out of
    // both without painting over the background.
    ctx.beginTransparencyLayer(auxiliaryInfo: nil)

    // The whole track: a quiet ring.
    let ghost: CGColor = switch variant {
    case .light: rgb(0xFFFFFF, 0.15)
    case .dark: rgb(0xFFFFFF, 0.16)
    case .tinted: rgb(0xFFFFFF, 0.30)
    }
    ctx.setLineWidth(stroke)
    ctx.setStrokeColor(ghost)
    ctx.addArc(center: center, radius: radius, startAngle: 0, endAngle: 2 * .pi, clockwise: false)
    ctx.strokePath()

    // The listened half, top clockwise to bottom (y-down, so clockwise == increasing angle).
    ctx.saveGState()
    ctx.setLineWidth(stroke)
    ctx.setLineCap(.round)
    ctx.addArc(center: center, radius: radius, startAngle: top, endAngle: bottom, clockwise: false)
    ctx.replacePathWithStrokedPath()
    // Drop the round cap at the bottom (lower-left quadrant) so the arc ends
    // square against the mark, while the start keeps its round cap.
    ctx.clip()
    ctx.clip(to: [
        CGRect(x: 0, y: 0, width: 1024, height: center.y),
        CGRect(x: center.x, y: 0, width: 512, height: 1024),
    ])
    switch variant {
    case .light, .dark:
        let arc = CGGradient(
            colorsSpace: space,
            colors: [rgb(0xFFC65C), rgb(0xFF8A3D), rgb(0xFF5A4E)] as CFArray,
            locations: [0, 0.55, 1]
        )!
        ctx.drawLinearGradient(arc, start: CGPoint(x: 512, y: 512 - radius - stroke),
                               end: CGPoint(x: 512, y: 512 + radius + stroke), options: [])
    case .tinted:
        ctx.setFillColor(rgb(0xFFFFFF, 0.82))
        ctx.fill(full)
    }
    ctx.restoreGState()

    // The scrobble mark: where the play counts.
    let markWidth: CGFloat = 62
    let markLength: CGFloat = stroke + 64
    let mark = CGRect(
        x: center.x - markWidth / 2,
        y: center.y + radius - markLength / 2,
        width: markWidth,
        height: markLength
    )
    let markPath = CGPath(roundedRect: mark, cornerWidth: markWidth / 2, cornerHeight: markWidth / 2, transform: nil)
    // Cut a gap around the mark so it reads as its own stroke at small sizes.
    ctx.saveGState()
    ctx.setBlendMode(.clear)
    ctx.addPath(CGPath(roundedRect: mark.insetBy(dx: -16, dy: -16), cornerWidth: markWidth / 2 + 16,
                       cornerHeight: markWidth / 2 + 16, transform: nil))
    ctx.fillPath()
    ctx.restoreGState()
    ctx.endTransparencyLayer()

    ctx.addPath(markPath)
    ctx.setFillColor(rgb(0xFFFFFF))
    ctx.fillPath()

    return ctx.makeImage()!
}

/// Apple's macOS icon shape: close to a superellipse rather than a circular
/// rounded rectangle, which would read as a different, blunter shape.
func squircle(in rect: CGRect) -> CGPath {
    let path = CGMutablePath()
    let exponent = 5.0
    let steps = 720
    for step in 0...steps {
        let t = Double(step) / Double(steps) * 2 * .pi
        let c = cos(t), s = sin(t)
        let x = pow(abs(c), 2 / exponent) * (c < 0 ? -1 : 1)
        let y = pow(abs(s), 2 / exponent) * (s < 0 ? -1 : 1)
        let point = CGPoint(x: rect.midX + CGFloat(x) * rect.width / 2, y: rect.midY + CGFloat(y) * rect.height / 2)
        step == 0 ? path.move(to: point) : path.addLine(to: point)
    }
    path.closeSubpath()
    return path
}

/// macOS draws no mask of its own on asset-catalog icons: the icon carries its
/// shape, the margin around it and its shadow. The 824 body on a 1024 canvas
/// is Apple's grid, so Scrova sits at the same size as other Dock icons.
func renderMac(_ mark: CGImage, pixels: Int) -> CGImage {
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(
        data: nil, width: pixels, height: pixels, bitsPerComponent: 8, bytesPerRow: 0,
        space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    )!
    let scale = CGFloat(pixels) / 1024
    let body = CGRect(x: 100 * scale, y: 100 * scale, width: 824 * scale, height: 824 * scale)
    ctx.interpolationQuality = .high
    // The shadow falls on the whole clipped layer, so the edge stays clean
    // instead of picking up a dark fringe from a separate shadow shape.
    ctx.setShadow(offset: CGSize(width: 0, height: -10 * scale), blur: 20 * scale, color: rgb(0x000000, 0.3))
    ctx.beginTransparencyLayer(auxiliaryInfo: nil)
    ctx.addPath(squircle(in: body))
    ctx.clip()
    ctx.draw(mark, in: body)
    ctx.endTransparencyLayer()
    return ctx.makeImage()!
}

func write(_ image: CGImage, to url: URL) {
    let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(dest, image, nil)
    precondition(CGImageDestinationFinalize(dest))
    print(url.path)
}

if CommandLine.arguments[1] == "--macos" {
    let out = URL(fileURLWithPath: CommandLine.arguments[2])
    let mark = render(.light)
    for points in [16, 32, 128, 256, 512] {
        write(renderMac(mark, pixels: points), to: out.appendingPathComponent("icon_\(points)x\(points).png"))
        write(renderMac(mark, pixels: points * 2), to: out.appendingPathComponent("icon_\(points)x\(points)@2x.png"))
    }
} else {
    let out = URL(fileURLWithPath: CommandLine.arguments[1])
    let names: [Variant: String] = [.light: "AppIcon.png", .dark: "AppIcon-Dark.png", .tinted: "AppIcon-Tinted.png"]
    for variant in Variant.allCases {
        write(render(variant), to: out.appendingPathComponent(names[variant]!))
    }
}
