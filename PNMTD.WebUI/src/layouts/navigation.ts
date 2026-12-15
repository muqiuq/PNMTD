import { cookieAdminRight, type Right } from '@/api/rights'

export interface NavItem {
  label: string
  icon: string
  to: string
  name: string
  /** What its page needs (docs/audit-redmine-zabbix-plan.md §10.1); without, every signed-in user's. */
  right?: Right
  /**
   * An integration's page: only while it is configured (§10.1); Licences & services only while Licenses__Enabled is on; Git
   * repositories only while the git service is configured (docs/git-repositories-plan.md §9).
   */
  feature?: Feature
  /** A menu the deployment can hide (Redmine__HideMenu, Mail__HideMenu, Zabbix__HideMenu): only the entry goes. */
  menu?: 'redmine' | 'mail' | 'zabbix'
  /** Also for everyone in the availability plan, who needs no right for it (docs/cookie-plan.md §9.4). */
  inPlan?: boolean
  /** Also for whoever has a checklist run of theirs today, who needs no right to fill it (docs/checklists-plan.md §10.1). */
  checklistRun?: boolean
}

/** What the deployment has configured or turned on: GET /system/info's flags of the same names. */
export type Feature = 'redmine' | 'zabbix' | 'licenses' | 'repositories'

export interface NavGroup {
  label: string
  /** Starts folded: Devices and Admin (docs/menu-proposal.md). Each browser remembers what was folded or opened. */
  folded?: boolean
  items: NavItem[]
}

/**
 * The drawer (docs/menu-proposal.md): what is looked at daily first, then the team's pages (docs/checklists-plan.md §3),
 * setup, devices and the admin pages; minus what the user lacks the right for (docs/audit-redmine-zabbix-plan.md §10.1).
 * Every icon is used once. Documentation is in the user menu.
 */
