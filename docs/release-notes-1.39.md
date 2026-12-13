# PNMT 1.39: passkeys, moving sensors, a new host page

## What's new

### Passkeys and security keys

- **Sign in with a passkey:** a YubiKey or another security key, a phone, Windows Hello or Touch ID. **Account → Security**
  has a new *Passkeys* card: add up to 5 (`Auth__MaxPasskeys`), rename them, remove them. Adding or removing one more than
  10 minutes after sign-in asks for the password (or the 2FA code) again.
- **How the factors combine is a setting,** `Auth__SignInFactors`:
  - `PasswordAndOtpOrPasskey` (the default): the password, then the 2FA code or a passkey. Without passkeys, as before.
  - `PasswordAndOtpAndPasskey`: the password, the code and a passkey.
  - `PasskeyAndOtp`: a passkey and the code. The password only until the first passkey is added.
  - `PasswordAndOtpOrPasskeyOnly`: the password and the code, or a passkey alone.
- **A factor someone hasn't set up isn't asked for,** as with 2FA today. `Auth__PasskeyPolicy` (`Optional`,
  `RequiredForAdmins`, `Required`) works like `Auth__TotpPolicy`: a required passkey must be added before anything else.
- **YubiKeys:** ES256 and Ed25519 keys work, and the sign-in page takes the username first for keys that don't store one. A
  key without a PIN or fingerprint only counts as the step after the password, never as a sign-in on its own, and the card
  says so.
- **A passkey counts as the day's confirmation** and for MCP write tokens (`Mcp__WriteRequiresTotp`), like the code.
- **Adding a passkey ends your other sessions,** like turning on 2FA. The session that added it continues.
- **Admins** see a *Passkeys* column under Users and can remove a user's passkeys there (*Remove passkeys…*), or on the server
  with `./reset-passkeys.sh <user>` in the `deploy/` folder. *System → Overview* shows the sign-in setting.

### Move a sensor to another host

- **⋯ → Move to another host…** on the sensor page, with a new host created in the dialog if needed. The history stays with the
  sensor, and the move shows in both hosts' History.
- **What goes along:** an encapsulated sensor's child sensors, and a Windows or Linux server's diagnostics sensors. The dialog
  lists them.
- **Checklist, licence, DNS, system and diagnostics sensors** can't move, because something else would put them back. Their menu
  item is greyed out and says where to change them instead.

### The host page

- **Two columns that stack on their own:** properties, Cookie's notes, responsibilities, checklists, licences and logic on the
  left; sensors, the knowledge base and Redmine on the right. A tall box in one column no longer pushes the other down. On a
  narrow screen it's one column, with the sensors right after the properties.
- **Cookie's notes start folded** on every visit and show how many there are.

### Availability plan

- **A long comment or note no longer widens its column.** It's cut off with "…", and hovering shows the whole text. Clicking still
  edits the comment for editors and opens the notes as before; everyone else gets the full comment to read.

## Updating from 1.38

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.39.0`. It takes a backup first.

- **One migration:** two new, empty tables, `user_passkeys` and `auth_settings`.
- **Nothing changes until someone adds a passkey.** The default `Auth__SignInFactors` signs in everyone without one exactly as
  before. The new settings are in `.env.example`; copy the ones you want into `.env`.
- **Passkeys need `PublicBaseUrl` with `https://`.** They are bound to its host name, so changing the name later makes them
  unusable. Behind another name, set `Auth__Passkeys__RpId` and `Auth__Passkeys__Origins`. Without either, the *Passkeys* card
  says passkeys aren't available here, and `./info.sh` warns. A setting that needs passkeys (`PasskeyAndOtp`, or a
  `PasskeyPolicy` other than `Optional`) without a host name stops the start with a message saying so.
- **The agents are unchanged.**
- **The API:** new endpoints `GET /api/v1/auth/methods`, `POST auth/login/passkey/options`, `auth/login/passkey`,
  `auth/passkey/daily/options` and `auth/passkey/daily`; `GET` and `POST account/passkeys`, `POST account/passkeys/options`,
  `PUT account/passkeys/{id}`, `POST account/passkeys/{id}/remove`; `POST users/{id}/reset-passkeys`; and
  `POST sensors/{id}/host`. A login answer can name the next step (`totp`, `passkey`, `password` or `choose`, with `options`).
  The current user and users have `passkeyCount`, the session flags `passkeySetupRequired`, and system info `signIn`.
- **New audit events:** `PasskeyAdded`, `PasskeyRenamed`, `PasskeyRemoved`, `PasskeysReset`, `PasskeyFailed` (a wrong
  passkey; it counts towards the lockout like a wrong password) and `SensorMoved`.

## Good to know

- **Tested with the browser's virtual authenticator,** not yet with every real key and phone. Try your own keys on the HTTPS
  address before making passkeys required.
- **Lost all passkeys** in `PasskeyAndOtp`: an admin removes them (Users, or `./reset-passkeys.sh`), and the password and code
  sign in again until a new one is added.
- **Rolling back to 1.38** leaves the new tables unused. 1.38 ignores the new settings: everyone signs in with the password and,
  if set up, the 2FA code, so a user who relied on a passkey alone needs their password.
