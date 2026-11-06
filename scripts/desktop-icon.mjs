// Builds the desktop app's icon (src/host/Companion.Desktop/Companion.ico) from the web app's PNG icons
// (scripts/icons.mjs renders those), so Windows and the iPhone show the same mark. Windows accepts PNG
// images inside an .ico; it scales them for the taskbar, Explorer and the notification area.
// Usage: node scripts/desktop-icon.mjs
import { readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { root } from './dotnet.mjs'

const sources = [join(root, 'src/web/public/icon-192.png'), join(root, 'src/web/public/icon-512.png')]
const images = sources.map((file) => {
  const png = readFileSync(file)
  if (png.readUInt32BE(0) !== 0x89504e47) throw new Error(`${file} is not a PNG`)
  return { png, width: png.readUInt32BE(16), height: png.readUInt32BE(20) }
})

const header = Buffer.alloc(6)
header.writeUInt16LE(0, 0) // Reserved.
header.writeUInt16LE(1, 2) // Type: icon.
header.writeUInt16LE(images.length, 4)
let offset = 6 + 16 * images.length
const entries = images.map(({ png, width, height }) => {
  const entry = Buffer.alloc(16)
  entry.writeUInt8(width >= 256 ? 0 : width, 0) // 0 means 256 or more.
  entry.writeUInt8(height >= 256 ? 0 : height, 1)
  entry.writeUInt16LE(1, 4) // Color planes.
  entry.writeUInt16LE(32, 6) // Bits per pixel.
  entry.writeUInt32LE(png.length, 8)
  entry.writeUInt32LE(offset, 12)
  offset += png.length
  return entry
})

const out = join(root, 'src/host/Companion.Desktop/Companion.ico')
writeFileSync(out, Buffer.concat([header, ...entries, ...images.map((i) => i.png)]))
console.log(`wrote ${out} (${images.map((i) => `${i.width}px`).join(', ')})`)
