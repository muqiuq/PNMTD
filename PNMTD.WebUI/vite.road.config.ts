import { defineConfig, type Plugin } from 'vite'
import vue from '@vitejs/plugin-vue'
import { readdirSync, readFileSync } from 'node:fs'
import { fileURLToPath, URL } from 'node:url'
import { gzipSync } from 'node:zlib'

// The roadboard app (docs/roadboard-plan.md §4.3): the third build of PNMTD.WebUI, served by PNMT under /pnmt-road/ (RoadboardHosting.cs).
// It shares src/ with the admin UI, but the lint rule keeps the admin's client, stores, router and views out of src/roadboard and
// src/road-app. __ROAD_VERSION__ is the release, which the view's appVersion is compared with (§10.5).

/** The bundle's check, run by every build: nothing of the admin UI or its heavy libraries, and at most 150 kB of gzipped JavaScript. */
function bundleGuard(): Plugin {
  const forbidden = [
    /\/src\/(views|stores|router|layouts)\//,
    /\/src\/api\/(client|resources|queries)/,
    /\/src\/(boards|board-app)\//,
    /node_modules\/(primevue|@primeuix|monaco-editor|mermaid|@milkdown|highlight\.js|@tanstack|pinia|vue-router)\//,
  ]
  return {
    name: 'pnmt-road-bundle-guard',
    apply: 'build',
    generateBundle(_, bundle) {
      let gzipped = 0
      for (const chunk of Object.values(bundle)) {
        if (chunk.type !== 'chunk') continue
        const ids = (chunk as { moduleIds?: string[] }).moduleIds ?? Object.keys(chunk.modules ?? {})
        const wrong = ids.find((id) => forbidden.some((f) => f.test(id.replaceAll('\\', '/'))))
        if (wrong) this.error(`The roadboard must not bundle ${wrong} (docs/roadboard-plan.md §4.3).`)
        gzipped += gzipSync(chunk.code).length
      }
      if (gzipped > 150 * 1024)
        this.error(`The roadboard's JavaScript is ${Math.round(gzipped / 1024)} kB gzipped: over 150 kB.`)
    },
  }
}

/**
 * sw.js (§10.2): road/sw.template.js with the version and the list of everything the shell needs, so that each build changes the file
 * and the phones find the update.
 */
function serviceWorker(version: string): Plugin {
  const base = '/pnmt-road/'
  return {
    name: 'pnmt-road-service-worker',
    apply: 'build',
    generateBundle(_, bundle) {
      const files = Object.values(bundle)
        .map((item) => item.fileName)
        .filter((name) => !name.endsWith('.map') && !name.startsWith('.vite/'))
        .map((name) => base + name)
      const icons = readdirSync(fileURLToPath(new URL('./road/public/icons', import.meta.url))).map(
        (f) => `${base}icons/${f}`,
      )
      // The page itself under the app's start URL (PNMT answers 404 for it otherwise); not index.html, which the bundle also lists.
      const precache = [
        ...new Set([`${base}?app=1`, `${base}manifest.webmanifest`, ...icons, ...files.filter((f) => f !== `${base}index.html`)]),
      ]
      const template = readFileSync(fileURLToPath(new URL('./road/sw.template.js', import.meta.url)), 'utf8')
      this.emitFile({
        type: 'asset',
        fileName: 'sw.js',
        source: template
          .replace("const VERSION = '__VERSION__'", `const VERSION = ${JSON.stringify(`${version}-${Date.now().toString(36)}`)}`)
          .replace('const PRECACHE = __PRECACHE__', `const PRECACHE = ${JSON.stringify(precache)}`),
      })
    },
  }
}

const version = (JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')) as { version: string })
  .version
const api = process.env.PNMTD_API_URL ?? 'http://localhost:7327'

export default defineConfig(({ command }) => ({
  // road/index.html is its page: a root of its own, as the board app's.
  root: fileURLToPath(new URL('./road', import.meta.url)),
  base: '/pnmt-road/',
  plugins: [vue(), bundleGuard(), serviceWorker(version)],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  define: { __ROAD_VERSION__: JSON.stringify(command === 'serve' ? 'dev' : version) },
  publicDir: fileURLToPath(new URL('./road/public', import.meta.url)),
  server: {
    host: true,
    port: 5175,
    strictPort: true,
    proxy: { '/pnmt-road/api': { target: api, changeOrigin: false, secure: false } },
  },
  build: {
    outDir: fileURLToPath(new URL('./dist-road', import.meta.url)),
    emptyOutDir: true,
    assetsDir: 'assets',
    sourcemap: false,
    manifest: true,
    // No data: URIs: the CSP allows fonts and scripts from 'self' only.
    assetsInlineLimit: 0,
  },
}))
