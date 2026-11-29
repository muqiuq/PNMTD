import { encode, imageTypes, jpegHasMetadata, limits } from '@/components/markdown/useUpload'
import { fileSize } from '@/components/markdown/files'

/**
 * A run's photo as it goes up (docs/checklists-plan.md §5.4), from a phone in the server room: the camera's full size is often larger than
 * PNMT takes (KnowledgeBase:MaxImageBytes, 2 MB), so the browser draws it again, at most 2,048 px on its longer side, as a JPEG at 85 %
 * (a 12 MP photo comes to well under 1 MB), turned as the camera held it (its EXIF orientation) and without its metadata, the location
 * included. A small image without metadata goes as it is. One the browser can't read (HEIC on most browsers but Safari) is refused, saying
 * so. The server checks and strips everything again.
 */

export const photoLimits = {
  /** The longer side a run's photo is drawn at. */
  maxSide: 2048,
  /** The JPEG's quality, then lower ones while it is still too large. */
  qualities: [0.85, 0.7, 0.55],
  /** PNMT's largest image (KnowledgeBase:MaxImageBytes). */
  maxBytes: limits.image,
}

/** The size a photo is drawn at: its proportions kept, the longer side at most <code>maxSide</code>; as it is when it fits. */
export function fittedSize(
  width: number,
  height: number,
  maxSide = photoLimits.maxSide,
): { width: number; height: number } {
  const longer = Math.max(width, height)
  if (longer <= maxSide || longer <= 0) return { width, height }
  const scale = maxSide / longer
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) }
}

/** Whether a file is one for the photo's drawing: an image by its type or its name (a phone's HEIC included), not a PDF or a log. */
export function isPhoto(file: File): boolean {
  return file.type.toLowerCase().startsWith('image/') || /\.(jpe?g|png|gif|webp|heic|heif|avif)$/i.test(file.name)
}

function jpegName(name: string): string {
  const dot = name.lastIndexOf('.')
  return `${dot > 0 ? name.slice(0, dot) : name || 'photo'}.jpg`
}

/**
 * The photo to upload: as it is when PNMT shows its type, it fits and has no metadata to drop; else drawn again (see above). Throws an
 * Error whose message says what to do when the browser can't read it or can't make it small enough.
 */
export async function preparePhoto(file: File): Promise<{ blob: Blob; name: string }> {
  const name = file.name || 'photo.jpg'
  const type = file.type.toLowerCase()
  const shown = imageTypes.includes(type)
  if (shown && file.size <= photoLimits.maxBytes && !(type === 'image/jpeg' && (await jpegHasMetadata(file)))) {
    return { blob: file, name }
  }
  if (typeof createImageBitmap !== 'function') {
    if (shown && file.size <= photoLimits.maxBytes) return { blob: file, name }
    throw new Error(`${name} is ${fileSize(file.size)}, more than PNMT takes, and this browser can’t make it smaller.`)
  }
  let bitmap: ImageBitmap
  try {
    bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' })
  } catch {
    const heic = /heic|heif/i.test(type) || /\.(heic|heif)$/i.test(name)
    throw new Error(
      heic
        ? `${name} is a HEIC photo, which this browser can’t read. Set the camera to JPEG (on an iPhone: Settings → Camera → Formats → Most Compatible), or upload it from Safari.`
        : `${name} is an image this browser can’t read. Take it again as a JPEG or PNG.`,
    )
  }
  try {
    const size = fittedSize(bitmap.width, bitmap.height)
    for (const quality of photoLimits.qualities) {
      const blob = await encode(bitmap, size.width, size.height, 'image/jpeg', quality)
      if (!blob) break
      if (blob.size <= photoLimits.maxBytes) return { blob, name: jpegName(name) }
    }
  } finally {
    bitmap.close?.()
  }
  // No canvas to draw on: one that fits goes as it is (the server strips its metadata).
  if (shown && file.size <= photoLimits.maxBytes) return { blob: file, name }
  throw new Error(`${name} couldn’t be made smaller than ${fileSize(photoLimits.maxBytes)} in this browser.`)
}
