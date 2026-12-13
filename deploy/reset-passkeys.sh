#!/usr/bin/env bash
# Remove all of a user's passkeys and security keys, for someone who lost their key or phone
# (docs/more-features-2-plan.md §3.4). Their sessions end and a lockout is lifted; they sign in with
# the password again (and the code, with 2FA) and can add new ones. Logged in the audit log as "cli".
# Admins can do the same in the UI (Users, Reset passkeys).
#
#   ./reset-passkeys.sh <username>
set -euo pipefail
cd "$(dirname "$0")"
# shellcheck source=deploy/lib.sh
. ./lib.sh

[[ $# -eq 1 && "$1" != -* ]] || { awk 'NR>1 && /^#/ {sub(/^# ?/, ""); print; next} NR>1 {exit}' "$0"; exit 2; }
require_env
require_compose
pnmtd_cmd users reset-passkeys "$1"