export const navigation: NavGroup[] = [
  {
    label: 'Overview',
    items: [
      { label: 'Dashboard', icon: 'pi pi-th-large', to: '/', name: 'dashboard' },
      // docs/boards-plan.md §10.1: monitoring dashboards for a wall, at a URL of their own.
      { label: 'Boards', icon: 'pi pi-objects-column', to: '/boards', name: 'boards', right: ['Boards', 'View'] },
      { label: 'Decisions', icon: 'pi pi-inbox', to: '/decisions', name: 'decisions', right: ['Decisions', 'Decide'] },
      { label: 'Events', icon: 'pi pi-list', to: '/events', name: 'events', right: ['Monitoring', 'View'] },
      { label: 'Cookie', icon: 'pi pi-microchip-ai', to: '/cookie', name: 'cookie', right: ['Cookie', 'Use'] },
      // docs/lounge-plan.md §15.1: one conversation for every signed-in user, like the dashboard; writing needs Lounge: Use.
      { label: 'Lounge', icon: 'pi pi-comments', to: '/lounge', name: 'lounge' },
    ],
  },
  // docs/checklists-plan.md §3: how the team runs, not folded: what is done every day, who is there, and who owns what (out of Admin).
  {
    label: 'Operations',
    items: [
      {
        label: 'Checklists',
        icon: 'pi pi-check-square',
        to: '/operations/checklists',
        name: 'checklists',
        right: ['Checklists', 'View'],
        // Also for whoever has a run of theirs today, without the right (§10.1).
        checklistRun: true,
      },
      {
        label: 'Availability plan',
        icon: 'pi pi-calendar',
        to: '/operations/availability',
        name: 'availability',
        right: ['Availability', 'View'],
        inPlan: true,
      },
      {
        label: 'Responsibilities',
        icon: 'pi pi-briefcase',
        to: '/operations/responsibilities',
        name: 'responsibilities',
        right: ['Responsibilities', 'View'],
      },
    ],
  },
  {
    label: 'Monitoring',
    items: [
      { label: 'Hosts', icon: 'pi pi-server', to: '/hosts', name: 'hosts', right: ['Monitoring', 'View'] },
      {
        label: 'Locations',
        icon: 'pi pi-map-marker',
        to: '/locations',
        name: 'locations',
        right: ['Locations', 'View'],
      },
      // docs/network-map-plan.md §8.1: how the routers, hosts and servers are connected.
      {
        label: 'Network map',
        icon: 'pi pi-map',
        to: '/network-map',
        name: 'network-map',
        right: ['NetworkMap', 'View'],
      },
      { label: 'DNS zones', icon: 'pi pi-globe', to: '/dns-zones', name: 'dns-zones', right: ['Monitoring', 'View'] },
      { label: 'Uplink', icon: 'pi pi-cloud', to: '/uplink', name: 'uplink', right: ['Monitoring', 'View'] },
    ],
  },
  {
    // The knowledge base (docs/locations-knowledge-plan.md §10.1).
    label: 'Knowledge',
    items: [
      { label: 'Knowledge base', icon: 'pi pi-book', to: '/kb', name: 'kb', right: ['KnowledgeBase', 'View'] },
      // docs/licences-plan.md §8.1: what IT pays for, only while Licenses__Enabled is on (§13.2).
      {
        label: 'Licences & services',
        icon: 'pi pi-id-card',
        to: '/licences',
        name: 'licences',
        right: ['Licenses', 'View'],
        feature: 'licenses',
      },
    ],
  },
  {
    // Redmine and Zabbix (docs/audit-redmine-zabbix-plan.md §10.1): each only when configured.
    label: 'Integrations',
    items: [
      {
        label: 'Redmine',
        icon: 'pi pi-ticket',
        to: '/redmine',
        name: 'redmine',
        right: ['Redmine', 'View'],
        feature: 'redmine',
        menu: 'redmine',
      },
      {
        label: 'Zabbix',
        icon: 'pi pi-chart-bar',
        to: '/zabbix',
        name: 'zabbix',
        right: ['Zabbix', 'View'],
        feature: 'zabbix',
        menu: 'zabbix',
      },
      {
        // docs/connectors-plan.md §13.1: outside systems that do one thing on a server through PNMT.
        label: '3rd Party Connectors',
        icon: 'pi pi-arrow-right-arrow-left',
        to: '/connectors',
        name: 'connectors',
        right: ['Connectors', 'View'],
      },
    ],
  },
  {
    label: 'Devices',
    folded: true,
    items: [
      { label: 'Servers', icon: 'pi pi-desktop', to: '/admin/servers', name: 'servers', right: ['Servers', 'Manage'] },
      {
        label: 'MikroTik & WireGuard',
        icon: 'pi pi-share-alt',
        to: '/admin/mikrotik',
        name: 'mikrotik',
        right: ['Mikrotik', 'Manage'],
      },
      {
        label: 'UDP nodes',
        icon: 'pi pi-wifi',
        to: '/admin/udp-nodes',
        name: 'udp-nodes',
        right: ['UdpNodes', 'Manage'],
      },
      { label: 'SSH keys', icon: 'pi pi-key', to: '/admin/ssh-keys', name: 'ssh-keys', right: ['SshKeys', 'Manage'] },
      {
        // The private CAs (docs/ssl-certificate-plan.md §8.5): in the drawer for their Manage; the page reads with View.
        label: 'Certificates',
        icon: 'pi pi-verified',
        to: '/admin/certificates',
        name: 'certificates',
        right: ['Certificates', 'Manage'],
      },
      {
        label: 'Diagnostics',
        icon: 'pi pi-check-circle',
        to: '/admin/diagnostics',
        name: 'diagnostics',
        right: ['Diagnostics', 'Manage'],
      },
    ],
  },
  {
    label: 'Alerts',
    items: [
      {
        label: 'Notification rules',
        icon: 'pi pi-bell',
        to: '/notification-rules',
        name: 'notification-rules',
        right: ['Monitoring', 'View'],
      },
      {
        label: 'Notification manager',
        icon: 'pi pi-sliders-h',
        to: '/notifications',
        name: 'notifications',
        right: ['Monitoring', 'View'],
      },
      // docs/logic-plan.md §8: what PNMT does by itself when an event comes in, after the notification rules.
      { label: 'Logic', icon: 'pi pi-bolt', to: '/logic', name: 'logic', right: ['Logic', 'View'] },
    ],
  },
  {
    label: 'Mail',
    items: [
      {
        label: 'Mail inputs',
        icon: 'pi pi-filter',
        to: '/mail-inputs',
        name: 'mail-inputs',
        right: ['Monitoring', 'View'],
        menu: 'mail',
      },
      {
        label: 'Mail log',
        icon: 'pi pi-envelope',
        to: '/mail-log',
        name: 'mail-log',
        right: ['Mail', 'Read'],
        menu: 'mail',
      },
    ],
  },
  {
    label: 'Admin',
    folded: true,
    items: [
      { label: 'Users', icon: 'pi pi-users', to: '/admin/users', name: 'users', right: 'admin' },
      { label: 'Groups', icon: 'pi pi-sitemap', to: '/admin/groups', name: 'groups', right: 'admin' },
      {
        label: 'Audit log',
        icon: 'pi pi-history',
        to: '/admin/audit-log',
        name: 'audit-log',
        right: ['AuditLog', 'View'],
      },
      { label: 'MCP', icon: 'pi pi-link', to: '/admin/mcp', name: 'admin-mcp', right: ['Mcp', 'View'] },
      { label: 'System health', icon: 'pi pi-heart', to: '/admin/system', name: 'system', right: ['System', 'Manage'] },
      { label: 'AI', icon: 'pi pi-sparkles', to: '/admin/ai', name: 'ai', right: ['Ai', 'Manage'] },
      { label: 'Cookie', icon: 'pi pi-cog', to: '/admin/cookie', name: 'cookie-admin', right: cookieAdminRight },
      // docs/roadboard-plan.md §12.1: PNMT on the phone: its configuration, the status line and everyone's devices. One's own devices
      // are on Account → Security.
      {
        label: 'Roadboard',
        icon: 'pi pi-mobile',
        to: '/admin/roadboard',
        name: 'roadboard',
        right: ['Roadboard', 'Message'],
      },
      {
        label: 'Location fields',
        icon: 'pi pi-list-check',
        to: '/admin/location-fields',
        name: 'location-fields',
        right: ['Locations', 'Manage'],
      },
      {
        label: 'Knowledge base settings',
        icon: 'pi pi-tags',
        to: '/admin/knowledge-base',
        name: 'kb-admin',
        right: ['KnowledgeBase', 'Manage'],
      },
      {
        label: 'Key values',
        icon: 'pi pi-database',
        to: '/admin/key-values',
        name: 'key-values',
        right: ['System', 'Manage'],
      },
      // docs/git-repositories-plan.md §9: the repositories, their storage and the browser, only while the git service is configured.
      {
        label: 'Git repositories',
        icon: 'pi pi-code',
        to: '/admin/repositories',
        name: 'repositories',
        right: ['Repositories', 'View'],
        feature: 'repositories',
      },
      {
        label: 'Debug',
        icon: 'pi pi-wrench',
        to: '/admin/debug',
        name: 'debug',
        // docs/board-messages-plan.md §7.2: board messages are sent from here.
        right: {
          anyOf: [
            ['System', 'Manage'],
            ['Boards', 'Message'],
          ],
        },
      },
    ],
  },
]

export function visibleNavigation(
  allows: (right: Right) => boolean,
  configured: (feature: Feature) => boolean = () => true,
  hiddenMenus: readonly string[] = [],
  inPlan = false,
  checklistRun = false,
): NavGroup[] {
  return navigation
    .map((g) => ({
      ...g,
      items: g.items.filter(
        (i) =>
          (!i.right || allows(i.right) || (!!i.inPlan && inPlan) || (!!i.checklistRun && checklistRun)) &&
          (!i.feature || configured(i.feature)) &&
          (!i.menu || !hiddenMenus.includes(i.menu)),
      ),
    }))
    .filter((g) => g.items.length > 0)
}
