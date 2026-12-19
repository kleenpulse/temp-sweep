// Draws the TempSweep icon (a broom on a violet tile) and writes app/TempSweep.ico.
// Pure Bun: the shapes are rasterised here with supersampling, no image library needed.
//   bun icon.ts                   writes app/TempSweep.ico
//   bun icon.ts --preview DIR     also writes DIR/icon-preview.png to check how the sizes read
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { deflateSync } from "node:zlib";

const SIZES = [16, 20, 24, 32, 40, 48, 64, 256];

type Color = [number, number, number];
const TILE_TOP: Color = [139, 92, 246];
const TILE_BOTTOM: Color = [76, 29, 149];
const WHITE: Color = [255, 255, 255];
const BAND: Color = [196, 181, 253];

const mix = (a: Color, b: Color, t: number): Color => [
  a[0] + (b[0] - a[0]) * t,
  a[1] + (b[1] - a[1]) * t,
  a[2] + (b[2] - a[2]) * t,
];

// Broom: handle from the top right, bristles fanning out toward the bottom left.
const HANDLE_TOP = { x: 0.76, y: 0.2 };
const BRISTLE_END = { x: 0.31, y: 0.7 };
const LENGTH = Math.hypot(BRISTLE_END.x - HANDLE_TOP.x, BRISTLE_END.y - HANDLE_TOP.y);
const AXIS = { x: (BRISTLE_END.x - HANDLE_TOP.x) / LENGTH, y: (BRISTLE_END.y - HANDLE_TOP.y) / LENGTH };
const HEAD_START = LENGTH * 0.44;

function inTile(x: number, y: number): boolean {
  const radius = 0.2;
  const half = 0.46 - radius;
  const qx = Math.abs(x - 0.5) - half;
  const qy = Math.abs(y - 0.5) - half;
  const outside = Math.hypot(Math.max(qx, 0), Math.max(qy, 0));
  return outside + Math.min(Math.max(qx, qy), 0) - radius <= 0;
}

function inSparkle(x: number, y: number, cx: number, cy: number, r: number): boolean {
  const dx = Math.abs(x - cx) / r;
  const dy = Math.abs(y - cy) / r;
  return dx ** 0.6 + dy ** 0.6 <= 1;
}

/** Colour of the design at a point in the unit square, or null where it is transparent. */
function sample(x: number, y: number, detailed: boolean): Color | null {
  if (!inTile(x, y)) return null;
  const tile = mix(TILE_TOP, TILE_BOTTOM, (x + y) / 2);

  const px = x - HANDLE_TOP.x;
  const py = y - HANDLE_TOP.y;
  const along = px * AXIS.x + py * AXIS.y;
  const across = -px * AXIS.y + py * AXIS.x;

  if (along >= HEAD_START && along <= LENGTH) {
    const t = (along - HEAD_START) / (LENGTH - HEAD_START);
    const halfWidth = 0.085 + (0.19 - 0.085) * t;
    if (Math.abs(across) <= halfWidth) {
      if (t <= 0.17) return BAND;
      // Slits between the bristles only help when there are pixels to spare.
      if (detailed && t >= 0.4 && Math.abs(Math.abs(across) - halfWidth * 0.36) <= 0.011) return tile;
      return WHITE;
    }
  }

  const clamped = Math.max(0, Math.min(HEAD_START, along));
  const hx = px - AXIS.x * clamped;
  const hy = py - AXIS.y * clamped;
  if (Math.hypot(hx, hy) <= 0.037) return WHITE;

  if (inSparkle(x, y, 0.27, 0.28, 0.125)) return WHITE;
  if (inSparkle(x, y, 0.74, 0.73, 0.08)) return WHITE;
  return tile;
}

/** Straight-alpha RGBA pixels, top row first. */
function render(size: number): Uint8Array {
  const grid = size >= 128 ? 4 : 8;
  const detailed = size >= 48;
  const out = new Uint8Array(size * size * 4);
  for (let py = 0; py < size; py++) {
    for (let px = 0; px < size; px++) {
      let r = 0, g = 0, b = 0, hits = 0;
      for (let sy = 0; sy < grid; sy++) {
        for (let sx = 0; sx < grid; sx++) {
          const c = sample((px + (sx + 0.5) / grid) / size, (py + (sy + 0.5) / grid) / size, detailed);
          if (!c) continue;
          r += c[0]; g += c[1]; b += c[2]; hits++;
        }
      }
      const i = (py * size + px) * 4;
      if (hits > 0) {
        out[i] = Math.round(r / hits);
        out[i + 1] = Math.round(g / hits);
        out[i + 2] = Math.round(b / hits);
        out[i + 3] = Math.round((hits / (grid * grid)) * 255);
      }
    }
  }
  return out;
}

function png(width: number, height: number, rgba: Uint8Array): Buffer {
  const chunk = (type: string, data: Buffer): Buffer => {
    const body = Buffer.concat([Buffer.from(type, "ascii"), data]);
    const head = Buffer.alloc(4);
    head.writeUInt32BE(data.length);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(Bun.hash.crc32(body) >>> 0);
    return Buffer.concat([head, body, crc]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8; // bit depth
  header[9] = 6; // RGBA
  const raw = Buffer.alloc(height * (width * 4 + 1));
  for (let y = 0; y < height; y++) {
    const row = y * (width * 4 + 1);
    raw[row] = 0;
    raw.set(rgba.subarray(y * width * 4, (y + 1) * width * 4), row + 1);
  }
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk("IHDR", header),
    chunk("IDAT", deflateSync(raw, { level: 9 })),
    chunk("IEND", Buffer.alloc(0)),
  ]);
}

