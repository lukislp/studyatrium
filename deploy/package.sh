#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Lukas Körber
# SPDX-License-Identifier: AGPL-3.0-only

# Builds the self-hosting bundle of one release: install.sh with the compose files, the Caddyfiles
# and .env.example next to it, stamped with the release number, as a reproducible tarball.
#
#   deploy/package.sh 5.10.0 dist     ->  dist/studyatrium-deploy.tar.gz  (unpacks to studyatrium-deploy-5.10.0/)
#
# The CI release job runs this, signs the tarball and attaches it to the GitHub release; see
# SECURITY.md ("Verifying releases"). Reproducible means: the same commit and version give the same
# bytes (sorted names, one fixed modification time, owner 0, no gzip timestamp). The modification
# time is SOURCE_DATE_EPOCH when set, else the commit time. Only the files listed below go in; there
# is never a .env, only .env.example.

set -euo pipefail

# What install.sh needs next to itself (see its header), plus the README for the reader.
readonly FILES=(install.sh compose.single.yml compose.cluster.yml Caddyfile Caddyfile.lb .env.example README.md)
readonly ARCHIVE="studyatrium-deploy.tar.gz"

die() { printf 'Error: %s\n' "$*" >&2; exit 1; }

[ "$#" -eq 2 ] || die "usage: $0 VERSION OUTDIR   (VERSION as X.Y.Z, without a leading v)"
VERSION="$1"
OUTDIR="$2"
[[ "${VERSION}" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "VERSION must be X.Y.Z, got '${VERSION}'"

SRC="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
NAME="studyatrium-deploy-${VERSION}"

if [ -z "${SOURCE_DATE_EPOCH:-}" ]; then
  SOURCE_DATE_EPOCH="$(git -C "${SRC}" log -1 --format=%ct 2>/dev/null)" \
    || die "no SOURCE_DATE_EPOCH and no git history to take the commit time from"
fi
[[ "${SOURCE_DATE_EPOCH}" =~ ^[0-9]+$ ]] || die "SOURCE_DATE_EPOCH must be a number of seconds, got '${SOURCE_DATE_EPOCH}'"

mkdir -p "${OUTDIR}"
OUTDIR="$(cd -- "${OUTDIR}" && pwd -P)"
WORK="$(mktemp -d)"
trap 'rm -rf "${WORK}"' EXIT
mkdir "${WORK}/${NAME}"

for file in "${FILES[@]}"; do
  [ -f "${SRC}/${file}" ] || die "${file} is missing next to this script"
  cp "${SRC}/${file}" "${WORK}/${NAME}/${file}"
done

# Replaces the one line "prefix..." in a file with "replacement"; anything but exactly one match
# means the file changed shape and the stamping would silently do nothing.
stamp() {
  local file="$1" pattern="$2" replacement="$3" count
  count="$(grep -c -- "${pattern}" "${file}" || true)"
  [ "${count}" = 1 ] || die "expected exactly one '${pattern}' line in ${file##*/}, found ${count}"
  sed -i.bak "s|${pattern}.*|${replacement}|" "${file}"
  rm -f "${file}.bak"
}
stamp "${WORK}/${NAME}/install.sh" '^STUDYATRIUM_RELEASE_VERSION=' "STUDYATRIUM_RELEASE_VERSION=\"${VERSION}\""
stamp "${WORK}/${NAME}/.env.example" '^STUDYATRIUM_VERSION=' "STUDYATRIUM_VERSION=${VERSION}"

# Same modes regardless of the checkout's umask or file system.
chmod 755 "${WORK}/${NAME}" "${WORK}/${NAME}/install.sh"
for file in "${FILES[@]}"; do
  [ "${file}" = install.sh ] || chmod 644 "${WORK}/${NAME}/${file}"
done

tar --sort=name --mtime="@${SOURCE_DATE_EPOCH}" --owner=0 --group=0 --numeric-owner \
  --format=gnu -C "${WORK}" -cf - "${NAME}" | gzip -n -9 > "${OUTDIR}/${ARCHIVE}"

printf '%s (%s)\n' "${OUTDIR}/${ARCHIVE}" "${NAME}"
