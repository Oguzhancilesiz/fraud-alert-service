#!/usr/bin/env bash
# Starts the service with Docker and prints ready-to-use keys. With --simulate it also sends synthetic transactions
# (needs the .NET 10 SDK).
set -euo pipefail
cd "$(dirname "$0")/.."

random_hex() { openssl rand -hex 24; }
sha256() { printf '%s' "$1" | openssl dgst -sha256 -r | cut -d' ' -f1; }

if [[ ! -f .env ]]; then
  scorer=$(random_hex) analyst=$(random_hex) admin=$(random_hex)
  (
    umask 077
    cat > .env <<ENV
DATABASE_PASSWORD=$(random_hex)
ACCOUNT_HASH_KEY=$(openssl rand -base64 32)
SCORER_API_KEY=$scorer
SCORER_API_KEY_SHA256=$(sha256 "$scorer")
ANALYST_API_KEY=$analyst
ANALYST_API_KEY_SHA256=$(sha256 "$analyst")
ADMIN_API_KEY=$admin
ADMIN_API_KEY_SHA256=$(sha256 "$admin")
ENV
  )
  echo "Created .env with random keys."
fi

docker compose up --build --detach

printf 'Waiting for the service'
for _ in $(seq 60); do
  if curl --silent --fail --output /dev/null http://localhost:8080/health/ready; then ready=1; break; fi
  printf '.'; sleep 1
done
echo
[[ -n "${ready:-}" ]] || { echo "The service did not start. See: docker compose logs"; exit 1; }

echo "API reference: http://localhost:8080/docs"
echo "Keys (header X-Api-Key):"
grep -E '^(SCORER|ANALYST|ADMIN)_API_KEY=' .env | sed 's/^/  /'

if [[ "${1:-}" == "--simulate" ]]; then
  set -a; source .env; set +a
  dotnet run --project tools/FraudAlert.Simulator --configuration Release -- run http://localhost:8080
fi
