#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Lukas Körber
# SPDX-License-Identifier: AGPL-3.0-only

# Checks docker_install_source of deploy/install.sh against fake os-release values. Needs no root,
# no Docker and no package manager: `command` is shadowed so the tools are "present" or "absent".

set -euo pipefail

# shellcheck source=deploy/install.sh # resolved from the repository root, where CI runs shellcheck
. "$(dirname -- "${BASH_SOURCE[0]}")/../install.sh"

HAVE=""
# shellcheck disable=SC2329 # called indirectly: install.sh runs `command -v`
command() { # only `command -v NAME` is used by the function under test
  [ "$1" = "-v" ] || builtin command "$@"
  case " ${HAVE} " in *" $2 "*) return 0 ;; *) return 1 ;; esac
}

failed=0
expect() { # EXPECTED OS_ID OS_LIKE OS_CODENAME TOOLS...
  local want=$1; OS_ID=$2; OS_LIKE=$3; OS_CODENAME=$4; shift 4; HAVE="$*"
  local got; got="$(docker_install_source)"
  if [ "${got}" = "${want}" ]; then
    echo "ok   ${OS_ID} [${OS_LIKE}] ${OS_CODENAME:-no-codename} (${HAVE}) -> '${got}'"
  else
    echo "FAIL ${OS_ID} [${OS_LIKE}] ${OS_CODENAME:-no-codename} (${HAVE}): wanted '${want}', got '${got}'"
    failed=1
  fi
}

expect "apt:debian" debian ""              bookworm apt-get
expect "apt:debian" raspbian "debian"      bookworm apt-get
expect "apt:ubuntu" ubuntu "debian"        noble    apt-get
expect "apt:ubuntu" linuxmint "ubuntu debian" noble apt-get
expect ""           debian ""              ""       apt-get
expect ""           debian ""              bookworm ""
expect "dnf:rhel"   rocky "rhel centos fedora" "" dnf
expect "dnf:rhel"   almalinux "rhel centos fedora" "" dnf
expect "dnf:rhel"   rhel "fedora"          ""       dnf
expect "dnf:rhel"   centos "rhel fedora"   ""       dnf
expect ""           rocky "rhel centos fedora" ""   ""
expect ""           fedora ""              ""       dnf
expect ""           arch ""                ""       pacman
exit "${failed}"
