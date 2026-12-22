// Génère l'icône : swift scripts/make-icon.swift <sortie.png>
import AppKit

let size = 1024
let bitmap = NSBitmapImageRep(
    bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8,
    samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
    bytesPerRow: 0, bitsPerPixel: 0)!
NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)

func color(_ hex: Int) -> NSColor {
    NSColor(red: CGFloat((hex >> 16) & 0xff) / 255, green: CGFloat((hex >> 8) & 0xff) / 255,
            blue: CGFloat(hex & 0xff) / 255, alpha: 1)
}

func rounded(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat, _ r: CGFloat)
    -> NSBezierPath {
    NSBezierPath(roundedRect: NSRect(x: x, y: y, width: w, height: h), xRadius: r, yRadius: r)
}

func shadow(_ blur: CGFloat) {
    let shadow = NSShadow()
    shadow.shadowColor = NSColor.black.withAlphaComponent(0.3)
    shadow.shadowBlurRadius = blur
    shadow.shadowOffset = NSSize(width: 0, height: -blur / 2)
    shadow.set()
}

// Fond : carré arrondi aux proportions des icônes macOS.
let background = rounded(100, 100, 824, 824, 185)
NSGradient(starting: color(0x1E3A8A), ending: color(0x3B82F6))!.draw(in: background, angle: 90)

// Deux disques décalés : la copie.
func drive(_ x: CGFloat, _ y: CGFloat, _ top: Int, _ bottom: Int) {
    let body = rounded(x, y, 460, 270, 52)
    NSGraphicsContext.saveGraphicsState()
    shadow(36)
    color(bottom).setFill()
    body.fill()
    NSGraphicsContext.restoreGraphicsState()
    NSGradient(starting: color(bottom), ending: color(top))!.draw(in: body, angle: 90)
    color(0x64748B).setFill()
    rounded(x + 50, y + 58, 230, 24, 12).fill()
    color(0x22C55E).setFill()
    NSBezierPath(ovalIn: NSRect(x: x + 372, y: y + 48, width: 44, height: 44)).fill()
}
drive(222, 484, 0xDBEAFE, 0xA5C4F3)
drive(342, 260, 0xFFFFFF, 0xCBD5E1)

let data = bitmap.representation(using: .png, properties: [:])!
try data.write(to: URL(fileURLWithPath: CommandLine.arguments[1]))
