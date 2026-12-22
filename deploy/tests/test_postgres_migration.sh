#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Lukas Körber
# SPDX-License-Identifier: AGPL-3.0-only

# Checks the pure helpers of the PostgreSQL 16 -> 19 migration in deploy/install.sh and that its
# constants agree with deploy/compose.cluster.yml. Needs no root and no Docker.

set -euo pipefail

here="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
# shellcheck source=deploy/install.sh # resolved from the repository root, where CI runs shellcheck
. "${here}/../install.sh"
compose="${here}/../compose.cluster.yml"

failed=0
expect() { # DESCRIPTION WANTED GOT
  if [ "$2" = "$3" ]; then
    echo "ok   $1 -> '$3'"
  else
    echo "FAIL $1: wanted '$2', got '$3'"
    failed=1
  fi
}

# Version detection from the text of a PG_VERSION file.
expect "PG_VERSION '16\\n'" "16" "$(pg_major_from_version $'16\n')"
expect "PG_VERSION '17'" "17" "$(pg_major_from_version '17')"
expect "PG_VERSION with spaces" "16" "$(pg_major_from_version '  16  ')"
expect "PG_VERSION empty" "fail" "$(pg_major_from_version '' || printf fail)"
expect "PG_VERSION garbage" "fail" "$(pg_major_from_version 'cat: no such file' || printf fail)"
expect "PG_VERSION minor version" "fail" "$(pg_major_from_version '16.4' || printf fail)"

# What --update does.
expect "old data, not migrated" "migrate" "$(pg_migration_action '' 16)"
expect "old data, interrupted before" "migrate" "$(pg_migration_action migrating 16)"
expect "old data, already migrated" "none" "$(pg_migration_action 19 16)"
expect "no old volume" "none" "$(pg_migration_action '' '')"
expect "no old volume, marked" "none" "$(pg_migration_action 19 '')"
expect "old data of 17" "migrate" "$(pg_migration_action '' 17)"
expect "old volume claims 19" "unsupported" "$(pg_migration_action '' 19)"
expect "old volume claims 20" "unsupported" "$(pg_migration_action '' 20)"

# Disk space: a 1 GiB database.
expect "space for the volume" "$((1048576 + 524288))" "$(pg_volume_space_kib 1048576)"
expect "space for the dump" "$((1048576 + 65536))" "$(pg_dump_space_kib 1048576)"

# The constants agree with the compose file.
expect "compose project name" "${COMPOSE_PROJECT}" "$(sed -n 's/^name: *//p' "${compose}")"
expect "volume name" "studyatrium_postgres19-data" "$(pg_volume_name "${PG_VOLUME}")"
expect "legacy volume name" "studyatrium_postgres-data" "$(pg_volume_name "${PG_LEGACY_VOLUME}")"
expect "volume mounted at the parent of PGDATA" "1" "$(grep -c -- "- ${PG_VOLUME}:/var/lib/postgresql\$" "${compose}")"
expect "legacy volume still declared" "1" "$(grep -c "^  ${PG_LEGACY_VOLUME}:\$" "${compose}")"
expect "postgres and backup run the target major" "2" "$(grep -c "image: postgres:${PG_TARGET_MAJOR}-alpine\$" "${compose}")"
expect "no other postgres image" "2" "$(grep -c 'image: postgres:' "${compose}")"

exit "${failed}"
