#!/usr/bin/env bash
# Captures pages from a throwaway local run on seeded demo data: its own Postgres container and app on free ports,
# both removed at the end, also on failure. Touches nothing it did not start.
# Usage: tools/look-audit/local.sh <outName> <persona> <name=/path>... [<persona> <name=/path>...]
# Needs Docker, the .NET SDK and Node; run `npm install` and `npx playwright install chromium` in tools/look-audit once.
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
if [ $# -lt 3 ]; then
  sed -n '4p' "$0"
  exit 1
fi
[ -d "$here/node_modules/playwright" ] || { echo "Run 'npm install' and 'npx playwright install chromium' in $here first."; exit 1; }

free_port() { node -e "const s=require('net').createServer();s.listen(0,'127.0.0.1',()=>{console.log(s.address().port);s.close()})"; }
db_port=$(free_port)
app_port=$(free_port)
db="look-audit-pg-$db_port"
log="$here/out/$1.app.log"
mkdir -p "$here/out"
app_pid=""

cleanup() {
  if [ -n "$app_pid" ]; then kill "$app_pid" 2>/dev/null || true; wait "$app_pid" 2>/dev/null || true; fi
  docker rm -f "$db" >/dev/null 2>&1 || true
}
trap cleanup EXIT
trap 'exit 130' INT TERM

start=$SECONDS
echo "Postgres container $db on port $db_port"
docker run -d --rm --name "$db" -e POSTGRES_USER=humans -e POSTGRES_PASSWORD=humans -e POSTGRES_DB=humans \
  -p "127.0.0.1:$db_port:5432" postgres:16 >/dev/null

echo "Building Humans.Web"
dotnet build "$root/src/Humans.Web/Humans.Web.csproj" -v quiet -nologo >"$log" 2>&1 || { grep -E ' error ' "$log" | head -20; exit 1; }
for _ in $(seq 60); do docker exec "$db" pg_isready -U humans -d humans >/dev/null 2>&1 && break; sleep 1; done

echo "Starting the app on port $app_port (log: $log)"
export ASPNETCORE_ENVIRONMENT=Development
export ASPNETCORE_URLS="http://localhost:$app_port"
export ConnectionStrings__DefaultConnection="Host=localhost;Port=$db_port;Database=humans;Username=humans;Password=humans"
# The app itself, not `dotnet run`: killing `dotnet run` on Windows leaves the app running.
(cd "$root/src/Humans.Web" && exec dotnet bin/Debug/net10.0/Humans.Web.dll) >"$log" 2>&1 &
app_pid=$!

for i in $(seq 180); do
  if curl -s -o /dev/null "http://localhost:$app_port/"; then break; fi
  if ! kill -0 "$app_pid" 2>/dev/null; then echo "The app exited:"; tail -n 30 "$log"; exit 1; fi
  if [ "$i" = 180 ]; then echo "The app did not answer in 3 minutes:"; tail -n 30 "$log"; exit 1; fi
  sleep 1
done
echo "App up after $((SECONDS - start))s; seeding and shooting"

# Git Bash rewrites "name=/path" arguments into Windows paths; the routes must reach node as typed.
cd "$here"
MSYS_NO_PATHCONV=1 LOOK_AUDIT_BASE_URL="http://localhost:$app_port" LOOK_AUDIT_THROWAWAY_DB="$db" node shoot.mjs --seed "$@"
echo "Done in $((SECONDS - start))s: $here/out/$1/index.md"
