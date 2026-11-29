#!/usr/bin/env bash
# Write a ready-to-run .env: every setting of .env.example, with generated secrets.
#
#   ./init.sh                                  a new installation
#   ./init.sh --url https://pnmt.example.com   …with the address sensors use (PublicBaseUrl)
#   ./init.sh --force                          write it again; the database password is kept
#   ./init.sh --wireguard [--wg-external-host vpn.example.com] [--wg-external-port 51999]
#                                              …with the WireGuard gateway for MikroTik routers, and what
#                                              routers dial when this host is behind NAT
#   ./init.sh --repositories                   …with the git service for Git repositories (pnmtd-git); on an
#                                              existing .env it only turns that on, without --force
#
# It also creates the uploaded files' folder (PNMTD_FILES_DIR, ./files) for the app's user, uid 1654, 0750:
# as root directly, otherwise from a container of the app's image.
#
# The secrets exist only in .env, and Auth__InitialAdmin__Password is read exactly once — when the
# database has no users yet. So an existing .env is never replaced without --force, and --force keeps
# PNMTD_DB_PASSWORD: the database keeps the password it was created with.
set -euo pipefail
cd "$(dirname "$0")"
# shellcheck source=deploy/lib.sh
. ./lib.sh

URL="" FORCE=0 WIREGUARD=0 WG_HOST="" WG_PORT="" REPOSITORIES=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --url)   URL="${2:?--url needs an address}"; shift 2 ;;
    --force) FORCE=1; shift ;;
    --wireguard) WIREGUARD=1; shift ;;
    --wg-external-host) WG_HOST="${2:?--wg-external-host needs a name}"; WIREGUARD=1; shift 2 ;;
    --wg-external-port) WG_PORT="${2:?--wg-external-port needs a port}"; WIREGUARD=1; shift 2 ;;
    --repositories) REPOSITORIES=1; shift ;;
    -h|--help) awk 'NR>1 && /^#/ {sub(/^# ?/, ""); print; next} NR>1 {exit}' "$0"; exit 0 ;;
    *) die "unknown option: $1 (try --help)" ;;
  esac
done
[[ -z "$URL" || "$URL" =~ ^https?://[^/[:space:]]+$ ]] || die "--url: an origin such as https://pnmt.example.com, without a path."

# A profile added to COMPOSE_PROFILES, keeping the others (wireguard,repositories).
add_profile() {
  local profiles
  profiles="$(env_value COMPOSE_PROFILES)"
  [[ ",${profiles}," == *",$1,"* ]] && return 0
  env_set COMPOSE_PROFILES "${profiles:+${profiles},}$1"
}

# The git service (docs/git-repositories-plan.md §14.4): its profile and its key, the bearer key between the app and pnmtd-git.
# An existing key is kept: the app and the service read it from the same line.
turn_on_repositories() {
  add_profile repositories
  [[ -n "$(env_value PNMTD_GIT_KEY)" ]] || env_set PNMTD_GIT_KEY "$(random_hex 32)"
}

git_key=""
db_password=""
if [[ -f .env ]]; then
  if (( REPOSITORIES && ! FORCE )) && [[ -z "$URL" ]] && (( ! WIREGUARD )); then
    turn_on_repositories
    echo "Git repositories are on in .env (COMPOSE_PROFILES=$(env_value COMPOSE_PROFILES), PNMTD_GIT_KEY)."
    echo "Now: docker compose up -d"
    exit 0
  fi
  (( FORCE )) || die ".env exists. ./init.sh --force writes it again (the database password is kept)."
  db_password="$(env_value PNMTD_DB_PASSWORD)"
  git_key="$(env_value PNMTD_GIT_KEY)"
fi
[[ -n "$db_password" ]] || db_password="$(random_hex 24)"
admin_password="$(random_hex 10)"

(umask 077 && cp .env.example .env.tmp)
mv .env.tmp .env
env_set PNMTD_DB_PASSWORD "$db_password"
env_set Auth__InitialAdmin__Password "$admin_password"
[[ -z "$URL" ]] || env_set PublicBaseUrl "$URL"
if (( WIREGUARD )); then
  [[ -z "$WG_PORT" || "$WG_PORT" =~ ^[0-9]{1,5}$ ]] || die "--wg-external-port: a port number."
  env_set WireGuard__Enabled true
  add_profile wireguard
  [[ -z "$WG_HOST" ]] || env_set PNMTD_WG_EXTERNAL_HOST "$WG_HOST"
  [[ -z "$WG_PORT" ]] || env_set PNMTD_WG_EXTERNAL_PORT "$WG_PORT"
fi
# --force keeps the git service as it was: its key is the app's and pnmtd-git's, and with it the feature is on.
[[ -z "$git_key" ]] || env_set PNMTD_GIT_KEY "$git_key"
if (( REPOSITORIES )) || [[ -n "$git_key" ]]; then
  turn_on_repositories
fi
mkdir -p logs backups
files="$(files_dir)"
if ensure_files_dir; then
  files_note="The files folder ${files} belongs to the app's user (uid ${APP_UID}, 0750)."
else
  files_note="Could not give ${files} to the app's user: sudo chown ${APP_UID}:${APP_UID} ${files} && sudo chmod 0750 ${files}"
fi

echo "Wrote .env (0600). Start the stack with: docker compose up -d"
echo "$files_note"
echo "The first admin, created at the first start (change the password at the first sign-in):"
show_secret "admin" "$admin_password"
echo "It is in .env as Auth__InitialAdmin__Password, read only while the database has no users."
