/* The roadboard's service worker (docs/roadboard-plan.md §10.2). Written by the build from road/sw.template.js, with the version and the list of the shell's files.
 * Cache first for the shell, index.html included, so the app starts without waiting for the network; a new version comes through an update
 * the app applies at a calm moment. It never touches /pnmt-road/api: the data is the app's, in local storage, so deleting it is certain. */
const VERSION = '__VERSION__'
const SHELL = 'pnmt-road-shell-' + VERSION
const PRECACHE = __PRECACHE__
// The page under the installed app's start URL: PNMT gives the page only to a link, a device, or the app (§11.5).
const INDEX = '/pnmt-road/?app=1'

self.addEventListener('install', (event) => {
  // No skipWaiting here: the app decides when a new version takes over (§10.5).
  event.waitUntil(caches.open(SHELL).then((cache) => cache.addAll(PRECACHE)))
})

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      for (const key of await caches.keys()) {
        if (key.startsWith('pnmt-road-') && key !== SHELL) await caches.delete(key)
      }
      await self.clients.claim()
    })(),
  )
})

self.addEventListener('message', (event) => {
  if (event.data === 'skip-waiting') self.skipWaiting()
})

self.addEventListener('fetch', (event) => {
  const request = event.request
  if (request.method !== 'GET') return
  const url = new URL(request.url)
  if (url.origin !== self.location.origin || !url.pathname.startsWith('/pnmt-road/')) return
  if (url.pathname.startsWith('/pnmt-road/api/') || url.pathname === '/pnmt-road/sw.js') return
  if (request.mode === 'navigate') {
    event.respondWith(
      caches
        .open(SHELL)
        .then((cache) => cache.match(INDEX))
        .then((cached) => cached ?? fetch(request)),
    )
    return
  }
  event.respondWith(caches.match(request).then((cached) => cached ?? fetch(request)))
})
