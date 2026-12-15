/**
 * Joy (the review's wish, 2026-12-14): after a change, one time in two, a full unicorn gallops across the screen, from the lower left to the
 * upper right at a shallow angle (about 25°), with a big rainbow mane and tail and rainbow glitter falling behind it. Never over a person
 * who asked for less motion, never in the way: it ignores the pointer and leaves by itself.
 */

const rainbow = ['#e40303', '#ff8c00', '#ffed00', '#008026', '#24408e', '#732982']

/** A rainbow ribbon of hair: six strands of one path, each moved a little outward. */
function ribbon(d: string, width: number, dx: number, dy: number): string {
  return rainbow
    .map(
      (c, i) =>
        `<path d="${d}" transform="translate(${(i * dx).toFixed(1)} ${(i * dy).toFixed(1)})" fill="none" stroke="${c}" stroke-width="${width}" stroke-linecap="round" stroke-linejoin="round" />`,
    )
    .join('')
}

/** A leg in a gallop: a lavender outline, a white limb, a golden hoof; it swings about its hip. */
function leg(points: string, hip: string, hoof: [number, number], cls: string): string {
  return `<g class="leg ${cls}" style="transform-origin:${hip}">
    <polyline points="${points}" fill="none" stroke="#cdb4f0" stroke-width="15" stroke-linecap="round" stroke-linejoin="round"/>
    <polyline points="${points}" fill="none" stroke="#ffffff" stroke-width="10" stroke-linecap="round" stroke-linejoin="round"/>
    <ellipse cx="${hoof[0]}" cy="${hoof[1]}" rx="7.5" ry="5" fill="#f2c14e" stroke="#b8862b" stroke-width="1.5"/>
  </g>`
}

/** The unicorn, facing right, 300 × 200: a white horse, golden horn and hooves, a big rainbow mane and tail. */
export function unicornSvg(): string {
  const body =
    'M88 82 C110 70 150 74 172 72 C182 60 190 44 200 32 C206 24 216 20 228 24 C244 30 258 42 264 52 C268 58 264 66 254 66 ' +
    'C244 66 236 62 228 60 C220 72 214 86 206 98 C204 110 200 120 190 124 C160 130 130 130 104 124 C86 122 76 112 78 98 C79 90 82 85 88 82 Z'
  const mane = ribbon('M214 22 C196 12 180 24 176 40 C172 56 160 64 146 72 C136 78 128 88 118 92', 7, -3, -2.2)
  const locks =
    ribbon('M196 30 C184 20 168 18 160 26', 3.5, -1.6, -1.4) +
    ribbon('M182 52 C168 46 152 48 144 58', 3.5, -1.6, -1.4) +
    ribbon('M164 66 C150 64 136 70 132 80', 3.5, -1.6, -1.2)
  const forelock = ribbon('M220 22 C230 14 240 18 238 30', 3.2, 1.2, 0.6)
  const tail =
    ribbon('M84 90 C62 70 32 76 26 102 C20 128 40 142 14 162', 7, 0, 4.2) +
    ribbon('M82 100 C66 98 52 112 54 130 C56 146 44 156 34 166', 4, -1.2, 3)
  return `<svg viewBox="-6 -24 300 210" xmlns="http://www.w3.org/2000/svg">
  <defs>
    <linearGradient id="road-unicorn-horn" x1="0" y1="1" x2="1" y2="0">
      <stop offset="0" stop-color="#f6d365"/><stop offset="0.5" stop-color="#fff6c2"/><stop offset="1" stop-color="#f2a93b"/>
    </linearGradient>
    <radialGradient id="road-unicorn-body" cx="0.42" cy="0.32" r="0.8">
      <stop offset="0" stop-color="#ffffff"/><stop offset="0.7" stop-color="#fbf7ff"/><stop offset="1" stop-color="#ece0ff"/>
    </radialGradient>
  </defs>
  <g class="tail">${tail}</g>
  <g class="mane">${mane}</g>
  ${leg('116,120 118,146 110,170', '116px 120px', [110, 172], 'back-far')}
  ${leg('176,120 190,144 198,168', '176px 120px', [199, 171], 'front-far')}
  <path d="${body}" fill="url(#road-unicorn-body)" stroke="#cdb4f0" stroke-width="3" stroke-linejoin="round"/>
  <ellipse cx="128" cy="92" rx="26" ry="9" fill="#ffffff" opacity="0.85"/>
  <g class="mane locks">${locks}</g>
  <path d="M211 26 L205 6 L221 21 Z" fill="#ffffff" stroke="#cdb4f0" stroke-width="2.5" stroke-linejoin="round"/>
  <path d="M209 22 L207 12 L215 20 Z" fill="#ffc6e0"/>
  <path d="M226 22 L252 -18 L236 26 Z" fill="url(#road-unicorn-horn)" stroke="#b8862b" stroke-width="1.6" stroke-linejoin="round"/>
  <path d="M229 15 L241 10 M233 6 L245 1 M237 -3 L248 -8" stroke="#b8862b" stroke-width="1.6" stroke-linecap="round"/>
  <g class="forelock">${forelock}</g>
  <ellipse cx="238" cy="40" rx="5.2" ry="6.4" fill="#2b1d4a"/>
  <circle cx="240" cy="37.5" r="2" fill="#ffffff"/>
  <circle cx="236.5" cy="42.5" r="1" fill="#ffffff"/>
  <path d="M232 33 l-3 -4 M236 31.5 l-1.5 -4.5 M240.5 31.8 l0.5 -4.6" stroke="#2b1d4a" stroke-width="1.6" stroke-linecap="round"/>
  <ellipse cx="246" cy="53" rx="7" ry="4" fill="#ffb3d1" opacity="0.75"/>
  <circle cx="258" cy="57" r="1.8" fill="#a98bc4"/>
  <path d="M250 63 q5 3 10 0" stroke="#a98bc4" stroke-width="1.6" fill="none" stroke-linecap="round"/>
  ${leg('104,118 90,138 68,146', '104px 118px', [66, 147], 'back-near')}
  ${leg('186,116 208,132 232,134', '186px 116px', [234, 134], 'front-near')}
</svg>`
}

