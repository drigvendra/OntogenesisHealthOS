#!/usr/bin/env bash
# Makes an already signed-in user a platform operator (local development only).
# Usage: bash scripts/grant-operator.sh <email>
set -euo pipefail
cd "$(dirname "$0")/.."
[ $# -eq 1 ] || { echo "Usage: $0 <email>"; exit 2; }
set -a; . ./.env; set +a

set +e
Database__ConnectionString="Host=localhost;Port=5433;Database=healthos;Username=hos_app;Password=$HOS_APP_PASSWORD" \
Authentication__Oidc__ClientSecret="$HOS_BFF_CLIENT_SECRET" \
  dotnet .run/core-api/HealthOS.CoreApi.dll platform grant-operator "$1"
status=$?
set -e
case $status in
  0) echo "Done. Sign out and sign in again." ;;
  1) echo "No user with that email has signed in yet. Sign in once, then retry." ;;
  *) echo "The command failed (exit code $status); see the error above."; exit "$status" ;;
esac
