import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { fittedSize, isPhoto, photoLimits, preparePhoto } from './runPhoto'

// docs/checklists-plan.md §5.4: a phone's photo made to fit before it goes up.

const MB = 1024 * 1024
const file = (size: number, name: string, type: string, head: number[] = []) => {
  const bytes = new Uint8Array(size)
  bytes.set(head)
  return new File([bytes], name, { type })
}
const jpegWithExif = [0xff, 0xd8, 0xff, 0xe1, 0x00, 0x08, 0x45, 0x78, 0x69, 0x66, 0x00, 0x00, 0xff, 0xda]

describe('the size a photo is drawn at', () => {
  it.each([
    [4032, 3024, 2048, 1536],
    [3024, 4032, 1536, 2048],
    [8000, 1000, 2048, 256],
    [2048, 1000, 2048, 1000],
    [1200, 1600, 1200, 1600],
    [10000, 1, 2048, 1],
  ])('%i × %i is drawn at %i × %i', (width, height, w, h) => {
    expect(fittedSize(width, height)).toEqual({ width: w, height: h })
  })

  it('keeps the longer side within the limit and the proportions', () => {
    for (const [width, height] of [
      [4000, 3000],
      [5472, 3648],
      [4624, 3472],
      [2049, 2049],
    ] as const) {
      const size = fittedSize(width, height)
      expect(Math.max(size.width, size.height)).toBe(photoLimits.maxSide)
      expect(Math.abs(size.width / size.height - width / height)).toBeLessThan(0.01)
    }
  })

  it('knows photos by their type or their name', () => {
    expect(isPhoto(file(1, 'IMG_0001.HEIC', ''))).toBe(true)
    expect(isPhoto(file(1, 'rack', 'image/jpeg'))).toBe(true)
    expect(isPhoto(file(1, 'ups-log.pdf', 'application/pdf'))).toBe(false)
  })
})

describe('preparing a photo', () => {
  let encoded: { type: string; quality: number; width: number; height: number }[]
  let output: (quality: number) => number
  let bitmap: { width: number; height: number }

  beforeEach(() => {
    encoded = []
    output = () => 0.6 * MB
    bitmap = { width: 4032, height: 3024 }
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn(async (_: Blob, options?: { imageOrientation?: string }) => {
        expect(options?.imageOrientation).toBe('from-image')
        return { ...bitmap, close() {} }
      }),
    )
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
      fillRect() {},
      drawImage() {},
      fillStyle: '',
    } as unknown as CanvasRenderingContext2D)
    HTMLCanvasElement.prototype.toBlob = function (this: HTMLCanvasElement, done, type = 'image/png', quality = 1) {
      encoded.push({ type, quality, width: this.width, height: this.height })
      done(new Blob([new Uint8Array(output(quality))], { type }))
    }
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('leaves a small image without metadata as it is', async () => {
    const small = file(300 * 1024, 'screen.png', 'image/png')
    const prepared = await preparePhoto(small)
    expect(prepared.blob).toBe(small)
    expect(prepared.name).toBe('screen.png')
    expect(encoded).toEqual([])
  })

  it('draws a phone’s photo again at 2,048 px as a JPEG at 85 %, so it always fits', async () => {
    const prepared = await preparePhoto(file(5.2 * MB, 'IMG_2041.jpeg', 'image/jpeg', jpegWithExif))
    expect(encoded).toEqual([{ type: 'image/jpeg', quality: 0.85, width: 2048, height: 1536 }])
    expect(prepared.name).toBe('IMG_2041.jpg')
    expect(prepared.blob.size).toBeLessThanOrEqual(photoLimits.maxBytes)
  })

  it('turns a small JPEG with metadata as the camera held it, at its own size', async () => {
    bitmap = { width: 1200, height: 1600 }
    const prepared = await preparePhoto(file(800 * 1024, 'rack.jpg', 'image/jpeg', jpegWithExif))
    expect(encoded).toEqual([{ type: 'image/jpeg', quality: 0.85, width: 1200, height: 1600 }])
    expect(prepared.name).toBe('rack.jpg')
  })

  it('writes it at a lower quality while it is still too large', async () => {
    output = (quality) => (quality > 0.6 ? 2.5 * MB : 1.4 * MB)
    await preparePhoto(file(9 * MB, 'noise.png', 'image/png'))
    expect(encoded.map((e) => e.quality)).toEqual([0.85, 0.7, 0.55])
  })

  it('says so when the browser can’t read a HEIC photo', async () => {
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn(async () => {
        throw new DOMException('The source image could not be decoded.', 'InvalidStateError')
      }),
    )
    await expect(preparePhoto(file(3 * MB, 'IMG_0007.HEIC', 'image/heic'))).rejects.toThrow(
      /IMG_0007\.HEIC is a HEIC photo, which this browser can’t read\. Set the camera to JPEG/,
    )
    await expect(preparePhoto(file(3 * MB, 'scan.tiff', 'image/tiff'))).rejects.toThrow(
      /an image this browser can’t read/,
    )
  })

  it('refuses one too large where the browser can’t draw it', async () => {
    vi.stubGlobal('createImageBitmap', undefined)
    await expect(preparePhoto(file(3 * MB, 'big.jpg', 'image/jpeg'))).rejects.toThrow(/3 MB, more than PNMT takes/)
    const fits = file(MB, 'ok.jpg', 'image/jpeg', jpegWithExif)
    expect((await preparePhoto(fits)).blob).toBe(fits)
  })
})
