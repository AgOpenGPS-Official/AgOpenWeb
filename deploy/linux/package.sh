#!/usr/bin/env bash
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0

# AgOpenWeb — build a deployable Linux bundle (#1288).
#
# Cross-publishes the self-contained Desktop head on a build machine (the dev Mac, Linux, CI)
# and tars it with its install scripts, for a target with NO .NET SDK. Two kinds of bundle:
#
#   The Linux bundle, agopenweb-linux-<arch>.tar.gz: one bundle, two ways to run it.
#     tar xzf agopenweb-linux-x64.tar.gz && cd agopenweb-linux-x64
#     ./run.sh                      # the desktop app in place: the launcher window
#     ./install.sh                  # ... or with an application-menu entry (per-user, no sudo)
#     sudo ./install.sh --service   # a systemd service instead: no window, the UI in a browser
#   The launcher's embedded WebView needs a system WebKit + libsoup (see README); the service
#   does not.
#
#   The HAT bundle (--hat), agopenweb-hat-linux-arm64.tar.gz: for a Pi with the AOW HAT
#   (the AgOpenWeb-HAT repo, whose installer puts this bundle on the unit). Headless only: the
#   build leaves the launcher and its WebView packages out (-p:AgOpenWebTarget=Hat), and the
#   bundle is the service's alone, in the layout that installer reads:
#     sudo ./install.sh --from app
#   It carries the settings of a first install (hat/appsettings.seed.json).
#
# Usage:
#   ./package.sh                  # x86-64 bundle
#   ./package.sh --arch arm64     # 64-bit ARM bundle (Raspberry Pi, Uno Q, an ARM desktop)
#   ./package.sh --hat            # the HAT bundle (arm64)
#   ./package.sh --out /tmp       # choose output dir
#
# Requires: bash + the .NET 10 SDK. Runs anywhere dotnet can cross-publish (macOS,
# Linux, Windows). Does NOT need to run on the target arch.

set -euo pipefail

ARCH=""
HAT=0
OUT_DIR="$(pwd)"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --arch) ARCH="$2"; shift 2 ;;
    --hat) HAT=1; shift ;;
    --out) OUT_DIR="$2"; shift 2 ;;
    -h|--help) sed -n '2,33p' "$0"; exit 0 ;;
    *) echo "unknown arg: $1" >&2; exit 2 ;;
  esac
done

# The HAT is an arm64 board; everything else defaults to x64.
[[ -z "$ARCH" ]] && { [[ $HAT -eq 1 ]] && ARCH="arm64" || ARCH="x64"; }
case "$ARCH" in
  x64|amd64)  RID="linux-x64" ;;
  arm64|aarch64) RID="linux-arm64" ;;
  *) echo "error: unsupported --arch '$ARCH' (use x64 or arm64)" >&2; exit 2 ;;
esac
if [[ $HAT -eq 1 && "$RID" != "linux-arm64" ]]; then
  echo "error: the HAT bundle is arm64 only" >&2; exit 2
fi

command -v dotnet >/dev/null || { echo "error: dotnet SDK not found" >&2; exit 1; }
command -v tar >/dev/null || { echo "error: tar not found" >&2; exit 1; }

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
CSPROJ="$REPO_ROOT/Platforms/AgOpenWeb.Desktop/AgOpenWeb.Desktop.csproj"

if [[ $HAT -eq 1 ]]; then NAME="agopenweb-hat-$RID"; TARGET=(-p:AgOpenWebTarget=Hat); else NAME="agopenweb-$RID"; TARGET=(); fi
STAGE="$(mktemp -d)/$NAME"
mkdir -p "$STAGE/app"

echo "==> Publishing self-contained $RID (no trim — the app uses reflection)…"
# Self-contained: no .NET runtime needed on the target. NOT trimmed: the steer wizard
# projects step ViewModels by reflection, which trimming would break. DesktopOnly=true
# collapses the shared projects' net10.0;net10.0-ios multi-target to net10.0 so a
# cross-publish doesn't pull the iOS/Mono runtime packs (NU1102).
# The debug symbols (.pdb) stay in: a crash in the log then names the file and the line.
dotnet publish "$CSPROJ" \
  -c Release -r "$RID" --self-contained true \
  -p:DesktopOnly=true ${TARGET[@]+"${TARGET[@]}"} \
  -p:PublishTrimmed=false -p:PublishSingleFile=false \
  -o "$STAGE/app"

if [[ $HAT -eq 1 ]]; then
  echo "==> Staging the service's install scripts, unit and first-install settings…"
  # The layout the HAT's installer reads: install.sh is the service installer.
  cp "$SCRIPT_DIR/install-service.sh" "$STAGE/install.sh"
  cp "$SCRIPT_DIR/uninstall-service.sh" "$STAGE/uninstall.sh"
  cp "$SCRIPT_DIR/agopenweb.service" "$STAGE/"
  cp "$SCRIPT_DIR/hat/README.md" "$STAGE/"
  cp "$SCRIPT_DIR/hat/appsettings.seed.json" "$STAGE/"
  chmod +x "$STAGE/install.sh" "$STAGE/uninstall.sh"
else
  echo "==> Staging the run wrapper, .desktop entry, both installers, unit + README…"
  cp "$SCRIPT_DIR/run.sh" "$SCRIPT_DIR/install.sh" "$SCRIPT_DIR/AgOpenWeb.desktop" \
     "$SCRIPT_DIR/install-service.sh" "$SCRIPT_DIR/uninstall-service.sh" \
     "$SCRIPT_DIR/agopenweb.service" "$SCRIPT_DIR/README.md" "$STAGE/"
  chmod +x "$STAGE/run.sh" "$STAGE/install.sh" "$STAGE/install-service.sh" "$STAGE/uninstall-service.sh"
  # App icon for the menu entry (cosmetic): the logo, as the window and the other systems show it.
  cp "$REPO_ROOT/Platforms/AgOpenWeb.Desktop/Assets/agopenweb.png" "$STAGE/AgOpenWeb.png" 2>/dev/null || true
fi

mkdir -p "$OUT_DIR"
TARBALL="$OUT_DIR/$NAME.tar.gz"
echo "==> Writing ${TARBALL} ..."
# --no-xattrs: don't store extended attributes. On macOS bsdtar stamps every file
# with a com.apple.provenance xattr, which GNU tar on the target warns about
# ("Ignoring unknown extended header keyword 'LIBARCHIVE.xattr.com.apple.provenance'").
# The flag exists in both bsdtar and GNU tar, so the bundle stays clean either way.
tar --no-xattrs -C "$(dirname "$STAGE")" -czf "$TARBALL" "$NAME"
rm -rf "$(dirname "$STAGE")"

echo "==> Done: $TARBALL ($(du -h "$TARBALL" | cut -f1))"
echo
echo "On the target (no .NET SDK needed):"
echo "  tar xzf $NAME.tar.gz && cd $NAME"
if [[ $HAT -eq 1 ]]; then
  echo "  sudo ./install.sh --from app      # the service (the HAT's installer does this)"
else
  echo "  ./run.sh                          # the desktop app, in place"
  echo "  ./install.sh                      # ... or with an application-menu entry (no sudo)"
  echo "  sudo ./install.sh --service       # a systemd service instead (no window)"
fi
