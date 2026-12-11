#!/usr/bin/env bash
# Creates or updates a synthetic sign-in in the local Keycloak (local development only), e.g. a clinic's owner, doctor
# or receptionist. The email is <username>@example.invalid and the password is HOS_DEV_USER_PASSWORD from .env (the same
# as synthetic.admin).
#   Without --mfa: password only. For an existing user this also removes any authenticator app, so they sign in with
#                  just the password (e.g. synthetic.admin).
#   With --mfa:    the person sets up an authenticator app at their next sign-in.
# Usage: bash scripts/add-dev-user.sh <username> "<First name>" "<Last name>" [--mfa]
#   e.g. bash scripts/add-dev-user.sh sharma.owner Asha Sharma
set -euo pipefail
cd "$(dirname "$0")/.."
[ $# -ge 3 ] && [ $# -le 4 ] || { echo "Usage: $0 <username> \"<First name>\" \"<Last name>\" [--mfa]"; exit 2; }
username=$1; first=$2; last=$3; mfa=${4:-}
[[ $username =~ ^[a-z0-9][a-z0-9._-]{2,39}$ ]] || { echo "Username: 3-40 lowercase letters, digits, dot, dash or underscore."; exit 2; }
[ -z "$mfa" ] || [ "$mfa" = "--mfa" ] || { echo "The fourth argument can only be --mfa."; exit 2; }
set -a; . ./.env; set +a

# Keycloak's admin CLI inside its container; text is processed here, not in the (minimal) container image.
kc() { docker compose --env-file .env -f deploy/local/compose.yaml exec -T keycloak /opt/keycloak/bin/kcadm.sh "$@"; }
kc config credentials --server http://localhost:8080 --realm master --user admin --password "$HOS_KEYCLOAK_ADMIN_PASSWORD" >/dev/null

# The value of "id" in each JSON object of the input, one per line (only objects matching an optional pattern).
ids() { tr -d '\n ' | sed 's/},{/}\n{/g' | grep -e "${1:-.}" | sed -n 's/.*"id":"\([^"]*\)".*/\1/p'; }

existing=$(kc get users -r healthos-dev -q exact=true -q "username=$username" --fields id | ids | head -1)
if [ -z "$existing" ]; then
  kc create users -r healthos-dev -s "username=$username" -s "email=$username@example.invalid" -s emailVerified=true -s enabled=true \
    -s "firstName=$first" -s "lastName=$last" >/dev/null
  existing=$(kc get users -r healthos-dev -q exact=true -q "username=$username" --fields id | ids | head -1)
  [ -n "$existing" ] || { echo "Keycloak did not create $username; see the messages above."; exit 1; }
  kc set-password -r healthos-dev --username "$username" --new-password "$HOS_DEV_USER_PASSWORD"
  echo "Created $username ($username@example.invalid)."
fi

if [ "$mfa" = "--mfa" ]; then
  kc update "users/$existing" -r healthos-dev -s 'requiredActions=["CONFIGURE_TOTP"]'
  echo "$username: sets up an authenticator app at the next sign-in."
else
  kc update "users/$existing" -r healthos-dev -s 'requiredActions=[]'
  for cred in $(kc get "users/$existing/credentials" -r healthos-dev | ids '"type":"otp"'); do
    kc delete "users/$existing/credentials/$cred" -r healthos-dev
  done
  echo "$username: password only (no one-time code)."
fi

cat <<EOF
Next:
  1. Sign in once at http://localhost:5173 as $username (password: the same as synthetic.admin, HOS_DEV_USER_PASSWORD in .env).
     Use a private window or another browser so your own session stays signed in.
  2. The clinic's administrator adds $username@example.invalid under Members & roles
     (or the platform operator appoints them under Platform → Tenants → Tenant administrator).
EOF