/** Classic icon image: 32-bit bottom-up bitmap followed by a 1-bit mask. */
function bitmapEntry(size: number, rgba: Uint8Array): Buffer {
  const header = Buffer.alloc(40);
  header.writeUInt32LE(40, 0);
  header.writeInt32LE(size, 4);
  header.writeInt32LE(size * 2, 8); // colour rows plus mask rows
  header.writeUInt16LE(1, 12);
  header.writeUInt16LE(32, 14);
  const pixels = Buffer.alloc(size * size * 4);
  const maskStride = Math.ceil(size / 32) * 4;
  const mask = Buffer.alloc(maskStride * size);
  for (let y = 0; y < size; y++) {
    const flipped = size - 1 - y;
    for (let x = 0; x < size; x++) {
      const s = (y * size + x) * 4;
      const d = (flipped * size + x) * 4;
      pixels[d] = rgba[s + 2]!;
      pixels[d + 1] = rgba[s + 1]!;
      pixels[d + 2] = rgba[s]!;
      pixels[d + 3] = rgba[s + 3]!;
      if (rgba[s + 3] === 0) {
        const m = flipped * maskStride + (x >> 3);
        mask[m] = mask[m]! | (0x80 >> (x & 7));
      }
    }
  }
  return Buffer.concat([header, pixels, mask]);
}

function ico(images: { size: number; data: Buffer }[]): Buffer {
  const directory = Buffer.alloc(6 + images.length * 16);
  directory.writeUInt16LE(1, 2);
  directory.writeUInt16LE(images.length, 4);
  let offset = directory.length;
  images.forEach((image, i) => {
    const at = 6 + i * 16;
    directory[at] = image.size >= 256 ? 0 : image.size;
    directory[at + 1] = image.size >= 256 ? 0 : image.size;
    directory.writeUInt16LE(1, at + 4);
    directory.writeUInt16LE(32, at + 6);
    directory.writeUInt32LE(image.data.length, at + 8);
    directory.writeUInt32LE(offset, at + 12);
    offset += image.data.length;
  });
  return Buffer.concat([directory, ...images.map((image) => image.data)]);
}

/** One sheet with the large icon and the small sizes enlarged, on a dark and a light strip. */
function previewSheet(rendered: Map<number, Uint8Array>): Buffer {
  const tiles = [
    { size: 256, zoom: 1 },
    { size: 48, zoom: 4 },
    { size: 32, zoom: 4 },
    { size: 16, zoom: 8 },
    { size: 32, zoom: 1 },
    { size: 16, zoom: 1 },
  ];
  const gap = 24;
  const rowHeight = 256 + gap * 2;
  const width = tiles.reduce((sum, t) => sum + t.size * t.zoom + gap, gap);
  const sheet = new Uint8Array(width * rowHeight * 2 * 4);
  const backgrounds: Color[] = [[32, 32, 32], [243, 243, 243]];
  backgrounds.forEach((background, row) => {
    for (let y = 0; y < rowHeight; y++) {
      for (let x = 0; x < width; x++) {
        const i = ((row * rowHeight + y) * width + x) * 4;
        sheet[i] = background[0]; sheet[i + 1] = background[1]; sheet[i + 2] = background[2]; sheet[i + 3] = 255;
      }
    }
    let left = gap;
    for (const tile of tiles) {
      const source = rendered.get(tile.size)!;
      const span = tile.size * tile.zoom;
      for (let y = 0; y < span; y++) {
        for (let x = 0; x < span; x++) {
          const s = (Math.floor(y / tile.zoom) * tile.size + Math.floor(x / tile.zoom)) * 4;
          const alpha = source[s + 3]! / 255;
          const i = ((row * rowHeight + gap + y) * width + left + x) * 4;
          for (let c = 0; c < 3; c++) sheet[i + c] = Math.round(source[s + c]! * alpha + background[c]! * (1 - alpha));
        }
      }
      left += span + gap;
    }
  });
  return png(width, rowHeight * 2, sheet);
}

const rendered = new Map<number, Uint8Array>();
for (const size of SIZES) rendered.set(size, render(size));

const images = SIZES.map((size) => ({
  size,
  // 256 px is stored as PNG, as Windows expects; smaller sizes stay classic bitmaps.
  data: size >= 256 ? png(size, size, rendered.get(size)!) : bitmapEntry(size, rendered.get(size)!),
}));
const target = join(import.meta.dir, "app", "TempSweep.ico");
writeFileSync(target, ico(images));
console.log(`Wrote ${target} (${SIZES.join(", ")} px)`);

const previewFlag = process.argv.indexOf("--preview");
if (previewFlag >= 0 && process.argv[previewFlag + 1]) {
  const dir = process.argv[previewFlag + 1]!;
  mkdirSync(dir, { recursive: true });
  const file = join(dir, "icon-preview.png");
  writeFileSync(file, previewSheet(rendered));
  console.log(`Wrote ${file}`);
}
