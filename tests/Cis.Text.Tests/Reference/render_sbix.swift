// Draws every glyph of Synthetic/sbix.ttf with CoreText, for SbixTests to compare against.
//
// Run from anywhere on macOS after changing sbix.ttf:
//
//     swift tests/Cis.Text.Tests/Reference/render_sbix.swift
//
// sbix is Apple's format and CoreText its reference implementation. Each glyph is drawn at several sizes, at its
// origin in a y-up bitmap, once as the font is and once with the table's "draw outlines" flag set. Each line of
// sbix-coretext.txt gives the mode, size and glyph, then either "none" or the box of the pixels drawn (left, bottom,
// right, top, relative to the origin, y up) and the straight RGBA color at three points inside it, given in eighths of
// the box from its top left: (2, 2) and (6, 2) in the top half's left and right quarters, (4, 5) in the bottom half.

import CoreGraphics
import CoreText
import Foundation

let here = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
let fontPath = here.appendingPathComponent("../Synthetic/sbix.ttf").standardized
let sizes = [20, 40, 64, 100]
let canvas = 400, origin = 150

/// The font's bytes with bit 1 of the sbix flags (draw outlines) set or not.
func fontData(drawOutlines: Bool) -> Data {
    var data = try! Data(contentsOf: fontPath)
    let tableCount = Int(data[4]) << 8 | Int(data[5])
    for i in 0..<tableCount {
        let record = 12 + i * 16
        guard String(bytes: data[record..<record + 4], encoding: .ascii) == "sbix" else { continue }
        let offset = data[record + 8..<record + 12].reduce(0) { $0 << 8 | Int($1) }
        if drawOutlines { data[offset + 3] |= 2 }
        return data
    }
    fatalError("The font has no sbix table.")
}

var lines = ["# Synthetic/sbix.ttf drawn by CoreText on macOS \(ProcessInfo.processInfo.operatingSystemVersionString)"]
for (mode, drawOutlines) in [("bitmaps", false), ("outlines", true)] {
    let descriptor = CTFontManagerCreateFontDescriptorFromData(fontData(drawOutlines: drawOutlines) as CFData)!
    for size in sizes {
        let font = CTFontCreateWithFontDescriptor(descriptor, CGFloat(size), nil)
        for glyphId in 1..<CTFontGetGlyphCount(font) {
            var glyph = CGGlyph(glyphId)
            let context = CGContext(data: nil, width: canvas, height: canvas, bitsPerComponent: 8, bytesPerRow: canvas * 4,
                                    space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
            var position = CGPoint(x: origin, y: origin)
            CTFontDrawGlyphs(font, &glyph, &position, 1, context)
            let pixels = context.data!.assumingMemoryBound(to: UInt8.self)
            // Memory rows run top-down; the bitmap's y axis points up.
            var (left, top, right, bottom) = (Int.max, Int.max, -1, -1)
            for y in 0..<canvas {
                for x in 0..<canvas where pixels[(y * canvas + x) * 4 + 3] > 0 {
                    (left, right, top, bottom) = (min(left, x), max(right, x), min(top, y), max(bottom, y))
                }
            }
            var line = "\(mode) \(size) \(glyphId)"
            if right < 0 {
                lines.append(line + " none")
                continue
            }
            line += " \(left - origin) \(canvas - 1 - bottom - origin) \(right + 1 - origin) \(canvas - top - origin)"
            let (width, height) = (right + 1 - left, bottom + 1 - top)
            for (fx, fy) in [(2, 2), (6, 2), (4, 5)] {
                let p = ((top + height * fy / 8) * canvas + left + width * fx / 8) * 4
                let a = Int(pixels[p + 3])
                let straight = (0..<3).map { a == 0 ? 0 : (Int(pixels[p + $0]) * 255 + a / 2) / a }
                line += " \(straight[0]),\(straight[1]),\(straight[2]),\(a)"
            }
            lines.append(line)
        }
    }
}
let output = here.appendingPathComponent("sbix-coretext.txt")
try! (lines.joined(separator: "\n") + "\n").write(to: output, atomically: true, encoding: .utf8)
print("\(lines.count - 1) lines")
