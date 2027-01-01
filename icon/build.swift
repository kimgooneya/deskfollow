// app.svg에서 app.icns(Mac)와 app.ico(Windows)를 만든다. 실행: swift build.swift
import AppKit

let svg = NSImage(contentsOfFile: "app.svg")!

/// inset만큼 바깥 여백을 잘라 내고 size 크기로 그린다.
func render(_ size: Int, inset: CGFloat) -> CGContext {
    let context = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: size * 4,
                            space: CGColorSpace(name: CGColorSpace.sRGB)!,
                            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    context.interpolationQuality = .high
    let scale = CGFloat(size) / (1024 - 2 * inset)
    NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
    svg.draw(in: NSRect(x: -inset * scale, y: -inset * scale, width: 1024 * scale, height: 1024 * scale))
    return context
}

func png(_ context: CGContext) -> Data {
    NSBitmapImageRep(cgImage: context.makeImage()!).representation(using: .png, properties: [:])!
}

func bytes<T: FixedWidthInteger>(_ value: T) -> Data { withUnsafeBytes(of: value.littleEndian) { Data($0) } }

/// .ico 안의 32비트 비트맵: 머리말, 아래에서 위로 BGRA, 빈 마스크.
func bitmap(_ context: CGContext) -> Data {
    let size = context.width
    let pixels = context.data!.assumingMemoryBound(to: UInt8.self)
    var data = bytes(UInt32(40)) + bytes(Int32(size)) + bytes(Int32(size * 2)) + bytes(UInt16(1)) + bytes(UInt16(32))
    data += Data(count: 24)
    for y in (0..<size).reversed() {
        for x in 0..<size {
            let p = pixels + y * context.bytesPerRow + x * 4
            let alpha = Int(p[3])
            for channel in [2, 1, 0] { data.append(alpha == 0 ? 0 : UInt8(min(255, Int(p[channel]) * 255 / alpha))) }
            data.append(p[3])
        }
    }
    return data + Data(count: (size + 31) / 32 * 4 * size)
}

// Windows: Mac식 여백 없이 꽉 차게
let sizes = [16, 20, 24, 32, 40, 48, 64, 256]
let images = sizes.map { size in size == 256 ? png(render(size, inset: 92)) : bitmap(render(size, inset: 92)) }
var ico = bytes(UInt16(0)) + bytes(UInt16(1)) + bytes(UInt16(sizes.count))
var offset = 6 + 16 * sizes.count
for (size, image) in zip(sizes, images) {
    ico += Data([UInt8(size % 256), UInt8(size % 256), 0, 0]) + bytes(UInt16(1)) + bytes(UInt16(32))
    ico += bytes(UInt32(image.count)) + bytes(UInt32(offset))
    offset += image.count
}
images.forEach { ico += $0 }
try ico.write(to: URL(fileURLWithPath: "app.ico"))

// Mac
let iconset = FileManager.default.temporaryDirectory.appendingPathComponent("app-\(getpid()).iconset")
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)
for size in [16, 32, 128, 256, 512] {
    try png(render(size, inset: 0)).write(to: iconset.appendingPathComponent("icon_\(size)x\(size).png"))
    try png(render(size * 2, inset: 0)).write(to: iconset.appendingPathComponent("icon_\(size)x\(size)@2x.png"))
}
let iconutil = try Process.run(URL(fileURLWithPath: "/usr/bin/iconutil"), arguments: ["-c", "icns", iconset.path, "-o", "app.icns"])
iconutil.waitUntilExit()
try FileManager.default.removeItem(at: iconset)
exit(iconutil.terminationStatus)
