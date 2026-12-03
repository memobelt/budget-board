#!/usr/bin/env bash
# Rebuilds a Budget Board LXC (installed with the Proxmox community helper script) from source.
#
# Runs on the LXC as root. It takes the code in SOURCE_DIR (default /opt/budget-board-src), builds
# the server and web client, and only then swaps them in, so a failed build leaves the running
# version untouched. Settings (budget-board.env) and the database are kept, and both are backed up
# first.
#
# Usage (on the LXC):   update   (same as: bash /root/update-script.sh)
# Versioned as scripts/lxc-update.sh in memobelt/budget-board; copy changes to /root/update-script.sh.
#
# Note: don't use the helper script's own "update" after this. It downloads the official release
# over /opt/budget-board and would remove these changes.

set -euo pipefail

SOURCE_DIR="${SOURCE_DIR:-/opt/budget-board-src}"
INSTALL_DIR="/opt/budget-board"
WEB_ROOT="/var/www/html"
SERVICE="budget-board"
DATABASE="budget_board_db"
BACKUP_ROOT="/root/budget-board-backups"
KEEP_BACKUPS=3
HEALTH_URL="http://127.0.0.1:6253/health"

step() { printf '\n==> %s\n' "$*"; }
fail() { printf '\nERROR: %s\n' "$*" >&2; exit 1; }

[[ $EUID -eq 0 ]] || fail "Run this as root on the LXC."
[[ -d "$INSTALL_DIR" ]] || fail "$INSTALL_DIR not found. Is this the Budget Board LXC?"
[[ -f "$SOURCE_DIR/server/BudgetBoard.WebAPI/BudgetBoard.WebAPI.csproj" ]] ||
  fail "No Budget Board code in $SOURCE_DIR. Clone https://github.com/memobelt/budget-board.git there first."

# Until the switch-over, a failure leaves the running version as it was.
switched=false
trap '[[ $switched == false ]] && printf "\nThe update stopped before switching over, so the running version is unchanged.\n" >&2' ERR

command -v rsync >/dev/null || { apt-get update -qq && apt-get install -y -qq rsync; }

# If the code was cloned with git, bring it up to date.
if [[ -d "$SOURCE_DIR/.git" ]]; then
  step "Pulling the latest code"
  git -C "$SOURCE_DIR" pull --ff-only
fi

timestamp="$(date +%Y%m%d-%H%M%S)"
backup_dir="$BACKUP_ROOT/$timestamp"

step "Backing up to $backup_dir"
mkdir -p "$backup_dir"
runuser -u postgres -- pg_dump "$DATABASE" >"$backup_dir/$DATABASE.sql"
cp "$INSTALL_DIR/budget-board.env" "$backup_dir/"
rsync -a --exclude node_modules --exclude bin --exclude obj --exclude dist \
  "$INSTALL_DIR/" "$backup_dir/install/"
rsync -a "$WEB_ROOT/" "$backup_dir/www/"

# Keep only the newest backups.
ls -1dt "$BACKUP_ROOT"/*/ 2>/dev/null | tail -n +$((KEEP_BACKUPS + 1)) | xargs -r rm -rf

step "Copying the new code into $INSTALL_DIR"
rsync -a --delete --exclude bin --exclude obj \
  "$SOURCE_DIR/server/" "$INSTALL_DIR/server/"
rsync -a --delete --exclude node_modules --exclude dist \
  "$SOURCE_DIR/client/" "$INSTALL_DIR/client/"

step "Building the server"
cd "$INSTALL_DIR/server"
dotnet restore BudgetBoard.WebAPI/BudgetBoard.WebAPI.csproj
rm -rf "$INSTALL_DIR/publish.new"
dotnet publish BudgetBoard.WebAPI/BudgetBoard.WebAPI.csproj -c Release \
  -o "$INSTALL_DIR/publish.new" /p:UseAppHost=false --no-restore

step "Building the web client"
cd "$INSTALL_DIR/client"
export COREPACK_ENABLE_DOWNLOAD_PROMPT=0
yarn install
yarn run build

step "Switching to the new version"
switched=true
systemctl stop "$SERVICE"
rm -rf "$INSTALL_DIR/publish.old"
mv "$INSTALL_DIR/publish" "$INSTALL_DIR/publish.old"
mv "$INSTALL_DIR/publish.new" "$INSTALL_DIR/publish"
rsync -a --delete "$INSTALL_DIR/client/dist/" "$WEB_ROOT/"
systemctl start "$SERVICE"
systemctl reload nginx

step "Checking the server started"
for _ in $(seq 1 30); do
  if curl -fsS "$HEALTH_URL" >/dev/null 2>&1; then
    rm -rf "$INSTALL_DIR/publish.old"
    printf '\nDone. Budget Board is running the new code.\n'
    printf 'Backup: %s\n' "$backup_dir"
    exit 0
  fi
  sleep 2
done

step "The server didn't come up; rolling back"
systemctl stop "$SERVICE"
rm -rf "$INSTALL_DIR/publish"
mv "$INSTALL_DIR/publish.old" "$INSTALL_DIR/publish"
rsync -a --delete "$backup_dir/www/" "$WEB_ROOT/"
systemctl start "$SERVICE"
systemctl reload nginx
fail "Rolled back to the previous version. See: journalctl -u $SERVICE -n 100"
