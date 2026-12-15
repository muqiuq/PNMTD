<script setup lang="ts">
import { computed } from 'vue'

/** The documentation of the roadboard (docs/roadboard-plan.md): PNMT on the phone, at /pnmt-road/. */
const props = defineProps<{ search: string }>()
const text =
  'roadboard road phone smartphone mobile app pwa install home screen pnmt-road link qr code connect device devices remove disconnect ' +
  'errors warnings zabbix redmine status line cookie plan availability notes own column lock pin fingerprint face biometrics ' +
  'offline no connection update updates info settings safe links scanner preview reverse proxy'
const show = computed(() => {
  const q = props.search.trim().toLowerCase()
  return !q || text.toLowerCase().includes(q)
})
</script>

<template>
  <section v-if="show" class="panel" aria-labelledby="road-docs-title">
    <div id="road-docs-title" class="panel-header">Roadboard</div>
    <div class="panel-body prose">
      <p>
        <strong>The roadboard is PNMT on your phone</strong>, at <code>https://pnmt.example.com/pnmt-road/</code>: the
        number of errors and warnings, Zabbix's open problems, Redmine's counts, one status line, and the availability
        plan. Numbers only, never details. It is set up under <em>Admin → Roadboard</em>.
      </p>
      <ul>
        <li>
          <strong>Connecting a phone.</strong> Under <em>Your account → Security → Roadboard devices</em>,
          <em>Connect a device</em> makes a link that works once, with a QR code. Open it on the phone (or scan the
          code) and tap <em>Connect this device</em>. Opening the link alone connects nothing, so mail scanners and chat
          previews can't use it up. On an iPhone, to use it as an app: open <code>/pnmt-road/</code> in Safari,
          <em>Share → Add to Home Screen</em>, open the app, and paste the link there.
        </li>
        <li>
          <strong>After that, <code>/pnmt-road/</code> is all the phone needs.</strong> Each person has up to five
          devices (a setting in <code>.env</code>), each removable on the account page, on another of their phones, or
          by an admin. A removed phone logs out and deletes all its data the next time it reaches PNMT.
        </li>
        <li>
          <strong>What it shows</strong> follows the roadboard's settings and your rights: errors and warnings need
          <em>Monitoring: View</em>, Zabbix <em>Zabbix: View</em>, Redmine <em>Redmine: View</em>. The status line shows
          only while someone (or Cookie) has set one. Off until an admin switches them on:
          <em>Hosts with errors</em> (as on the dashboard, with <em>Monitoring: View</em>),
          <em>Cookie and Seraph</em> (their summary line), and up to five texts in Markdown, written with the knowledge
          base's editor.
        </li>
        <li>
          <strong>A message to a board.</strong> When the roadboard allows it (<em>Admin → Roadboard → Settings</em>),
          people with <em>Boards: Message</em> see <em>✉ Message to a board</em> under the status page: the allowed
          boards, kinds and minutes, and their own open messages to withdraw. Sending needs a connection.
        </li>
        <li>
          <strong>The plan</strong> shows <em>Mine</em>, one's own days with notes or a comment marked 🗨, and
          <em>Team</em>, the admin's plan table read-only: the responsible, the fallback, the comment, the notes, the
          counts and the people, one's own column first and staying in place while the table scrolls sideways. Whether
          <em>Team</em> shows the others' days is a setting (on by default). Everyone in the plan sets their own days
          (back to 14 days ago, a setting) and writes their own notes, if the roadboard allows it.
        </li>
        <li>
          <strong>Without a connection</strong> the app never waits: it shows the last data and a bar,
          <em>No connection</em>, and tries again by itself. Data older than 30 days (a setting) is deleted.
        </li>
        <li>
          <strong>Updates</strong> install themselves at a calm moment; <em>Info &amp; settings</em> has
          <em>Check for updates</em> and <em>Update now</em>, the versions, the connection, the device, and
          <em>Disconnect this device</em>.
        </li>
        <li>
          <strong>The app lock:</strong> a 4-digit PIN, or the PIN and the phone's fingerprint or face, set under
          <em>Info &amp; settings → App lock</em>, with <em>Lock now</em> there too; the admin can require one. It locks
          when the app opens and after a while in the background. Ten wrong PINs disconnect the device. It guards a
          phone someone else holds unlocked; it doesn't stop someone with developer tools on an unlocked phone from
          reading the stored numbers, so remove a lost phone.
        </li>
        <li>
          <strong>Behind a reverse proxy,</strong> pass <code>/pnmt-road/</code> (all of it). The admin UI can stay
          internal.
        </li>
      </ul>
    </div>
  </section>
</template>
