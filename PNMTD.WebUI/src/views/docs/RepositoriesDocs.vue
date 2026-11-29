<script setup lang="ts">
import { computed } from 'vue'
import { useSession } from '@/stores/session'

/**
 * The documentation of git repositories (docs/git-repositories-plan.md): adding one over SSH or HTTPS, the git service and its volume,
 * fetching, the browser, linked pages, the rights and the alarms. Only while the git service is configured: off, the feature isn't
 * documented in the app.
 */
const props = defineProps<{ search: string }>()
const session = useSession()
const text =
  'git repositories repository ssh https deploy key key pair public key fingerprint host key known hosts trust token password ' +
  'basic auth certificate verification skip self-signed fetch fetch now interval every 24 hours automatically branch storage ' +
  'volume free space pnmtd-git git service browse browser readme markdown linked page linked pages create page link to a page unlink ' +
  'edit details title first heading front matter read-only from_repository images relative links 431 432 repositories__servicekey ' +
  'pnmtd_git_key init.sh --repositories backup git-secrets.tar.gz'
const show = computed(() => {
  if (!session.info?.repositories) return false
  const q = props.search.trim().toLowerCase()
  return !q || text.includes(q)
})
</script>

<template>
  <section v-if="show" class="panel" aria-labelledby="repositories-docs-title">
    <div id="repositories-docs-title" class="panel-header">Git repositories</div>
    <div class="panel-body prose">
      <p>
        <strong>Git repositories</strong> (Admin → Git repositories) are fetched by the git service, a container of its
        own (<code>pnmtd-git</code>) with a volume of its own. PNMT shows their files, and a knowledge base page can
        follow a Markdown file of one.
      </p>
      <ul>
        <li>
          <strong>Adding one:</strong> its URL (<code>ssh://…</code>, <code>user@host:path</code> or
          <code>https://…</code>), a name and the access. <strong>SSH</strong> gets a key pair of its own: add the
          public key to the repository as a read-only deploy key, then <em>Test</em>. <strong>HTTPS</strong> is public,
          or a user name with a password (most hosts want a token). The password and private keys stay in the git
          service and are never shown again.
        </li>
        <li>
          <strong>Host keys</strong> of GitHub, GitLab.com and Bitbucket are built in. Any other host's key is shown
          with its fingerprint and trusted by a person; a changed key fails until trusted again.
          <strong>Skip certificate verification</strong> is for HTTPS servers of your own with a certificate PNMT can't
          check, per repository, after a warning; anyone in between could then read and change what is fetched, and read
          the password.
        </li>
        <li>
          <strong>Fetching:</strong> every 24 hours by default, from every 5 minutes to every 7 days, and
          <em>Fetch now</em>. <em>Fetch automatically</em> off fetches only by hand. The URL can't change: another URL
          is another repository.
        </li>
        <li>
          <strong>Storage:</strong> the list shows what each copy uses and what is free on the volume. A copy above
          <code>Repositories__MaxRepositoryMb</code> is refused.
        </li>
        <li>
          <strong>Browsing:</strong> folders, a folder's README, Markdown rendered, code highlighted, images shown,
          anything to download. Symbolic links, submodules and Git LFS files are named, never followed.
        </li>
        <li>
          <strong>Linked pages:</strong> on a Markdown file, <em>Create page</em> or <em>Link to a page</em>. Its title
          (the file's first heading, else its name) and its content follow the file: each change is a revision by the
          repository. They can't be edited here; <em>Edit details</em> changes the summary, tags, status, links and the
          rest. Relative links lead to linked files' pages or into the browser, and images come from the copy. A file
          that is gone leaves the page with its text, as <em>Needs review</em>. <em>Unlink</em> makes it an ordinary
          page again.
        </li>
        <li>
          <strong>Rights</strong> (<em>Git repositories</em>): View browses every file and fetches; Manage adds, changes
          and removes repositories. Linking a page also needs Knowledge base: Edit.
        </li>
        <li>
          <strong>Alarms</strong> on the system sensor <em>Git repositories</em>: 431 when a repository's fetches keep
          failing, 432 when the git service doesn't answer or its volume is nearly full.
        </li>
        <li>
          <strong>Turning it on:</strong> <code>./init.sh --repositories</code>, then <code>docker compose up -d</code>.
          The backup keeps the credentials (<code>git-secrets.tar.gz</code>); the copies are fetched again.
        </li>
      </ul>
    </div>
  </section>
</template>
