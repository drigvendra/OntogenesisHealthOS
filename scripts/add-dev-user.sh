#!/usr/bin/env bash
# Creates a synthetic sign-in in the local Keycloak (local development only), e.g. a clinic's owner, doctor or receptionist.
# The email is <username>@example.invalid and the password is HOS_DEV_USER_PASSWORD from .env (the same as synthetic.admin).
# With --mfa the person sets up an authenticator app at their first sign-in (needed to sign prescriptions and certificates).
# Usage: bash scripts/add-dev-user.sh <username> "<First name>" "<Last name>" [--mfa]
#   e.g. bash scripts/add-dev-user.sh sharma.owner Asha Sharma --mfa
set -euo pipefail
cd "$(dirname "$0")/.."
[ $# -ge 3 ] && [ $# -le 4 ] || { echo "Usage: $0 <username> \"<First name>\" \"<Last name>\" [--mfa]"; exit 2; }
username=$1; first=$2; last=$3; mfa=${4:-}
[[ $username =~ ^[a-z0-9][a-z0-9._-]{2,39}$ ]] || { echo "Username: 3-40 lowercase letters, digits, dot, dash or underscore."; exit 2; }
[ -z "$mfa" ] || [ "$mfa" = "--mfa" ] || { echo "The fourth argument can only be --mfa."; exit 2; }
set -a; . ./.env; set +a

docker compose --env-file .env -f deploy/local/compose.yaml exec -T \
  -e U="$username" -e F="$first" -e L="$last" -e MFA="$mfa" -e PW="$HOS_DEV_USER_PASSWORD" keycloak bash -c '
set -e
kc=/opt/keycloak/bin/kcadm.sh
$kc config credentials --server http://localhost:8080 --realm master --user admin --password "$KC_BOOTSTRAP_ADMIN_PASSWORD" >/dev/null
existing=$($kc get users -r healthos-dev -q exact=true -q "username=$U" --fields id | sed -n "s/.*\"id\" *: *\"\([^\"]*\)\".*/\1/p" | head -1)
if [ -n "$existing" ]; then
  if [ "$MFA" = "--mfa" ]; then
    $kc update "users/$existing" -r healthos-dev -s "requiredActions=[\"CONFIGURE_TOTP\"]"
    echo "$U already exists: they will set up an authenticator app at their next sign-in."
  else
    echo "$U already exists; nothing changed."
  fi
  exit 0
fi
actions="[]"; [ "$MFA" = "--mfa" ] && actions="[\"CONFIGURE_TOTP\"]"
$kc create users -r healthos-dev -s "username=$U" -s "email=$U@example.invalid" -s emailVerified=true -s enabled=true \
  -s "firstName=$F" -s "lastName=$L" -s "requiredActions=$actions" >/dev/null
$kc set-password -r healthos-dev --username "$U" --new-password "$PW"
echo "Created $U ($U@example.invalid)."
'
cat <<EOF
Next:
  1. Sign in once at http://localhost:5173 as $username (password: the same as synthetic.admin)$( [ "$mfa" = "--mfa" ] && echo ", and scan the QR code with an authenticator app" ).
     Use a private window or another browser so your own session stays signed in.
  2. Then the clinic's administrator adds $username@example.invalid under Members & roles
     (or the platform operator appoints them under Platform → Tenants → Tenant administrator).
EOF
