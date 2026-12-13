# More features 2 · Implementation plan

Four changes from [more-features-2.md](more-features-2.md): moving a sensor to another host, a new layout for the host page, passkeys with configurable sign-in factors, and fixed column widths in the availability plan. Sections 1, 2 and 4 are frontend-heavy and small. Section 3 is the big one: a new table, a new login state machine, new endpoints and new settings.

**Status:** Built (§1–§4). Released in 1.39.0.

**Suggested order:** 4 → 2 → 1 → 3. The small UI fixes go first so they don't wait on passkeys. Each section gets its own commit on master. A single minor release (1.39.0) comes at the end (see §6).

---

## 1. Assign a sensor to another host

### Today

- `PUT /api/v1/sensors/{id}` already takes `hostId` and moves ordinary sensors (`Apply` sets `ParentId`). SYSTEM, WINDOWS, LINUX and DIAGNOSTICS sensors may change host through the restricted branch. LICENSE, CHECKLIST and DNS sensors ignore it. [SensorService.cs](../PNMTD/Services/Domain/SensorService.cs)
- No UI can change the host. The sensor form takes the host from the route. [SensorFormView.vue](../PNMTD.WebUI/src/views/sensors/SensorFormView.vue)
- The sensor page has a three-dots `MoreMenu` with UDP, MikroTik, Reboot, New tokens and Delete. [SensorView.vue:594](../PNMTD.WebUI/src/views/sensors/SensorView.vue#L594)
- A picker for an existing or new host already exists. [HostChoice.vue](../PNMTD.WebUI/src/views/hosts/HostChoice.vue)

### Which sensors may move

Several types are owned by something else, which puts them back or finds them by host. Moving those would be undone or would create duplicates:

| Type | Movable | Why |
| --- | --- | --- |
| SIMPLE, HEARTBEAT, HEARTBEAT_VALUECHECK, PING, VALUECHECK, ONE/ALL_WITHIN_TIMESPAN, UDP_NODE, MIKROTIK, ZABBIX, SSL_CERTIFICATE, ADVANCED | yes | The host is only `ParentId`. |
| ENCAPSULADED | yes, **with its children** | The children are created on the parent's host ([SensorApiController.cs:176](../PNMTD/SensorApi/SensorApiController.cs#L176)), so they move in the same transaction. A child alone cannot move. |
| WINDOWS, LINUX (agents) | yes, **with their DIAGNOSTICS sensors** | Diagnostics sensors are created on the server's host ([DiagnosticsSetService.cs:213](../PNMTD/Services/Domain/DiagnosticsSetService.cs#L213)). Join tokens for a re-join read the host from the sensor, so they follow automatically. |
| DIAGNOSTICS | no (follows its server) | Owned by its assignment. |
| CHECKLIST | no | `ChecklistSensors` resets `ParentId` to the assignment's host ([ChecklistSensors.cs:119](../PNMTD/Checklists/ChecklistSensors.cs#L119)). Change the assignment's host instead. |
| LICENSE | no | `license_assignments.HostId` is the source of truth. Reassign the licence instead. |
| DNS | no | `DnsCheckTask` finds the sensor by zone host and name and would create a new one ([DnsCheckTask.cs:263](../PNMTD/Tasks/DnsCheckTask.cs#L263)). Change the zone's host instead. |
| SYSTEM | no | The first SYSTEM sensor's host *is* "PNMT's host" (system and checklist sensors are created there). Moving one would split them. |

Where a move isn't allowed, the menu item stays visible but disabled, with a tooltip saying where to change it (for example "Follows its checklist assignment"). The user then understands why.

### Backend

1. Add `POST /api/v1/sensors/{id}/host` with body `{ hostId }`, requiring `[RequireRight(Monitoring, Edit)]`. A dedicated endpoint avoids sending back the whole `SensorRequest`, which is fragile for MikroTik, Zabbix, Advanced and UDP sensors because of their sub-requests and secrets. It returns `SensorDetail`.
2. `SensorService.MoveAsync` runs in one transaction:
   - Validate the target host (404 `hostId`), the type (409 `sensor_not_movable`, with the reason from the table) and same host (a no-op that returns 200).
   - Set `ParentId` on the sensor, its ENCAPSULADED children, and an agent's DIAGNOSTICS sensors.
   - Re-run whatever depends on the host: `udp.Changed()`, `mikrotik.NotifyGatewayAsync` (network map and router tunnels) and a refreshed sensor-state snapshot.
3. Record an audit entry `SensorMoved` with the detail "from *A* to *B*", targeting both hosts so the move appears in both hosts' History tabs.
4. MCP: `update_sensor` already accepts a host. Optionally add `move_sensor` to [MonitoringWriteTools.cs](../PNMTD/Tools/Write/MonitoringWriteTools.cs) through the same service. *(Optional, decide at implementation.)*
5. Refresh the OpenAPI snapshot and run `gen:api`.

### What moves with it (to state in the dialog)

Events, notes, Cookie's notes, tokens and the sensor's own notification rule links stay with the sensor. These things depend on the host and change meaning:

- Host-scoped notification rules ([NotificationScopeEntities.cs](../PNMTD/Models/Db/NotificationScopeEntities.cs)) and responsibilities now come from the new host.
- The uptime and 90-day bars of the old host stop counting the sensor. Its past events now count for the new host.

The dialog says this in one sentence. It also names the new host's location when it differs.

### Frontend

- Add **Move to another host…** (`pi pi-arrow-right-arrow-left`) to the sensor page's `MoreMenu`, for `canEditSensor`. Hide it for ENCAPSULADED children; disable it with a reason for the types in the table.
- Add a new `MoveSensorDialog.vue` that wraps `HostChoice` with `allowNew`, so the sensor can go to a new host created right there. It excludes the current host, shows the consequence sentence, and has the buttons **Move** and **Cancel**.
- On success, show a toast "*Sensor* moved to *Host*" and invalidate `keys.sensor(id)`, both `keys.host(...)`, `keys.hosts`, the network map and the UDP keys. The breadcrumb updates from the new `SensorDetail`.

### Tests

- Backend ([PNMTD.Tests/Services](../PNMTD.Tests/Services)): move an ordinary sensor; ENCAPSULADED with children; an agent with diagnostics; each refused type (409); an unknown host (400); without Monitoring Edit (403); and the audit entry on both hosts.
- e2e: open a sensor, Move, pick a host, and check the breadcrumb and both host pages.

---

## 2. Host page layout `/pnmt-admin/hosts/<id>`

### Today

[HostView.vue](../PNMTD.WebUI/src/views/hosts/HostView.vue) puts every panel straight into the global `.two-columns` grid ([base.css:272](../PNMTD.WebUI/src/design/base.css#L272): 5fr / 7fr from 1200px). The grid auto-flows them left, right, left, right. The result is Properties | Responsibilities, Checklists | Logic, Licences | Cookie's notes, Sensors | KB, Redmine. Optional panels hide when empty, so the position of the sensors jumps from host to host.

### New layout

| Left column (5fr) | Right column (7fr) |
| --- | --- |
| Properties | Sensors |
| Cookie's notes (**collapsed**) | Knowledge base |
| Responsibilities\* | Redmine tickets\* |
| Checklists\* | |
| Licences & services\* | |
| Logic "used by"\* | |

\* These panels aren't in the requirements. The proposal keeps contextual and administrative panels on the left, and keeps the right side for what you look at: sensors, documentation and tickets. **Confirm or move them.**

- Wrap each side in its own element (`<div class="host-col host-col-left">` / `-right`) inside `.two-columns`, so hidden panels no longer move the others. Each column is a flex column with the grid's gap. **The columns are independent:** each stacks its boxes one after another, and a tall box in one column never pushes down or leaves a gap in the other (no shared grid rows).
- **Phones and narrow screens (< 1200px):** with two wrappers, the left column would come entirely first and push the sensors far down. Below 1200px, the wrappers get `display: contents` and the panels get `order`, giving the sequence Properties, Sensors, Cookie's notes, KB, and then the rest. That keeps today's mobile priority.

### Cookie's notes collapsed by default

- [CookieNotesPanel.vue](../PNMTD.WebUI/src/views/cookie/CookieNotesPanel.vue) gets an opt-in prop `collapsible`. When it is set, the header becomes the disclosure button already used by the KB's Recent changes ([RecentChanges.vue](../PNMTD.WebUI/src/views/kb/RecentChanges.vue)): `aria-expanded`, a chevron, and the note count while folded.
- It starts folded on **every visit** (local `ref(true)`, not stored in preferences), the same as Recent changes. *(If you want it remembered, that is a one-line preference instead.)*
- Only the host page passes `collapsible`. The sensor page stays as it is unless you want it there too.
- The panel stays hidden when there are no notes, as today.

### Tests

- Update [CookieNotesPanel.test.ts](../PNMTD.WebUI/src/views/cookie/CookieNotesPanel.test.ts) for folded, unfolded and keyboard toggling.
- Add an e2e check on the host page that the sensors table is in the right column at 1280px and that the notes are folded. Check the phone order at 390px.

---

## 3. Passkeys and configurable sign-in factors

### Today

Sign-in is custom cookie authentication, not ASP.NET Identity:

- Step 1 is the password. `POST /auth/login` returns `next: "totp"` and sets the Data-Protected `pnmt.2fa` ticket cookie. Step 2 is the TOTP code at `/auth/login/totp`. [AuthController.cs](../PNMTD/Api/V1/AuthController.cs) · [AuthService.cs](../PNMTD/Auth/AuthService.cs) · [TwoFactor.cs](../PNMTD/Auth/TwoFactor.cs)
- `Auth__TotpPolicy` can be `Optional`, `RequiredForAdmins` or `Required`. A required setup is enforced by the session gate `totp_setup_required`. [AuthSetup.cs](../PNMTD/Auth/AuthSetup.cs) (`SessionGates`)
- The daily code re-check (`Auth__TotpDays`) runs through the claims `TotpAt`/`TotpDue` and the gate `totp_due`. [SessionRules.cs](../PNMTD/Auth/SessionRules.cs)
- Lockout counts wrong passwords and codes together, and the security stamp ends sessions.
- MCP write tokens require 2FA (`Mcp__WriteRequiresTotp`). [McpTokenService.cs](../PNMTD/Mcp/McpTokenService.cs)

.NET 10's built-in passkey support lives in ASP.NET Core Identity (`SignInManager`/`UserManager`), which PNMT doesn't use. We need a standalone WebAuthn implementation (see the library decision below).

### 3.1 Settings (ENV)

| Variable | Default | Meaning |
| --- | --- | --- |
| `Auth__SignInFactors` | `PasswordAndOtpOrPasskey` | Which factors combine at sign-in (table below). An unknown value stops the start, like a bad `Proxy`. |
| `Auth__PasskeyPolicy` | `Optional` | `Optional` · `RequiredForAdmins` · `Required`. Works exactly like `Auth__TotpPolicy`: a required but missing passkey becomes the gate `passkey_setup_required` until one is added. |
| `Auth__TotpPolicy` | `Optional` | Unchanged. |
| `Auth__MaxPasskeys` | `5` | Passkeys per user. Adding one more gives 409 `passkey_limit`. Minimum 1. |
| `Auth__Passkeys__RpId` | empty | WebAuthn relying-party ID. Empty means `PublicBaseUrl`'s host. |
| `Auth__Passkeys__Origins` | empty | Allowed origins, comma-separated. Empty means `PublicBaseUrl`'s origin. |
| `Auth__Passkeys__RpName` | empty | The name shown by the authenticator. Empty means "PNMT (<Identity>)", like `TotpIssuer`. |

If neither `PublicBaseUrl` nor `RpId` is set, passkeys work only on `localhost` (dev and e2e). Everywhere else they are *unavailable*: the UI hides them and `info.sh` warns. If the configuration *needs* passkeys (`PasskeyPolicy` is not `Optional`, or the mode is `PasskeyAndOtp`) and no RP ID can be determined, the server refuses to start with a clear message.

### 3.2 The four modes and "not configured means not required"

P is the password, O is OTP (TOTP) and K is a passkey. For each user, a factor counts as *configured* when:

- P: always (every account has a password).
- O: `IsTotpEnabled`.
- K: at least one passkey.

The mode's formula is reduced by dropping unconfigured factors: an AND keeps the remaining terms, and an OR keeps its remaining alternatives. A policy (`TotpPolicy`/`PasskeyPolicy`) can require a factor, which makes its setup a gate after sign-in, as for TOTP today.

| `Auth__SignInFactors` | Formula | User has neither | OTP only | Passkey only | Both |
| --- | --- | --- | --- | --- | --- |
| `PasswordAndOtpAndPasskey` | P ∧ O ∧ K | P | P + O | P + K | P + O + K |
| `PasswordAndOtpOrPasskey` *(default)* | P ∧ (O ∨ K) | P | P + O | P + K | P + O **or** P + K |
| `PasskeyAndOtp` | K ∧ O | P → must add passkey | P + O → must add passkey | K | K + O |
| `PasswordAndOtpOrPasskeyOnly` | (P ∧ O) ∨ K | P | P + O | P **or** K | P + O **or** K |

Notes:

- **The default keeps today's behaviour.** Anyone without passkeys signs in exactly as now. A passkey can then replace the code as the second step.
- **`PasskeyAndOtp` has no password in the formula,** but new users, temporary passwords and admin resets still bootstrap with the password. Proposal: this mode *implies* `PasskeyPolicy=Required`. A user without a passkey signs in with password (+ OTP if they have it), then lands on the passkey setup gate. Once they have a passkey, the password alone no longer signs in. **Confirm.**
- **`PasswordAndOtpOrPasskeyOnly`** without OTP reduces to "password or passkey". That follows the rule, but it means one factor either way. The `.env.example` text will say that `TotpPolicy=Required` makes the password path two-factor.
- In every mode where a passkey is the *first* factor (`PasskeyAndOtp`, and `…OrPasskeyOnly`), it counts only with **user verification** (a PIN or biometrics): that sign-in asks `userVerification: "required"` and rejects assertions without the UV flag. As a *second* step after the password, user verification is only preferred, so a security key without a PIN works there too (see §3.6 on YubiKeys).
- Users can always add passkeys when they are available, even in `Optional` mode, as they can with TOTP today. *Suggested* setup (like `TotpSetupSuggested`) is not proposed for passkeys, to avoid nagging.

### 3.3 The sign-in state machine

Generalize the `pnmt.2fa` ticket into a **sign-in ticket** that records which factors were satisfied: `{userId, stamp, factors[], issuedAt}`, Data-Protected, 5 minutes, path `/api/v1/auth`. A new `SignInPolicy` class does the formula reduction (pure and unit-testable). After each step it answers `done` or what may come next.

`LoginResponse` becomes `{ next, options?, user?, flags? }`:

- `next` is one of `done`, `totp`, `passkey` or `choose`.
- `options` lists the allowed next factors, for example `["totp","passkey"]`.
- `next: "totp"` stays exactly as today when OTP is the only option, so existing clients and tests keep working.

Endpoints (all `[AllowAnonymous]`, `[SkipCsrf]`, login rate limit):

| Endpoint | Purpose |
| --- | --- |
| `GET /auth/methods` | What the login page should offer before anything is typed: `{ passkeysAvailable, passkeyFirst }`. `passkeyFirst` is true in `PasskeyAndOtp` and `…OrPasskeyOnly`. |
| `POST /auth/login` | Password (P). Unchanged contract with the extended `next`. |
| `POST /auth/login/totp` | Code (O). Unchanged, adds O to the ticket. |
| `POST /auth/login/passkey/options` | Returns `PublicKeyCredentialRequestOptions` JSON. With a ticket, `allowCredentials` holds that user's passkeys (passkey as second step). Without one, with a `username`: that user's passkeys, so YubiKeys holding non-discoverable credentials work as a first factor too (an unknown user or one without passkeys gets a stable fake credential ID derived by HMAC from the name, so the answer doesn't reveal who has passkeys). Without either, the list is empty (discoverable or "usernameless" sign-in). Sets the `pnmt.webauthn` challenge cookie (Data-Protected, 5 minutes, single use). |
| `POST /auth/login/passkey` | Verifies the assertion (K). The user comes from the credential ID and user handle. If there is a ticket, it must be the same user, or the response is `login_expired`. |

Rules:

- Lockout: a failed assertion for a known credential counts like a wrong code. An unknown credential is audited as `LoginFailed`/"unknown passkey" and counts towards no account, but the rate limit applies.
- Each challenge is used once. Used challenges are kept in `IMemoryCache` until expiry.
- The sign count is checked when non-zero (a counter that doesn't increase means a possible clone: refuse and audit). `LastUsedAt` and the backup flags (BE/BS) are updated.
- `SessionClaims.Create` records the factors used in a new claim `pnmt:factors`, shown as "Signed in with passkey" in Account → Security. `TotpAt` keeps its claim key, so running sessions survive the update, and now means "last possession factor (OTP **or** passkey)".
- **Daily re-check (`Auth__TotpDays`):** due for users with OTP *or* a passkey, and satisfied by either. Add `POST /auth/passkey/daily/options` and `POST /auth/passkey/daily` next to `/auth/totp/daily`. The gate and the code `totp_due` stay unchanged for compatibility; only the UI text becomes "Confirm it's you".
- **The monthly sign-in (`Auth__LoginDays`)** means a full sign-in by the formula. In passkey-first modes, that can be a passkey.

### 3.4 Managing passkeys

Account endpoints (signed in):

| Endpoint | Notes |
| --- | --- |
| `GET /account/passkeys` | Name, created, last used, synced (BS flag), authenticator name from the AAGUID if known (optional). |
| `POST /account/passkeys/options` | Registration options: `residentKey: "preferred"`, `userVerification: "preferred"`, `attestation: "none"`, the `credProps` extension, algorithms ES256, EdDSA and RS256, no `authenticatorAttachment` restriction, `excludeCredentials` set to the existing ones, and user handle set to the user ID bytes. Requires a **step-up**: the session's last complete sign-in within 10 minutes, or the current password, or (in `PasskeyAndOtp`) an OTP code. This stops a stolen session cookie from adding its own passkey. 409 `passkey_limit` at `Auth__MaxPasskeys`. |
| `POST /account/passkeys` | Verifies the attestation and stores it with a name (1–100 characters, default "Passkey *n*"). Audits `PasskeyAdded`. |
| `PUT /account/passkeys/{id}` | Rename. |
| `POST /account/passkeys/{id}/remove` | Requires the same step-up (a POST, because it carries the password or code). If this is the last passkey and a policy or mode requires one, the response is 409 `passkey_required`, like `totp_required`. Rotates the security stamp, so other sessions end and this one renews, like turning TOTP off. |

Admin and CLI, mirroring Reset 2FA:

- `POST /users/{id}/reset-passkeys` deletes all of the user's passkeys, ends their sessions, lifts a lockout and audits `PasskeysReset`. `UserItem` gets `passkeyCount`.
- `pnmtd users reset-passkeys <name>` and [deploy/reset-passkeys.sh](../deploy) as a copy of [reset-totp.sh](../deploy/reset-totp.sh). [UsersCommand.cs](../PNMTD/Cli/UsersCommand.cs) and [list-users.sh](../deploy/list-users.sh) show the count.

### 3.5 Data model

A new table `user_passkeys` (`[Audited]`, cascade on user delete), added by one EF migration:

| Column | Type | Notes |
| --- | --- | --- |
| `Id` | uuid | |
| `UserId` | uuid FK → users | Indexed. |
| `CredentialId` | bytea | Unique. |
| `PublicKey` | bytea (COSE) | `[AuditIgnore]` |
| `SignCount` | bigint | `[AuditIgnore]` |
| `Transports` | text[] | So the browser can offer the right transport. |
| `Algorithm` | int | COSE algorithm (-7, -8, -257). |
| `IsDiscoverable` | bool? | From `credProps`; null when the browser didn't say. |
| `IsUserVerifying` | bool | UV flag at registration: may it be a first factor. |
| `AaGuid` | uuid | |
| `Name` | varchar(100) | |
| `IsBackupEligible`, `IsBackedUp` | bool | |
| `CreatedAt`, `LastUsedAt` | timestamptz | |

The `users` table is unchanged. `SessionCache.Entry` gets `HasPasskey` so that gates and policies are evaluated per request, like `IsTotpEnabled`.

### 3.6 WebAuthn implementation and YubiKeys *(decided: any method, YubiKeys must work)*

- **Our own verifier for attestation `none`, no WebAuthn library.** `Fido2` 4.0.0 would bring NSec (native libsodium) and the JWT and HTTP stack of its metadata service, none of which attestation `none` needs. The ceremony checks of WebAuthn Level 2 §7.1/§7.2 are a small, well-specified set: client data type, challenge, origin, RP ID hash, the UP/UV flags, the sign count, the attested credential data and the signature. Building blocks: `System.Formats.Cbor` (Microsoft, pinned like the other 10.0.x packages) for the attestation object and COSE keys; .NET's `ECDsa` (ES256) and `RSA` (RS256); and BouncyCastle, already a dependency, for Ed25519 (EdDSA). A `PNMTD/Auth/Passkeys/` folder holds the verifier, separate from the endpoints, with its own test suite against a software authenticator and fixed real-world vectors.
- **YubiKey compatibility** (YubiKey 5 series over FIDO2; older U2F-only keys as a second step):
  - Algorithms ES256 (-7) and EdDSA (-8), which YubiKeys use, plus RS256 (-257) for Windows Hello.
  - `residentKey: "preferred"`, not required: a YubiKey has few slots for discoverable credentials (25, or 100 from firmware 5.7), and U2F-only keys have none. The `credProps` result is stored as `IsDiscoverable`.
  - `userVerification: "preferred"` when registering. The UV flag at registration is stored as `IsUserVerifying`. A key that didn't verify the user (a YubiKey without a PIN, a U2F key) works as a second step. As a first factor it is refused, and the Passkeys card says so next to it ("second step only — set a PIN on the key to use it alone").
  - Passkey-first sign-in also accepts a username, so non-discoverable credentials on a YubiKey can still be used as a first factor.
  - Transports (`usb`, `nfc`, …) are stored and sent back in `allowCredentials`. No `authenticatorAttachment` restriction, so the browser offers security keys next to platform passkeys.
  - YubiKeys keep a global signature counter. The counter check (must increase when non-zero) is compatible with them.

Frontend: **no new npm dependency.** A small `src/api/webauthn.ts` converts base64url to and from `ArrayBuffer` and calls `navigator.credentials.create/get`. Feature detection uses `window.PublicKeyCredential`.

### 3.7 Frontend

- **Login** ([LoginView.vue](../PNMTD.WebUI/src/views/auth/LoginView.vue)): when `/auth/methods` says `passkeyFirst`, show a **Sign in with a passkey or security key** button above the password form (with the username field filled, it signs in that user's keys, which non-discoverable YubiKey credentials need). Also add conditional UI (`autocomplete="username webauthn"` with `mediation: "conditional"`) so the browser offers passkeys in the username field.
- **Second step** ([LoginTotpView.vue](../PNMTD.WebUI/src/views/auth/LoginTotpView.vue)) becomes a general second-step view at the same route `/login/2fa`. It shows the code field and/or **Use a passkey**, depending on `options`.
- **Daily check** ([DailyTotpDialog.vue](../PNMTD.WebUI/src/components/auth/DailyTotpDialog.vue)): add a **Use a passkey** button when the user has one.
- **Account → Security** ([SecurityView.vue](../PNMTD.WebUI/src/views/account/SecurityView.vue)): a new **Passkeys** card listing the passkeys, with Add (name prompt and step-up), Rename and Remove, a "3 of 5" counter, and a note when passkeys are unavailable (no HTTPS or RP ID).
- **Setup gate:** a new route `setup-passkey` (like `setup-2fa`), with `SessionFlags.passkeySetupRequired` handled in [guard.ts](../PNMTD.WebUI/src/router/guard.ts) and `safeReturnUrl`.
- **Admin → Users** ([UsersView.vue](../PNMTD.WebUI/src/views/admin/UsersView.vue)): a passkey count next to the 2FA badge, and a **Reset passkeys…** action.

### 3.8 Related places

- **MCP:** `Mcp__WriteRequiresTotp` should accept a passkey as the second factor. `McpTokenUser.IsTotpEnabled` becomes `HasSecondFactor` (OTP or passkey); the variable name stays. **Confirm.**
- **System info:** add `SignInFactors`, `PasskeyPolicy`, `MaxPasskeys` and passkey availability to [System.cs](../PNMTD/Api/V1/Contracts/System.cs) and [SystemService.cs](../PNMTD/Services/Domain/SystemService.cs) next to `TotpPolicy`. Admin → System → Overview shows them.
- **[info.sh](../deploy/info.sh):** warn when passkeys are configured but `PublicBaseUrl` isn't https, and list admins without any second factor.
- **Audit and MCP sign-in events:** add `PasskeyAdded`, `PasskeyRenamed`, `PasskeyRemoved`, `PasskeysReset` and `PasskeyFailed` to [AuditEvents](../PNMTD/Audit), the "with passkey" detail to `LoginSucceeded`, and the new events to `SignInEvents` in [AccessReadTools.cs](../PNMTD/Tools/Read/AccessReadTools.cs).
- **Docs:** document all new variables in [.env.example](../deploy/.env.example) next to `Auth__TotpPolicy`, with the mode table. Add a passkeys section with the HTTPS/RP ID requirement to [deploy/README.md](../deploy/README.md) and [nginx-reverse-proxy.md](../deploy/nginx-reverse-proxy.md).

### 3.9 Tests

- **`SignInPolicy` unit tests:** a table over all 4 modes × 4 user states (neither / O / K / both) × the TOTP and passkey policies, asserting the allowed next steps and the gates. This table is the specification above.
- **Ceremony tests** ([PNMTD.Tests/Auth](../PNMTD.Tests/Auth)) with a software authenticator helper (ECDsa P-256, attestation `none`):
  - register, then sign in as a second step and as a first step;
  - ES256, EdDSA and RS256 keys; a non-discoverable, non-verifying key (YubiKey without PIN) accepted as a second step and refused as a first factor;
  - a wrong origin, a wrong RP ID, a missing UV flag, a replayed challenge, an expired ticket, and a ticket for a different user;
  - sign-count regression, the limit at `MaxPasskeys`, the last-passkey guard, step-up required;
  - lockout counting, stamp rotation on remove, admin and CLI reset, the daily check by passkey.
- **Migration:** the new table on PostgreSQL through the normal startup migrator.
- **Contract:** the OpenAPI snapshot ([PNMTD.Contract.Tests](../PNMTD.Contract.Tests)), `gen:api` and `check:api`.
- **Frontend:** unit tests for `webauthn.ts` (base64url round trips) and the guard.
- **e2e:** Chromium's virtual authenticator (`WebAuthn.addVirtualAuthenticator` over CDP, `hasResidentKey`, `isUserVerified`) in [auth.spec.ts](../PNMTD.WebUI/e2e/auth.spec.ts): add a passkey, sign out, sign in with password + passkey (default mode), the daily check with a passkey, and admin reset. The e2e server runs on `http://localhost:7398`, which counts as a secure context. The other modes need different server settings and are covered at API level, unless the e2e harness can start a second configuration.

---

## 4. Availability plan: comments and notes must not change column widths

### Today

The plan grid in [PlanTab.vue](../PNMTD.WebUI/src/views/admin/availability/PlanTab.vue) already uses `<colgroup>` widths, resizable through `useColumnWidths` and `ColumnEdge`. The Comment cell already has `span.ellipsis` and a native `title`. The Notes cell shows the newest note on one line plus "+N".

**Likely cause:** `.grid { table-layout: fixed; width: max-content; }` ([PlanTab.vue:1245](../PNMTD.WebUI/src/views/admin/availability/PlanTab.vue#L1245)). Content can make the table's `max-content` width larger than the sum of the `<col>` widths. A fixed-layout table then spreads the surplus over its columns, so a long comment or note widens columns. The first step is to reproduce this in the browser and confirm the cause.

### Fix

1. Pin the table width to the sum of its columns instead of `max-content`. One TS map of default widths (`day 2.6rem`, `date 7.6rem`, `staff 5.6rem`, `comment 12rem`, `notes 12rem`, `count 5.4rem`, `person 4.2rem`) feeds both the `<col>` styles and a computed `calc(…)` for the table width, using the user's px overrides from `useColumnWidths` where set. The CSS classes `w-*` go away, so there is a single source.
2. Make the cells clip: `.c-comment, .c-notes { overflow: hidden; }`. The comment span is already `.ellipsis`, and the note line's inner `.ellipsis` gets `flex: 1 1 auto; min-width: 0`. Long unbroken strings such as URLs also get cut off with "…".
3. Check that column resizing (drag and double-click reset) and the sticky Day/Date columns still behave.

### Seeing the full text

- **Hover:** the PrimeVue `v-tooltip` (already registered in [main.ts](../PNMTD.WebUI/src/main.ts)) replaces the native `title`. It appears quicker, wraps text, has a max width of about 28rem, and also shows on keyboard focus.
  - Comment: the full text.
  - Notes: the newest note's author and full text, plus "and *N* more — click to see all".
- **Click:**
  - Notes: unchanged. A click opens the existing notes popover, which already shows every note in full with wrapping.
  - Comment, with Availability Edit: unchanged, a click edits it (the input holds the full text).
  - Comment, for everyone else: today a click does nothing. It will open a small read-only popover with the full comment, using the notes popover's positioning, so touch devices without hover can read it too.
- Optional: show the tooltip only when the text is actually truncated (`scrollWidth > clientWidth`). *(Nice to have.)*

### Tests

- e2e ([availability.spec.ts](../PNMTD.WebUI/e2e/availability.spec.ts)): measure the Comment and Notes `<th>` widths, save a 500-character comment and a long note containing an unbroken URL, then check the widths are unchanged (±1px), the text is truncated, the tooltip shows on hover and the read-only popover opens on click.
- Unit: the width-sum helper, with and without stored overrides.

---

## 5. Decisions (confirmed 2026-12-13)

| # | Question | Decision |
| --- | --- | --- |
| 1 | Sensor move: allow creating a new host in the dialog? | Yes (reuse `HostChoice`). |
| 2 | Host page: where do Responsibilities, Checklists, Licences, Logic and Redmine go? | Left: Responsibilities, Checklists, Licences, Logic. Right: Redmine, below KB. The two columns stack independently: boxes of different heights in one column never affect the other. |
| 3 | Cookie's notes folded: every visit, or remembered? Host page only? | Every visit, host page only. |
| 4 | `PasskeyAndOtp`: does it imply that passkeys are required (password only bootstraps)? | Yes. |
| 5 | Should a passkey satisfy `Mcp__WriteRequiresTotp` and the daily check? | Yes, both. |
| 6 | WebAuthn implementation | Any method; YubiKeys must work. Own verifier for attestation `none` (§3.6). |
| 7 | Env value names for the four modes | `PasswordAndOtpAndPasskey`, `PasswordAndOtpOrPasskey` (default), `PasskeyAndOtp`, `PasswordAndOtpOrPasskeyOnly`. |
| 8 | Availability: tooltip always, or only when truncated? | Always (truncation check optional). |

## Implementation notes (passkeys)

Where the build settled details the plan left open, or differs from it:

- **The reduction works on the formula, not on its expanded alternatives.** A factor the user hasn't set up is left out of an AND, but is a missing branch of an OR (an OR with no branch left is left out). Expanding first would have turned `P ∧ (O ∨ K)` into "password alone" for a user with only a passkey. The table in §3.2 is unchanged and is a unit test (`SignInPolicyTests`). [SignInPolicy.cs](../PNMTD/Auth/Passkeys/SignInPolicy.cs)
- **No package at all for CBOR:** `System.Formats.Cbor` ships with ASP.NET Core 10's shared framework. Ed25519 uses the BouncyCastle that SSH.NET already brings. [WebAuthn.cs](../PNMTD/Auth/Passkeys/WebAuthn.cs)
- **Adding a passkey ends the other sessions too,** like turning 2FA on; removing one does, as planned. The session that adds the passkey continues, with the day's confirmation counted as done.
- **The step-up accepts the password or a current code** in every mode. `stepUpWith` only tells the UI which one to ask for (the code in `PasskeyAndOtp` when the user has 2FA).
- **The day's confirmation** applies to sessions that signed in with the code or a passkey. A password-only session of a user who later adds a passkey ends anyway, because adding one rotates the stamp.
- **The pnmt.2fa ticket carries the factors passed so far.** Tickets from before the update count as "password".
- **Not built:** the `pnmt:factors` claim ("Signed in with passkey" on Account → Security). The audit log's `LoginSucceeded` detail ("with passkey", "with passkey and 2FA") records it.

## 6. Verification before release

- `./run-tests.sh` (backend on the test PostgreSQL), and frontend typecheck, lint, `check:api` and vitest through the Podman npm wrapper (never node on the host).
- e2e: `tools/e2e.sh` for host, sensor, availability and auth specs, then a full run.
- A manual passkey check on a real HTTPS deployment (Chrome, Safari, Firefox, and a phone as roaming authenticator), because the virtual authenticator doesn't cover platform quirks.
- Release notes `docs/release-notes-1.39.md`, the version bump in all six files, and the annotated tag `PNMT 1.39.0: …`. No sensor tag, because the agents are unchanged.