/** One glitter speck: a four-pointed star or a dot, in a rainbow colour, where the unicorn just was. */
function speck(x: number, y: number, random: () => number): HTMLElement {
  const g = document.createElement('span')
  g.className = random() < 0.6 ? 'road-glitter star' : 'road-glitter'
  const size = 5 + random() * 9
  g.style.left = `${x + (random() - 0.5) * 40}px`
  g.style.top = `${y + (random() - 0.5) * 36}px`
  g.style.width = `${size}px`
  g.style.height = `${size}px`
  g.style.background = rainbow[Math.floor(random() * rainbow.length)]!
  g.style.setProperty('--drift', `${20 + random() * 50}px`)
  g.addEventListener('animationend', () => g.remove())
  setTimeout(() => g.remove(), 2000)
  return g
}

/** Gallops once, with a chance; true when it ran. */
export function maybeUnicorn(chance = 0.5, random = Math.random): boolean {
  if (random() >= chance) return false
  if (typeof window === 'undefined' || window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return false
  // One at a time: two changes in a row don't send a herd.
  if (document.querySelector('.road-unicorn')) return false
  const width = Math.min(Math.max(window.innerWidth * 0.6, 240), 420)
  const height = width * (210 / 300)
  const unicorn = document.createElement('div')
  unicorn.className = 'road-unicorn'
  unicorn.setAttribute('aria-hidden', 'true')
  unicorn.style.width = `${width}px`
  unicorn.style.height = `${height}px`
  unicorn.innerHTML = unicornSvg()
  document.body.appendChild(unicorn)

  // From below the left edge to past the top right, rising about 25° (tan 25° ≈ 0.47).
  const startX = -width
  const endX = window.innerWidth + width * 0.2
  const rise = (endX - startX) * 0.47
  const startY = Math.min(window.innerHeight * (0.7 + random() * 0.15), window.innerHeight - height * 0.4)
  const endY = startY - rise
  const duration = 2800
  const started = performance.now()
  let lastSpeck = 0
  const frame = (now: number) => {
    const t = Math.min(1, (now - started) / duration)
    const x = startX + (endX - startX) * t
    const y = startY + (endY - startY) * t
    unicorn.style.transform = `translate(${x}px, ${y}px) rotate(-14deg)`
    if (now - lastSpeck > 28) {
      lastSpeck = now
      for (let i = 0; i < 3; i++) document.body.appendChild(speck(x + width * 0.12, y + height * 0.55, random))
    }
    if (t < 1) requestAnimationFrame(frame)
    else unicorn.remove()
  }
  requestAnimationFrame(frame)
  setTimeout(() => unicorn.remove(), duration + 1000)
  return true
}
