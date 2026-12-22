#!/usr/bin/env bash
# SPDX-FileCopyrightText: 2026 Lukas Körber
# SPDX-License-Identifier: AGPL-3.0-only

# Installs StudyAtrium on this Linux host with Docker Compose: the single container
# (compose.single.yml) or the cluster (compose.cluster.yml). It checks Docker, asks a few
# questions (or takes flags), writes the configuration with freshly generated passwords, starts the
# stack, waits until it is healthy and prints the address and the one-time setup code.
#
#   sudo ./install.sh              interactive
#   sudo ./install.sh --yes ...    no questions, flags only (see --help)
#   sudo ./install.sh --update     move an existing installation to a newer release
#   sudo ./install.sh --uninstall  stop it (data is kept; --purge deletes the data as well)
#
# The script installs nothing but what lies next to it: compose.single.yml, compose.cluster.yml,
# Caddyfile, Caddyfile.lb and .env.example. They come from a git checkout (this directory) or from
# the release assets, downloaded together with this script. Nothing is fetched from a branch.
#
# Details: deploy/README.md, section "Install script".

set -euo pipefail

# The release this script and the files next to it belong to. A release stamps this line; it is the
# image tag the installation is pinned to. Empty (as in a git checkout) means: ask the GitHub API
# for the latest release (documented fallback, see --version in --help). The image tag is a
# release number without the leading "v".
STUDYATRIUM_RELEASE_VERSION=""

readonly REPO="lukislp/studyatrium"
readonly DEFAULT_DIR="/opt/studyatrium"
readonly MARKER=".studyatrium-install"
readonly WAIT_SECONDS=300

# PostgreSQL of the cluster variant. COMPOSE_PROJECT is the `name:` of compose.cluster.yml (volumes
# are called <project>_<volume>); deploy/tests checks all of this against the compose file.
readonly COMPOSE_PROJECT="studyatrium"
readonly PG_TARGET_MAJOR=19
readonly PG_VOLUME="postgres19-data"
readonly PG_LEGACY_VOLUME="postgres-data"
readonly PG_HELPER_IMAGE="alpine:3.25"
readonly PG_OLD_CONTAINER="studyatrium-pg-migrate-old"
readonly PG_DUMP_NAME="pre-postgres19-upgrade.dump"

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
readonly SCRIPT_DIR

# ---------------------------------------------------------------------------------------------
# Output

if [ -t 1 ] && [ -z "${NO_COLOR:-}" ] && [ "${TERM:-dumb}" != "dumb" ]; then
  C_BOLD=$'\033[1m'; C_RED=$'\033[31m'; C_YELLOW=$'\033[33m'; C_GREEN=$'\033[32m'; C_OFF=$'\033[0m'
else
  C_BOLD=""; C_RED=""; C_YELLOW=""; C_GREEN=""; C_OFF=""
fi

info() { printf '%s\n' "$*"; }
step() { printf '\n%s==>%s %s\n' "${C_BOLD}" "${C_OFF}" "$*"; }
ok()   { printf '%s%s%s\n' "${C_GREEN}" "$*" "${C_OFF}"; }
warn() { printf '%sWarning:%s %s\n' "${C_YELLOW}" "${C_OFF}" "$*" >&2; }
die()  { printf '%sError:%s %s\n' "${C_RED}" "${C_OFF}" "$*" >&2; exit 1; }

usage() {
  cat <<'EOF'
Usage: sudo ./install.sh [options]

Installs StudyAtrium with Docker Compose. Run it as root (or with sudo) on Debian, Ubuntu,
Raspberry Pi OS, Rocky Linux, AlmaLinux, RHEL or CentOS Stream (amd64 or arm64); other Linux distributions work if Docker is already installed.

Mode (default: install):
  --update              Move an existing installation to another release (--version, or the
                        release this script belongs to) and restart it. Keeps .env and all data.
                        A cluster that still runs PostgreSQL 16 is moved to PostgreSQL 19 first
                        (asks once; the old database volume is kept).
  --uninstall           Stop and remove the containers. Volumes (the data) are kept.
    --purge             With --uninstall: also delete the data volumes. Asks you to type DELETE
                        (with --yes: the two flags --purge --yes are the confirmation).

Install options (every question has a flag; --yes answers the rest with the default):
  --yes                 Never ask, use flags and defaults. Without it the script asks.
  --variant NAME        single (one container, SQLite; default; for one person, a family or a
                        small group) or cluster (PostgreSQL, Redis, several web replicas, load
                        balancer, nightly backup; for many users)
  --dir PATH            Install directory (default: /opt/studyatrium)
  --domain NAME         Public name: turns on Caddy with automatic Let's Encrypt HTTPS (DNS must
                        point at this host, ports 80 and 443 must be free and reachable).
                        Without it the app is published for your own reverse proxy.
  --public-host NAME    With your own proxy: the name people sign in on, pins the passkey domain
  --bind ADDRESS        Address the app is published on without Caddy (default 127.0.0.1;
                        0.0.0.0 for a proxy on another machine, behind a firewall)
  --port PORT           Port it is published on (default 8080)
  --proxy-ip IP         Your reverse proxy runs on ANOTHER machine: its IP address, or
  --proxy-network CIDR  its network, so the server believes its X-Forwarded-* headers
  --replicas N          Cluster only: web replicas (default 2)
  --backup-dir PATH     Cluster only: directory for the nightly dumps (default: <dir>/backups)
  --backup-hour H       Cluster only: UTC hour of the daily dump (default 3)
  --backup-keep-days N  Cluster only: days a dump is kept (default 14)
  --tz ZONE             Time zone, an IANA name (default: this host's)
  --version X.Y.Z       Release to run. Default: the release this script belongs to; when a
                        checkout does not carry one, the latest release is looked up through the
                        GitHub API (api.github.com), a fallback that needs internet access.
  --install-docker      Install Docker from Docker's official repository when it is
                        missing (Debian, Ubuntu, Rocky, AlmaLinux, RHEL, CentOS Stream). Interactive runs ask instead (default answer: yes).
                        With --yes and without this flag the script never installs software: it
                        stops and tells you how to install Docker.
  -h, --help            This text

Without --domain, --proxy-ip, --proxy-network or --public-host, an interactive run first asks how
people will reach StudyAtrium (own domain with Caddy, behind your own reverse proxy, or only on
this machine); a flag that answers a question skips it.

The compose files must lie next to this script (a git checkout, or the release assets downloaded
together with it). The configuration is written to <dir>/.env (mode 0600) with generated
passwords; an existing .env is never overwritten.
EOF
}

# ---------------------------------------------------------------------------------------------
# Options

MODE="install"
PURGE=0
ASSUME_YES=0
ORIGINAL_ARGS=()
INSTALL_DOCKER=0
OPT_VARIANT=""
OPT_DIR=""
OPT_DOMAIN=""
OPT_PUBLIC_HOST=""
OPT_BIND=""
OPT_PORT=""
OPT_PROXY_IP=""
OPT_PROXY_NET=""
OPT_REPLICAS=""
OPT_BACKUP_DIR=""
OPT_BACKUP_HOUR=""
OPT_BACKUP_KEEP=""
OPT_TZ=""
OPT_VERSION=""

need_value() { [ "$#" -ge 2 ] && [ -n "$2" ] || die "Option $1 needs a value (see --help)."; }

parse_args() {
  while [ "$#" -gt 0 ]; do
    case "$1" in
      -h|--help) usage; exit 0 ;;
      --yes|-y) ASSUME_YES=1 ;;
      --update) MODE="update" ;;
      --uninstall) MODE="uninstall" ;;
      --purge) PURGE=1 ;;
      --install-docker) INSTALL_DOCKER=1 ;;
      --variant) need_value "$@"; OPT_VARIANT="$2"; shift ;;
      --dir) need_value "$@"; OPT_DIR="$2"; shift ;;
      --domain) need_value "$@"; OPT_DOMAIN="$2"; shift ;;
      --public-host) need_value "$@"; OPT_PUBLIC_HOST="$2"; shift ;;
      --bind) need_value "$@"; OPT_BIND="$2"; shift ;;
      --port) need_value "$@"; OPT_PORT="$2"; shift ;;
      --proxy-ip) need_value "$@"; OPT_PROXY_IP="$2"; shift ;;
      --proxy-network) need_value "$@"; OPT_PROXY_NET="$2"; shift ;;
      --replicas) need_value "$@"; OPT_REPLICAS="$2"; shift ;;
      --backup-dir) need_value "$@"; OPT_BACKUP_DIR="$2"; shift ;;
      --backup-hour) need_value "$@"; OPT_BACKUP_HOUR="$2"; shift ;;
      --backup-keep-days) need_value "$@"; OPT_BACKUP_KEEP="$2"; shift ;;
      --tz) need_value "$@"; OPT_TZ="$2"; shift ;;
      --version) need_value "$@"; OPT_VERSION="${2#v}"; shift ;;
      *) die "Unknown option: $1 (see --help)." ;;
    esac
    shift
  done
  if [ "${PURGE}" -eq 1 ] && [ "${MODE}" != "uninstall" ]; then
    die "--purge only goes with --uninstall."
  fi
}

# ---------------------------------------------------------------------------------------------
# Small helpers

interactive() { [ "${ASSUME_YES}" -eq 0 ]; }

# ask VAR "Question" "default": a flag that is already set wins, --yes takes the default.
ask() {
  local var=$1 question=$2 default=$3 reply
  if [ -n "${!var}" ]; then return 0; fi
  if ! interactive; then printf -v "${var}" '%s' "${default}"; return 0; fi
  read -r -p "${question}${default:+ [${default}]}: " reply || die "No input (use --yes with flags to run without questions)."
  printf -v "${var}" '%s' "${reply:-${default}}"
}

# ask_valid VAR "Question" "default" VALIDATOR "what is wrong": like ask, but checks the answer.
# A wrong flag value or a wrong answer without questions stops the script; a wrong typed answer is
# asked again.
ask_valid() {
  local var=$1 question=$2 default=$3 validator=$4 message=$5
  if [ -n "${!var}" ] || ! interactive; then
    ask "${var}" "${question}" "${default}"
    "${validator}" "${!var}" || die "${message}: ${!var}"
    return 0
  fi
  while true; do
    ask "${var}" "${question}" "${default}"
    "${validator}" "${!var}" && return 0
    warn "${message}: ${!var}"
    printf -v "${var}" '%s' ""
  done
}

# ask_choice VAR DEFAULT "word1 word2 ...": the menu was printed by the caller; the answer is the
# number or the word. A flag that is already set wins, without questions the default is taken.
ask_choice() {
  local var=$1 default=$2 words=$3 reply w n default_n=1
  n=0
  for w in ${words}; do n=$((n + 1)); if [ "${w}" = "${default}" ]; then default_n=${n}; fi; done
  if [ -n "${!var}" ] || ! interactive; then
    [ -n "${!var}" ] || printf -v "${var}" '%s' "${default}"
    return 0
  fi
  while true; do
    read -r -p "Your choice [${default_n}]: " reply || die "No input (use --yes with flags to run without questions)."
    reply="${reply:-${default_n}}"
    reply="$(printf '%s' "${reply}" | tr '[:upper:]' '[:lower:]')"
    n=0
    for w in ${words}; do
      n=$((n + 1))
      if [ "${reply}" = "${n}" ] || [ "${reply}" = "${w}" ]; then printf -v "${var}" '%s' "${w}"; return 0; fi
    done
    warn "Please answer with a number from 1 to ${n}."
  done
}

# confirm "Question" default(y|n): true for yes. Without questions the default decides.
confirm() {
  local question=$1 default=$2 reply hint
  if ! interactive; then [ "${default}" = "y" ]; return; fi
  if [ "${default}" = "y" ]; then hint="Y/n"; else hint="y/N"; fi
  read -r -p "${question} [${hint}]: " reply || die "No input (use --yes with flags to run without questions)."
  reply="${reply:-${default}}"
  case "${reply}" in [Yy]|[Yy][Ee][Ss]) return 0 ;; *) return 1 ;; esac
}

is_uint() { [[ "$1" =~ ^[0-9]+$ ]]; }

valid_hostname() { [[ "$1" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$ ]]; }
valid_hostname_or_empty() { [ -z "$1" ] || valid_hostname "$1"; }

valid_abs_path() { [[ "$1" == /* ]]; }

valid_port() { is_uint "$1" && [ "$1" -ge 1 ] && [ "$1" -le 65535 ]; }

# valid_ip ADDRESS: a dotted IPv4 address (octets 0-255) or something that looks like IPv6.
valid_ip() {
  local ip=$1 o
  if [[ "${ip}" == *:* ]]; then [[ "${ip}" =~ ^[0-9A-Fa-f.:]+$ ]]; return; fi
  [[ "${ip}" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || return 1
  local IFS=.
  for o in ${ip}; do [ "$((10#${o}))" -le 255 ] || return 1; done
}

valid_cidr() { # ADDRESS/PREFIX
  local ip=${1%/*} prefix=${1#*/} max=32
  [[ "$1" == */* ]] && valid_ip "${ip}" && is_uint "${prefix}" || return 1
  [[ "${ip}" == *:* ]] && max=128
  [ "${prefix}" -le "${max}" ]
}

valid_ip_or_cidr() { if [[ "$1" == */* ]]; then valid_cidr "$1"; else valid_ip "$1"; fi; }

random_secret() {
  # 48 hex characters from the kernel's random source: letters and digits only, which the
  # PostgreSQL connection string needs. No secret ever reaches the output.
  local s
  s="$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
  [ "${#s}" -eq 48 ] || die "Could not read random data."
  printf '%s' "${s}"
}

# set_var FILE KEY VALUE: replaces the first "KEY=" or "#KEY=" line, or appends the line.
set_var() {
  local file=$1 key=$2 value=$3 tmp
  tmp="$(mktemp "${file}.XXXXXX")"
  K="${key}" V="${value}" awk '
    BEGIN { k = ENVIRON["K"]; v = ENVIRON["V"]; done = 0 }
    {
      if (!done && (substr($0, 1, length(k) + 1) == k "=" || substr($0, 1, length(k) + 2) == "#" k "=")) {
        print k "=" v; done = 1
      } else {
        print
      }
    }
    END { if (!done) print k "=" v }
  ' "${file}" > "${tmp}"
  chmod 0600 "${tmp}"
  mv -f "${tmp}" "${file}"
}

get_var() { # FILE KEY: value of an active KEY= line, empty if absent
  local line
  line="$(grep -m1 "^$2=" "$1" || true)"
  printf '%s' "${line#*=}"
}

# ---------------------------------------------------------------------------------------------
# Preflight

require_root() {
  [ "$(id -u)" -eq 0 ] || die "Run this script as root, for example: sudo $0 $*"
}

check_platform() {
  [ "$(uname -s)" = "Linux" ] || die "This script is for Linux. For other systems see deploy/README.md."
  case "$(uname -m)" in
    x86_64|amd64|aarch64|arm64) ;;
    *) die "Unsupported CPU architecture $(uname -m): the images exist for amd64 and arm64 only." ;;
  esac
  OS_ID="unknown"; OS_LIKE=""; OS_CODENAME=""; OS_NAME="Linux"
  if [ -r /etc/os-release ]; then
    # shellcheck disable=SC1091
    OS_ID="$(. /etc/os-release && printf '%s' "${ID:-unknown}")"
    # shellcheck disable=SC1091
    OS_LIKE="$(. /etc/os-release && printf '%s' "${ID_LIKE:-}")"
    # shellcheck disable=SC1091
    OS_CODENAME="$(. /etc/os-release && printf '%s' "${UBUNTU_CODENAME:-${VERSION_CODENAME:-}}")"
    # shellcheck disable=SC1091
    OS_NAME="$(. /etc/os-release && printf '%s' "${PRETTY_NAME:-Linux}")"
  fi
  info "System: ${OS_NAME} ($(uname -m))"
}

docker_ready() {
  command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1 && docker info >/dev/null 2>&1
}

# docker_install_source: how Docker's official repository can be used on this host, one of
# "apt:debian", "apt:ubuntu", "dnf:rhel" (Rocky, AlmaLinux, RHEL, CentOS Stream), else nothing.
docker_install_source() {
  local family=""
  case "${OS_ID}" in
    ubuntu) family="ubuntu" ;;
    debian|raspbian) family="debian" ;;
    *)
      case " ${OS_LIKE} " in
        *" ubuntu "*) family="ubuntu" ;;
        *" debian "*) family="debian" ;;
      esac ;;
  esac
  if [ -n "${family}" ] && [ -n "${OS_CODENAME}" ] && command -v apt-get >/dev/null 2>&1; then
    printf 'apt:%s' "${family}"
    return 0
  fi
  case "${OS_ID} ${OS_LIKE} " in
    rhel\ *|rocky\ *|almalinux\ *|centos\ *|*\ rhel\ *|*\ centos\ *)
      if command -v dnf >/dev/null 2>&1; then printf 'dnf:rhel'; fi ;;
  esac
}

# logged COMMAND...: runs it with all output appended to ${INSTALL_LOG}; on failure shows the end
# of the log and its path, then stops. (dpkg prints about 90 lines that -qq does not silence.)
logged() {
  "$@" >> "${INSTALL_LOG}" 2>&1 && return 0
  warn "Command failed: $*"
  tail -n 30 "${INSTALL_LOG}" >&2 || true
  die "Docker installation failed. The full output is in ${INSTALL_LOG}."
}

# install_docker_apt FAMILY: Docker's official apt repository, as documented at
# docs.docker.com/engine/install: the repository key is fetched over HTTPS, packages are verified
# by apt. Never `curl | sh`. FAMILY is debian or ubuntu.
install_docker_apt() {
  local family=$1
  step "Installing Docker Engine from Docker's apt repository"
  export DEBIAN_FRONTEND=noninteractive
  logged apt-get update -qq
  logged apt-get install -y -qq ca-certificates curl
  install -m 0755 -d /etc/apt/keyrings
  logged curl -fsSL "https://download.docker.com/linux/${family}/gpg" -o /etc/apt/keyrings/docker.asc
  chmod a+r /etc/apt/keyrings/docker.asc
  cat > /etc/apt/sources.list.d/docker.sources <<EOF
Types: deb
URIs: https://download.docker.com/linux/${family}
Suites: ${OS_CODENAME}
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
  logged apt-get update -qq
  logged apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
  systemctl enable --now docker >/dev/null 2>&1 || true
  ok "Docker Engine installed (done)."
}

# The last 8 hex digits of the fingerprint of Docker's package signing key
# (060A 61C5 1B55 8A7F 742B 77AA C52F EB6B 621E 9F35, docs.docker.com/engine/install/rhel/).
readonly DOCKER_RPM_KEY_ID="621e9f35"

# newest_installed_kernel: version of the newest installed kernel package, in `uname -r` form.
newest_installed_kernel() {
  rpm -q --qf '%{VERSION}-%{RELEASE}.%{ARCH}\n' kernel-core 2>/dev/null | sort -V | tail -n 1
}

# kernel_update_pending: a newer kernel is installed than the one running (a reboot is due).
kernel_update_pending() {
  local newest
  newest="$(newest_installed_kernel)"
  [ -n "${newest}" ] && [ "${newest}" != "$(uname -r)" ]
}

# start_docker_dnf: starts the service. A failure right after a kernel update is the known case
# where the netfilter modules exist only for the new kernel: ask for a reboot instead of failing.
start_docker_dnf() {
  systemctl enable --now docker >> "${INSTALL_LOG}" 2>&1 && return 0
  journalctl -u docker -n 30 --no-pager >> "${INSTALL_LOG}" 2>&1 || true
  if kernel_update_pending; then
    die "Docker is installed, but it needs kernel modules that came with a kernel update ($(uname -r) is running, $(newest_installed_kernel) is installed). Reboot this machine and run the same command again: sudo $0 ${ORIGINAL_ARGS[*]}"
  fi
  tail -n 30 "${INSTALL_LOG}" >&2 || true
  die "Docker was installed but does not start. The full output is in ${INSTALL_LOG}."
}

# install_docker_dnf: Docker's official dnf repository for RHEL-family systems, as documented at
# docs.docker.com/engine/install/rhel/. The repo file and the key come over HTTPS, the key id is
# checked, packages are verified by dnf. Works with dnf4 and dnf5. Never `curl | sh`.
install_docker_dnf() {
  step "Installing Docker Engine from Docker's dnf repository"
  if rpm -q podman-docker >/dev/null 2>&1; then
    die "The package podman-docker is installed; it provides a fake 'docker' command and conflicts with Docker Engine. Remove it first (sudo dnf remove podman-docker) and run this script again."
  fi
  if kernel_update_pending; then
    warn "A kernel update is installed but not running yet (reboot pending). Docker may not start until this machine is rebooted."
  fi
  if ! command -v curl >/dev/null 2>&1; then logged dnf -y -q install curl; fi
  logged curl -fsSL https://download.docker.com/linux/rhel/docker-ce.repo -o /etc/yum.repos.d/docker-ce.repo
  logged rpm --import https://download.docker.com/linux/rhel/gpg
  rpm -q "gpg-pubkey-${DOCKER_RPM_KEY_ID}" >/dev/null 2>&1 \
    || die "Docker's package key (fingerprint 060A 61C5 1B55 8A7F 742B 77AA C52F EB6B 621E 9F35) is not installed after the import; stopping. Details: ${INSTALL_LOG}"
  logged dnf -y -q install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
  start_docker_dnf
  ok "Docker Engine installed (done)."
  if command -v getenforce >/dev/null 2>&1 && [ "$(getenforce)" = "Enforcing" ]; then
    info "SELinux stays enforcing. Docker's containers run with Docker's default SELinux setting; nothing was changed."
  fi
}

# install_docker: installs Docker Engine and the Compose plugin from Docker's official repository
# for this host, or stops with the manual instructions.
install_docker() {
  local src
  src="$(docker_install_source)"
  [ -n "${src}" ] || die "Automatic Docker installation supports Debian, Ubuntu, Raspberry Pi OS, Rocky Linux, AlmaLinux, RHEL and CentOS Stream only. Install Docker Engine and the Compose plugin as described at https://docs.docker.com/engine/install/ and run this script again."
  INSTALL_LOG="$(mktemp /tmp/studyatrium-docker-install.XXXXXX.log)"
  chmod 0600 "${INSTALL_LOG}"
  info "Details go to ${INSTALL_LOG}"
  case "${src}" in
    apt:*) install_docker_apt "${src#apt:}" ;;
    dnf:*) install_docker_dnf ;;
  esac
}

check_docker() {
  if docker_ready; then
    info "Docker: $(docker --version)"
    return 0
  fi
  if command -v docker >/dev/null 2>&1 && ! docker compose version >/dev/null 2>&1; then
    warn "Docker is installed but the Compose v2 plugin (docker compose) is missing."
  elif command -v docker >/dev/null 2>&1; then
    warn "Docker is installed but the daemon does not answer (is it running? try: systemctl start docker)."
  else
    warn "Docker is not installed."
  fi
  if [ "${INSTALL_DOCKER}" -eq 1 ] || offer_docker_install; then
    install_docker
    docker_ready || die "Docker is still not usable after the installation."
    return 0
  fi
  die "Docker Engine with Compose v2 is required. Install it as described at https://docs.docker.com/engine/install/ (or run this script with --install-docker on Debian, Ubuntu, Rocky Linux, AlmaLinux or RHEL)."
}

# offer_docker_install: only in interactive runs, only when Docker is missing altogether and the
# host is supported. The default answer is yes; unattended runs (--yes) never get here, so they
# never install software unless --install-docker says so.
offer_docker_install() {
  interactive || return 1
  command -v docker >/dev/null 2>&1 && return 1
  [ -n "$(docker_install_source)" ] || return 1
  info "StudyAtrium runs in Docker containers. The script can install Docker Engine and the Compose"
  info "plugin for you from Docker's official package repository (download.docker.com; the package"
  info "manager verifies the packages). This takes a minute and changes this machine's package sources."
  confirm "Install Docker now?" y
}

# ---------------------------------------------------------------------------------------------
# Files and release

required_files() { # variant
  case "$1" in
    single) printf '%s\n' compose.single.yml Caddyfile .env.example ;;
    cluster) printf '%s\n' compose.cluster.yml Caddyfile Caddyfile.lb .env.example ;;
  esac
}

check_files() {
  local variant=$1 f missing=0
  while IFS= read -r f; do
    if [ ! -f "${SCRIPT_DIR}/${f}" ]; then
      warn "Missing next to this script: ${f}"
      missing=1
    fi
  done < <(required_files "${variant}")
  [ "${missing}" -eq 0 ] || die "The compose files must lie next to install.sh: use a git checkout (deploy/), or download install.sh together with compose.single.yml, compose.cluster.yml, Caddyfile, Caddyfile.lb and .env.example from the same release (https://github.com/${REPO}/releases)."
}

copy_files() { # variant dir
  local variant=$1 dir=$2 f
  [ "$(cd -- "${dir}" && pwd -P)" = "${SCRIPT_DIR}" ] && return 0
  while IFS= read -r f; do
    [ "${f}" = ".env.example" ] && continue
    install -m 0644 "${SCRIPT_DIR}/${f}" "${dir}/${f}"
  done < <(required_files "${variant}")
}

resolve_version() {
  if [ -n "${OPT_VERSION}" ]; then
    VERSION="${OPT_VERSION}"; VERSION_SOURCE="--version"
  elif [ -n "${STUDYATRIUM_RELEASE_VERSION}" ]; then
    VERSION="${STUDYATRIUM_RELEASE_VERSION#v}"; VERSION_SOURCE="the release of this script"
  else
    command -v curl >/dev/null 2>&1 || die "curl is needed to look up the latest release (or pass --version X.Y.Z)."
    local json tag
    json="$(curl -fsSL --max-time 20 -H 'Accept: application/vnd.github+json' "https://api.github.com/repos/${REPO}/releases/latest")" \
      || die "Could not look up the latest release at api.github.com. Pass --version X.Y.Z."
    tag="$(printf '%s' "${json}" | sed -n 's/.*"tag_name"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1)"
    [ -n "${tag}" ] || die "The GitHub API answer carried no release tag. Pass --version X.Y.Z."
    VERSION="${tag#v}"; VERSION_SOURCE="the latest release (GitHub API)"
  fi
  [[ "${VERSION}" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.+-][0-9A-Za-z.-]+)*$ ]] || die "Not a release number: ${VERSION}"
}

detect_timezone() {
  local link
  if link="$(readlink /etc/localtime 2>/dev/null)" && [[ "${link}" == *zoneinfo/* ]]; then
    printf '%s' "${link#*zoneinfo/}"
  elif [ -r /etc/timezone ]; then
    head -n 1 /etc/timezone
  else
    printf 'Europe/Berlin'
  fi
}

port_in_use() { # port
  command -v ss >/dev/null 2>&1 || return 1
  ss -H -ltn 2>/dev/null | awk '{print $4}' | grep -Eq "[:.]$1\$"
}

# ---------------------------------------------------------------------------------------------
# Compose

# dc_with COMPOSE_FILE ARGS...: docker compose for this installation with the given compose file.
dc_with() {
  local file=$1
  shift
  docker compose --project-directory "${DIR}" --env-file "${DIR}/.env" -f "${file}" ${PROFILE_ARGS[@]+"${PROFILE_ARGS[@]}"} "$@"
}

dc() { dc_with "${DIR}/compose.${VARIANT}.yml" "$@"; } # ARGS...: the installed compose file

load_install() { # reads the marker of an existing installation
  [ -f "${DIR}/${MARKER}" ] && [ -f "${DIR}/.env" ] || die "No StudyAtrium installation found in ${DIR}."
  VARIANT="$(get_var "${DIR}/${MARKER}" variant)"
  [ "${VARIANT}" = "single" ] || [ "${VARIANT}" = "cluster" ] || die "${DIR}/${MARKER} does not name a variant."
  PROFILE_ARGS=()
  if [ "$(get_var "${DIR}/${MARKER}" caddy)" = "1" ]; then PROFILE_ARGS=(--profile caddy); fi
  PORT="$(get_var "${DIR}/.env" STUDYATRIUM_PORT)"; PORT="${PORT:-8080}"
  BIND="$(get_var "${DIR}/.env" STUDYATRIUM_BIND_ADDRESS)"; BIND="${BIND:-127.0.0.1}"
  ACCESS="$(get_var "${DIR}/${MARKER}" access)"
  DOMAIN=""
  if [ "$(get_var "${DIR}/${MARKER}" caddy)" = "1" ]; then DOMAIN="$(get_var "${DIR}/.env" STUDYATRIUM_DOMAIN)"; fi
}

start_stack() {
  step "Pulling images (the first time this takes a few minutes)"
  dc pull --quiet
  step "Starting StudyAtrium"
  if [ "${VARIANT}" = "cluster" ]; then
    # One web replica first: replicas that create the database schema at the same moment can
    # collide once (deploy/README.md, "Quick start"). Then the configured number.
    dc up -d --wait --wait-timeout "${WAIT_SECONDS}" --scale web=1
    local replicas
    replicas="$(get_var "${DIR}/.env" STUDYATRIUM_WEB_REPLICAS)"
    if [ "${replicas:-2}" != "1" ]; then
      dc up -d --wait --wait-timeout "${WAIT_SECONDS}"
    fi
  else
    dc up -d --wait --wait-timeout "${WAIT_SECONDS}"
  fi
}

wait_healthy() {
  # The same check as the compose health checks: only a plain 200 counts (plain HTTP without
  # X-Forwarded-Proto is answered with a redirect). The published port's peer is the Docker bridge,
  # which the compose files trust.
  local host=$BIND code="" i
  [ "${host}" = "0.0.0.0" ] && host="127.0.0.1"
  command -v curl >/dev/null 2>&1 || { warn "curl is not installed, skipping the final health check."; return 0; }
  step "Waiting for http://${host}:${PORT}/healthz/ready"
  for ((i = 0; i < WAIT_SECONDS / 2; i++)); do
    code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 -H 'X-Forwarded-Proto: https' "http://${host}:${PORT}/healthz/ready" || true)"
    if [ "${code}" = "200" ]; then ok "Healthy (HTTP 200)."; return 0; fi
    sleep 2
  done
  warn "No HTTP 200 from /healthz/ready (last answer: ${code:-none}). Logs: $(logs_command)"
  return 1
}

# The service whose log carries the setup code, and the command that shows it again.
log_service() { if [ "${VARIANT}" = "cluster" ]; then printf 'web'; else printf 'studyatrium'; fi; }

logs_command() {
  printf 'sudo docker compose --project-directory %s -f %s/compose.%s.yml logs %s' "${DIR}" "${DIR}" "${VARIANT}" "$(log_service)"
}

print_setup_code() {
  local logs="" code="" i
  for ((i = 0; i < 10; i++)); do
    logs="$(dc logs --no-color "$(log_service)" 2>/dev/null || true)"
    code="$(printf '%s\n' "${logs}" | grep -i -m1 -A2 'setup code' | grep -Eo '[A-Z0-9]{4}-[A-Z0-9]{4}' | head -n 1 || true)"
    [ -n "${code}" ] && break
    sleep 2
  done
  if [ -n "${code}" ]; then
    info "One-time setup code (the first passkey registration asks for it, keep it secret): ${C_BOLD}${code}${C_OFF}"
    info "Lost it? The server prints it at every start until the first account exists. Show it again with:"
  else
    info "No setup code in the logs: the installation was probably claimed already."
    info "Look again with:"
  fi
  info "  $(logs_command) | grep -i -A2 'setup code'"
}

public_url() {
  if [ -n "${DOMAIN}" ]; then
    printf 'https://%s' "${DOMAIN}"
  else
    local host=$BIND
    if [ "${host}" = "0.0.0.0" ]; then
      host="$(hostname -I 2>/dev/null | awk '{print $1}')"
      host="${host:-<this-host>}"
    fi
    printf 'http://%s:%s' "${host}" "${PORT}"
  fi
}

print_https_hint() {
  case "${ACCESS:-}" in
    domain) return 0 ;;
    local)
      info "          This only works on this machine. Sign-in with a passkey from other devices needs HTTPS:"
      info "          put a reverse proxy in front of it or switch to Caddy, see deploy/README.md, \"HTTPS: Caddy or"
      info "          your own proxy\" (https://github.com/${REPO}/blob/main/deploy/README.md)." ;;
    *)
      info "          That is plain HTTP for your own reverse proxy: passkeys and the server need HTTPS in"
      info "          front of it (deploy/README.md, \"HTTPS: Caddy or your own proxy\")." ;;
  esac
}

# print_firewall_hint: only prints; never changes the firewall. Caddy needs ports 80 and 443.
print_firewall_hint() {
  [ -n "${DOMAIN}" ] || return 0
  command -v firewall-cmd >/dev/null 2>&1 && [ "$(firewall-cmd --state 2>/dev/null || true)" = "running" ] || return 0
  info "          firewalld is running. Caddy needs ports 80 and 443 reachable; to open them:"
  info "            sudo firewall-cmd --permanent --add-service=http --add-service=https && sudo firewall-cmd --reload"
}

print_next_steps() {
  local url
  url="$(public_url)"
  step "Done"
  info "StudyAtrium is running."
  info "Address:  ${url}"
  print_https_hint
  print_firewall_hint
  print_setup_code
  cat <<EOF

Next steps
  - Open the address, then register the first passkey with the setup code. That makes you the owner.
  - Configuration: ${DIR}/.env (mode 0600, contains the generated passwords).
  - Backups: $( [ "${VARIANT}" = "cluster" ] && printf 'nightly PostgreSQL dumps in %s; copy them off this machine.' "$(get_var "${DIR}/.env" STUDYATRIUM_BACKUP_DIR)" || printf 'the server writes a weekly backup into its data volume; copy it off this machine (deploy/README.md, "Backups and restore").' )
  - Update:    download and verify the newer signed bundle (deploy/README.md, "Signed release bundle"),
               unpack it, then run from the NEW folder:  sudo ./install.sh --update --dir ${DIR}
  - Uninstall: sudo ${SCRIPT_DIR}/install.sh --uninstall --dir ${DIR}  (add --purge to delete the data)
EOF
}

# ---------------------------------------------------------------------------------------------
# Install

# This host's addresses (what `hostname -I` lists), one per line.
local_addresses() { hostname -I 2>/dev/null | tr ' ' '\n' | grep -v '^$' || true; }

# private_ip ADDRESS: not routable on the internet (RFC 1918, loopback, link-local, CGNAT, ULA).
private_ip() {
  case "$1" in
    10.*|127.*|192.168.*|169.254.*|100.6[4-9].*|100.[7-9][0-9].*|100.1[01][0-9].*|100.12[0-7].*) return 0 ;;
    172.1[6-9].*|172.2[0-9].*|172.3[01].*) return 0 ;;
    ::1|[fF][cCdD]*|[fF][eE]80:*) return 0 ;;
  esac
  return 1
}

# check_domain_dns DOMAIN: warns, never fails. Uses only the system resolver and this host's own
# addresses; no external "what is my IP" service is ever contacted.
check_domain_dns() {
  local domain=$1 resolved a l public=0 match=0
  command -v getent >/dev/null 2>&1 || { info "Not checked: whether ${domain} points at this host (getent is missing)."; return 0; }
  resolved="$(getent ahosts "${domain}" 2>/dev/null | awk '{print $1}' | sort -u || true)"
  if [ -z "${resolved}" ]; then
    warn "${domain} does not resolve yet. Create a DNS record (A, or AAAA for IPv6) that points it at this host's public IP address; until then Let's Encrypt cannot issue the certificate."
    return 0
  fi
  while IFS= read -r l; do
    private_ip "${l}" || public=1
    while IFS= read -r a; do [ "${a}" != "${l}" ] || match=1; done <<< "${resolved}"
  done < <(local_addresses)
  if [ "${match}" -eq 1 ]; then
    ok "${domain} resolves to an address of this host."
  elif [ "${public}" -eq 1 ]; then
    warn "${domain} resolves to $(printf '%s' "${resolved}" | tr '\n' ' ')which is not an address of this host. Point its DNS record at this host's public IP address, or Let's Encrypt will fail."
  else
    info "${domain} resolves to $(printf '%s' "${resolved}" | tr '\n' ' '). This host only has private addresses (it is behind a router), so the script cannot tell whether that is your public IP: make sure the router forwards ports 80 and 443 to this machine."
  fi
}

port_conflict() { # PORT HINT: warns and asks when the port is taken
  if port_in_use "$1"; then
    warn "Port $1 is already in use on this host: $2"
    ! interactive || confirm "Continue anyway?" n || die "Stopped. Free the port or choose another."
  fi
}

choose_variant() {
  if [ -z "${OPT_VARIANT}" ] && interactive; then
    step "Which variant?"
    info "  1) single   One container with SQLite. For one person, a family or a small group. (default)"
    info "  2) cluster  PostgreSQL, Redis, several replicas and nightly backups. For many users."
  fi
  ask_choice OPT_VARIANT single "single cluster"
  case "${OPT_VARIANT}" in single|cluster) VARIANT="${OPT_VARIANT}" ;; *) die "Variant must be single or cluster, not ${OPT_VARIANT}." ;; esac
}

# ACCESS is domain, proxy or local. Flags that belong to one way decide it without a question.
choose_access() {
  if [ -n "${OPT_DOMAIN}" ]; then
    ACCESS="domain"
  elif [ -n "${OPT_PROXY_IP}${OPT_PROXY_NET}${OPT_PUBLIC_HOST}" ]; then
    ACCESS="proxy"
  elif interactive; then
    step "How will people reach StudyAtrium?"
    info "  1) Own domain with automatic HTTPS (recommended)"
    info "       The script sets up Caddy, which gets a free Let's Encrypt certificate. Needs a domain"
    info "       name that points at this machine and ports 80 and 443 open to the internet."
    info "  2) Behind a reverse proxy I already run (nginx, Traefik, Nginx Proxy Manager, ...)"
    info "       The proxy handles HTTPS and forwards to StudyAtrium."
    info "  3) Only try it on this machine for now"
    info "       No HTTPS and no access from other devices. Good for a first look."
    local choice=""
    ask_choice choice domain "domain proxy local"
    ACCESS="${choice}"
  else
    ACCESS="local"
  fi
}

access_domain() {
  ask_valid OPT_DOMAIN "Your domain name, for example studyatrium.example.com" "" valid_hostname "Not a valid domain name"
  DOMAIN="${OPT_DOMAIN}"
  CADDY=1
  BIND="${OPT_BIND:-127.0.0.1}"
  PORT="${OPT_PORT:-8080}"
  PUBLIC_HOST="${DOMAIN}"
  local p
  for p in 80 443; do
    port_conflict "${p}" "Caddy needs ports 80 and 443 for Let's Encrypt."
  done
  check_domain_dns "${DOMAIN}"
  info "Let's Encrypt needs ${DOMAIN} to point at this host and ports 80 and 443 to be reachable from the internet."
}

# The proxy's address or network in one question; an IP and a CIDR go to different settings.
ask_proxy_source() {
  [ -z "${OPT_PROXY_IP}${OPT_PROXY_NET}" ] || return 0
  local addr=""
  ask_valid addr "IP address or network (CIDR) of the proxy, for example 192.168.1.10 or 192.168.1.0/24" "" valid_ip_or_cidr "Not an IP address or CIDR network"
  if [[ "${addr}" == */* ]]; then OPT_PROXY_NET="${addr}"; else OPT_PROXY_IP="${addr}"; fi
}

access_proxy() {
  local same_machine=1
  if [ -n "${OPT_PROXY_IP}${OPT_PROXY_NET}" ]; then
    same_machine=0
  elif interactive && ! confirm "Does the proxy run on this machine?" y; then
    same_machine=0
  fi
  if [ "${same_machine}" -eq 1 ]; then
    BIND="${OPT_BIND:-127.0.0.1}"
  else
    BIND="${OPT_BIND:-0.0.0.0}"
    if [ "${BIND}" = "0.0.0.0" ]; then
      warn "StudyAtrium will listen on every network interface of this machine so that the proxy can reach it. Use a firewall so that only the proxy may connect to the port, otherwise anyone on your network can bypass HTTPS."
    fi
    ask_proxy_source
  fi
  PROXY_IP="${OPT_PROXY_IP}" PROXY_NET="${OPT_PROXY_NET}"
  ask_valid OPT_PORT "Port StudyAtrium listens on (your proxy forwards to it)" "8080" valid_port "Not a port"
  PORT="${OPT_PORT}"
  if [ -z "${OPT_PUBLIC_HOST}" ] && interactive; then
    info "The name people sign in on is the address they type in the browser, for example"
    info "studyatrium.example.com. Passkeys are tied to it, so enter it exactly as your proxy serves it"
    info "(leave empty to derive it from each request)."
  fi
  ask_valid OPT_PUBLIC_HOST "Public name of your StudyAtrium" "" valid_hostname_or_empty "Not a valid host name"
  PUBLIC_HOST="${OPT_PUBLIC_HOST}"
  port_conflict "${PORT}" "choose another port."
}

access_local() {
  BIND="${OPT_BIND:-127.0.0.1}"
  PORT="${OPT_PORT:-8080}"
  valid_port "${PORT}" || die "Not a port: ${PORT}"
  if port_in_use "${PORT}" && [ -z "${OPT_PORT}" ] && interactive; then
    warn "Port ${PORT} is already in use on this host."
    ask_valid OPT_PORT "Port StudyAtrium listens on" "8081" valid_port "Not a port"
    PORT="${OPT_PORT}"
  fi
  port_conflict "${PORT}" "choose another port."
}

gather_config() {
  choose_variant
  ask_valid OPT_DIR "Install directory (an absolute path)" "${DEFAULT_DIR}" valid_abs_path "The install directory must be an absolute path"
  DIR="${OPT_DIR}"

  OPT_TZ="${OPT_TZ:-$(detect_timezone)}"
  ask OPT_TZ "Time zone" "${OPT_TZ}"

  DOMAIN="" CADDY=0 PROXY_IP="" PROXY_NET="" PUBLIC_HOST="${OPT_PUBLIC_HOST}"
  choose_access
  case "${ACCESS}" in
    domain) access_domain ;;
    proxy) access_proxy ;;
    *) access_local ;;
  esac
  valid_port "${PORT}" || die "Not a port: ${PORT}"
  [ -z "${PUBLIC_HOST}" ] || valid_hostname "${PUBLIC_HOST}" || die "Not a valid host name: ${PUBLIC_HOST}"
  [[ "${BIND}" =~ ^[0-9A-Fa-f.:]+$ ]] || die "Not an IP address: ${BIND}"
  [ -z "${PROXY_IP}" ] || valid_ip "${PROXY_IP}" || die "Not an IP address: ${PROXY_IP}"
  [ -z "${PROXY_NET}" ] || valid_cidr "${PROXY_NET}" || die "Not a CIDR network: ${PROXY_NET}"
  [[ "${OPT_TZ}" =~ ^[A-Za-z0-9_+/-]+$ ]] || die "Not a time zone name: ${OPT_TZ}"

  REPLICAS=2 BACKUP_DIR="" BACKUP_HOUR=3 BACKUP_KEEP=14
  if [ "${VARIANT}" = "cluster" ]; then
    ask OPT_REPLICAS "Number of web replicas" "2"
    REPLICAS="${OPT_REPLICAS}"
    is_uint "${REPLICAS}" && [ "${REPLICAS}" -ge 1 ] && [ "${REPLICAS}" -le 32 ] || die "Replicas must be a number from 1 to 32."
    ask OPT_BACKUP_DIR "Directory for the nightly database dumps" "${DIR}/backups"
    BACKUP_DIR="${OPT_BACKUP_DIR}"
    case "${BACKUP_DIR}" in /*) ;; *) die "The backup directory must be an absolute path." ;; esac
    ask OPT_BACKUP_HOUR "UTC hour of the daily dump (0-23)" "3"
    BACKUP_HOUR="${OPT_BACKUP_HOUR}"
    is_uint "${BACKUP_HOUR}" && [ "${BACKUP_HOUR}" -le 23 ] || die "The backup hour must be 0 to 23."
    ask OPT_BACKUP_KEEP "Days a dump is kept" "14"
    BACKUP_KEEP="${OPT_BACKUP_KEEP}"
    is_uint "${BACKUP_KEEP}" && [ "${BACKUP_KEEP}" -ge 1 ] || die "Days must be a positive number."
  fi
}

write_env() {
  local env="${DIR}/.env" tmp
  tmp="$(mktemp "${DIR}/.env.XXXXXX")"
  cp "${SCRIPT_DIR}/.env.example" "${tmp}"
  chmod 0600 "${tmp}"
  set_var "${tmp}" STUDYATRIUM_VERSION "${VERSION}"
  set_var "${tmp}" STUDYATRIUM_TZ "${OPT_TZ}"
  set_var "${tmp}" STUDYATRIUM_BIND_ADDRESS "${BIND}"
  set_var "${tmp}" STUDYATRIUM_PORT "${PORT}"
  if [ -n "${DOMAIN}" ]; then set_var "${tmp}" STUDYATRIUM_DOMAIN "${DOMAIN}"; fi
  if [ -n "${PUBLIC_HOST}" ]; then
    set_var "${tmp}" Fido2__ServerDomain "${PUBLIC_HOST}"
    set_var "${tmp}" Fido2__Origins__0 "https://${PUBLIC_HOST}"
  fi
  if [ -n "${PROXY_IP}" ]; then set_var "${tmp}" ForwardedHeaders__KnownProxies__0 "${PROXY_IP}"; fi
  if [ -n "${PROXY_NET}" ]; then set_var "${tmp}" ForwardedHeaders__KnownNetworks__2 "${PROXY_NET}"; fi
  if [ "${VARIANT}" = "cluster" ]; then
    set_var "${tmp}" STUDYATRIUM_POSTGRES_PASSWORD "$(random_secret)"
    set_var "${tmp}" STUDYATRIUM_REDIS_PASSWORD "$(random_secret)"
    set_var "${tmp}" STUDYATRIUM_WEB_REPLICAS "${REPLICAS}"
    set_var "${tmp}" STUDYATRIUM_BACKUP_DIR "${BACKUP_DIR}"
    set_var "${tmp}" STUDYATRIUM_BACKUP_HOUR "${BACKUP_HOUR}"
    set_var "${tmp}" STUDYATRIUM_BACKUP_KEEP_DAYS "${BACKUP_KEEP}"
  fi
  mv -n "${tmp}" "${env}"
  [ ! -e "${tmp}" ] || { rm -f "${tmp}"; die "${env} appeared while the script ran; it was left untouched."; }
}

do_install() {
  local requested_variant="${OPT_VARIANT}" existing
  OPT_DIR="${OPT_DIR:-}"
  DIR="${OPT_DIR:-${DEFAULT_DIR}}"

  # An existing installation is never reconfigured: the script only makes sure it is running.
  if [ -f "${DIR}/.env" ] && [ -f "${DIR}/${MARKER}" ]; then
    existing="$(get_var "${DIR}/${MARKER}" variant)"
    if [ -n "${requested_variant}" ] && [ "${requested_variant}" != "${existing}" ]; then
      die "${DIR} already holds a ${existing} installation; it is not converted to ${requested_variant}."
    fi
    step "Existing installation found in ${DIR}"
    info "${DIR}/.env and the data are left as they are. To change settings, edit ${DIR}/.env and run"
    info "this script again; to move to another release use --update."
    load_install
    check_files "${VARIANT}"
    start_stack
    wait_healthy || true
    print_next_steps
    return 0
  fi
  [ ! -e "${DIR}/.env" ] || die "${DIR}/.env exists but ${DIR}/${MARKER} does not: this is not an installation made by this script. Choose another --dir."

  gather_config
  check_files "${VARIANT}"
  resolve_version
  PROFILE_ARGS=()
  if [ "${CADDY}" -eq 1 ]; then PROFILE_ARGS=(--profile caddy); fi

  step "Plan"
  info "Variant:      ${VARIANT}$( [ "${VARIANT}" = "cluster" ] && printf ' (%s web replica(s))' "${REPLICAS}" )"
  info "Directory:    ${DIR}"
  info "Release:      ${VERSION} (${VERSION_SOURCE})"
  info "Time zone:    ${OPT_TZ}"
  case "${ACCESS}" in
    domain) info "HTTPS:        Caddy with Let's Encrypt for ${DOMAIN}" ;;
    proxy) info "Published on: ${BIND}:${PORT} (plain HTTP, for your own reverse proxy)" ;;
    *) info "Published on: ${BIND}:${PORT} (plain HTTP, only for trying it out)" ;;
  esac
  [ -z "${PROXY_IP}${PROXY_NET}" ] || info "Proxy:        ${PROXY_IP:+${PROXY_IP} }${PROXY_NET}"
  [ "${VARIANT}" != "cluster" ] || info "Backups:      ${BACKUP_DIR}, daily from ${BACKUP_HOUR}:00 UTC, ${BACKUP_KEEP} days kept"
  confirm "Continue?" y || die "Cancelled."

  mkdir -p "${DIR}"
  chmod 0755 "${DIR}"
  if [ "${VARIANT}" = "cluster" ]; then
    mkdir -p "${BACKUP_DIR}"
  fi
  copy_files "${VARIANT}" "${DIR}"
  write_env
  {
    printf 'variant=%s\n' "${VARIANT}"
    printf 'caddy=%s\n' "${CADDY}"
    printf 'access=%s\n' "${ACCESS}"
    if [ "${VARIANT}" = "cluster" ]; then printf 'postgres=%s\n' "${PG_TARGET_MAJOR}"; fi
  } > "${DIR}/${MARKER}"
  info "Configuration written to ${DIR}/.env (mode 0600)."

  start_stack
  wait_healthy || die "The stack started but is not answering. See the logs above."
  print_next_steps
}

# ---------------------------------------------------------------------------------------------
# PostgreSQL 16 -> 19 (cluster variant)
#
# PostgreSQL 19 cannot read a 16 data directory, and the 19 image keeps its data in another place
# (volume mounted at /var/lib/postgresql, data in 19/docker), so the cluster uses a NEW volume
# (postgres19-data) and --update moves the data over: a temporary postgres:16 on the old volume,
# pg_dump of the application database, restore into the new 19 server, comparison, start. The old
# volume (postgres-data) is kept; the only thing that writes to it is the temporary server's own
# start-up. The database and its only role are created by the image from .env (POSTGRES_DB,
# POSTGRES_USER, POSTGRES_PASSWORD), so no globals have to be carried over: pg_dump of that one
# database is complete, and the role and password stay exactly as .env says (pg_dumpall would try
# to create that role a second time and would copy a password hash that .env no longer matches).
# The state is in the marker file: postgres=19 means "on the new volume, done".

# pg_volume_name VOLUME: the name Docker gives a volume of the compose project.
pg_volume_name() { printf '%s_%s' "${COMPOSE_PROJECT}" "$1"; }

# pg_major_from_version TEXT: the major version in the text of a PG_VERSION file ("16"), or fails.
pg_major_from_version() {
  local v
  v="$(printf '%s' "$1" | tr -d '[:space:]')"
  [[ "${v}" =~ ^[0-9]+$ ]] || return 1
  printf '%s' "${v}"
}

# pg_migration_action MARKED_MAJOR LEGACY_MAJOR: what --update does about the database:
# "none" (already on the new volume, or no old data), "migrate", or "unsupported" (an old volume
# that holds a version this script does not read).
pg_migration_action() {
  local marked=$1 legacy=$2
  if [ "${marked}" = "${PG_TARGET_MAJOR}" ] || [ -z "${legacy}" ]; then printf 'none'; return 0; fi
  if [ "${legacy}" -lt "${PG_TARGET_MAJOR}" ]; then printf 'migrate'; else printf 'unsupported'; fi
}

# Free space the migration needs, in KiB, for a database of DATA_KIB (the size of the old volume,
# which also counts WAL and bloat, so it is a generous bound): the new volume with 512 MiB of
# headroom for the new server, and the dump with 64 MiB.
pg_volume_space_kib() { printf '%s' "$(($1 + 512 * 1024))"; }
pg_dump_space_kib() { printf '%s' "$(($1 + 64 * 1024))"; }

docker_volume_exists() { docker volume inspect "$1" >/dev/null 2>&1; }

# legacy_pg_major: major version of the data in the old volume (from its PG_VERSION file), empty
# when there is no old volume or it holds no cluster.
legacy_pg_major() {
  local volume content
  volume="$(pg_volume_name "${PG_LEGACY_VOLUME}")"
  docker_volume_exists "${volume}" || return 0
  content="$(docker run --rm -v "${volume}:/pgdata:ro" "${PG_HELPER_IMAGE}" cat /pgdata/PG_VERSION 2>/dev/null)" || return 0
  pg_major_from_version "${content}" || true
}

volume_size_kib() { # VOLUME
  docker run --rm -v "$1:/pgdata:ro" "${PG_HELPER_IMAGE}" sh -c 'du -sk /pgdata | cut -f1'
}

free_kib() { df -Pk "$1" | awk 'NR==2 {print $4}'; }

same_filesystem() { [ "$(stat -c %d "$1")" = "$(stat -c %d "$2")" ]; }

# require_space PATH NEED_KIB WHAT: stops while nothing has been changed yet.
require_space() {
  local free
  free="$(free_kib "$1")"
  [ "${free}" -ge "$2" ] || die "Not enough free disk space for ${3}: $(($2 / 1024)) MiB needed, $((free / 1024)) MiB free on the disk of $1. Free some space and run the update again; nothing was changed."
}

# pg_check_disk_space DATA_KIB DUMP_DIR: the new volume lives under Docker's data directory, the dump
# in the backup directory; when they share a disk the needs add up.
pg_check_disk_space() {
  local data=$1 dump_dir=$2 root vol dump
  vol="$(pg_volume_space_kib "${data}")"
  dump="$(pg_dump_space_kib "${data}")"
  root="$(docker info --format '{{.DockerRootDir}}' 2>/dev/null || true)"
  if [ -z "${root}" ] || [ ! -d "${root}" ]; then
    warn "Could not find Docker's data directory; the free disk space is not checked. The migration needs about $(((vol + dump) / 1024)) MiB."
    return 0
  fi
  if same_filesystem "${root}" "${dump_dir}"; then
    require_space "${root}" "$((vol + dump))" "the new database volume and the dump"
  else
    require_space "${root}" "${vol}" "the new database volume"
    require_space "${dump_dir}" "${dump}" "the dump"
  fi
}

# The same facts from the old and the new server: the exact number of rows of every table of the
# application database, plus the number of indexes and of constraints (primary key, foreign key,
# unique, check, exclusion; not the NOT NULL entries that PostgreSQL 18 started to keep in
# pg_constraint). Compared line by line.
readonly PG_FINGERPRINT_SQL="
SELECT 'rows ' || n.nspname || '.' || c.relname || '=' ||
       (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
 WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
UNION ALL SELECT 'indexes=' || count(*) FROM pg_indexes WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
UNION ALL SELECT 'constraints=' || count(*) FROM pg_constraint k JOIN pg_namespace n ON n.oid = k.connamespace WHERE k.contype <> 'n' AND n.nspname NOT IN ('pg_catalog', 'information_schema')"

# psql_old / psql_new ARGS: psql in the temporary old server / in the new compose server, as the
# application role over the container's local socket (no password on any command line).
psql_old() { docker exec "${PG_OLD_CONTAINER}" psql -U studyatrium -d studyatrium -X -At -v ON_ERROR_STOP=1 "$@"; }
psql_new() { dc_with "${PG_NEW_COMPOSE}" exec -T postgres psql -U studyatrium -d studyatrium -X -At -v ON_ERROR_STOP=1 "$@"; }

# pg_fingerprint PSQL_FUNCTION: the sorted fingerprint lines.
pg_fingerprint() { "$1" -c "${PG_FINGERPRINT_SQL}" | LC_ALL=C sort; }

pg_print_rollback() {
  local old_volume new_volume
  old_volume="$(pg_volume_name "${PG_LEGACY_VOLUME}")"
  new_volume="$(pg_volume_name "${PG_VOLUME}")"
  cat >&2 <<EOF

The old database is still in the Docker volume ${old_volume} (PostgreSQL ${PG_OLD_MAJOR}), exactly as it
was when this update began, and ${DIR} still holds the files of the previous release.
To go back to PostgreSQL ${PG_OLD_MAJOR} after a migration that had succeeded:
  1. Unpack the release bundle you updated FROM (it ships PostgreSQL ${PG_OLD_MAJOR}) and run from that
     folder:  sudo ./install.sh --update --dir ${DIR} --version <that release>
  2. So that a later update migrates again, delete the new volume and the marker line:
       sudo docker volume rm ${new_volume}
       sudo sed -i '/^postgres=/d' ${DIR}/${MARKER}
Changes made after the migration succeeded exist only in the new volume.
EOF
}

# pg_restart_old_stack: best effort after a failed migration, with the files of the OLD release
# that are still in ${DIR}. Removes what the migration created (the new volume holds no user data
# at that point) and never touches the old volume.
pg_restart_old_stack() {
  docker rm -f "${PG_OLD_CONTAINER}" >/dev/null 2>&1 || true
  dc rm -sf postgres >/dev/null 2>&1 || true
  if docker_volume_exists "$(pg_volume_name "${PG_VOLUME}")"; then
    docker volume rm "$(pg_volume_name "${PG_VOLUME}")" >/dev/null 2>&1 || true
  fi
  set_var "${DIR}/${MARKER}" postgres ""
  info "Starting the previous release again on the old database ..."
  # No --scale web=1 here: the schema already exists, so the configured replica count is safe
  # (the one-replica first start only guards a fresh install's schema creation).
  dc up -d >/dev/null 2>&1 || warn "The previous release could not be restarted automatically: sudo docker compose --project-directory ${DIR} -f ${DIR}/compose.cluster.yml up -d"
}

# pg_migrate_fail MESSAGE: undoes what the migration started and stops with an error.
pg_migrate_fail() {
  trap - INT TERM
  warn "$1"
  pg_restart_old_stack
  warn "The migration was stopped; the old database volume was not changed."
  pg_print_rollback
  exit 1
}

# pg_wait_ready COMMAND...: waits until the server answers pg_isready.
pg_wait_ready() {
  local i
  for ((i = 0; i < WAIT_SECONDS / 2; i++)); do
    "$@" pg_isready -U studyatrium -d studyatrium >/dev/null 2>&1 && return 0
    sleep 2
  done
  return 1
}

# pg_start_old MAJOR: the old server on the old volume, in a throwaway container without network,
# with the hardening of the compose service (user 70, read-only, no capabilities).
pg_start_old() {
  docker rm -f "${PG_OLD_CONTAINER}" >/dev/null 2>&1 || true
  docker run -d --name "${PG_OLD_CONTAINER}" --network none --user 70:70 --read-only \
    --tmpfs /tmp --tmpfs /var/run/postgresql --cap-drop ALL --security-opt no-new-privileges:true \
    -v "$(pg_volume_name "${PG_LEGACY_VOLUME}"):/var/lib/postgresql/data" \
    "postgres:$1-alpine" postgres -c max_connections=200 >/dev/null || return 1
  pg_wait_ready docker exec "${PG_OLD_CONTAINER}"
}

# pg_dump_old DUMP_FILE: custom-format dump, readable by root only, moved into place when complete.
pg_dump_old() {
  local dump=$1
  (
    umask 077
    docker exec "${PG_OLD_CONTAINER}" pg_dump -U studyatrium -d studyatrium --format=custom > "${dump}.partial"
  ) || { rm -f "${dump}.partial"; return 1; }
  mv -f "${dump}.partial" "${dump}"
}

# pg_prepare_new_volume: the new volume must not exist. One that does is only deleted when the
# marker says an earlier migration of this script was interrupted; otherwise both volumes hold a
# database and the script will not choose between them.
pg_prepare_new_volume() {
  local volume
  volume="$(pg_volume_name "${PG_VOLUME}")"
  docker_volume_exists "${volume}" || return 0
  if [ "$(get_var "${DIR}/${MARKER}" postgres)" = "migrating" ]; then
    info "Removing the unfinished volume of an interrupted migration."
    dc rm -sf postgres >/dev/null 2>&1 || true
    docker volume rm "${volume}" >/dev/null
  else
    die "The volume ${volume} exists although ${DIR}/${MARKER} does not say this installation was migrated, and the old volume holds data too. Both volumes hold a database; this script will not choose between them. Look at both, remove the one you do not want (sudo docker volume rm ...), and run the update again. Nothing was changed."
  fi
}

# migrate_postgres LEGACY_MAJOR: the whole move. Nothing is changed before "Stopping StudyAtrium".
migrate_postgres() {
  local old_major=$1 old_volume new_volume dump_dir dump size_kib before after
  PG_OLD_MAJOR="${old_major}"
  PG_NEW_COMPOSE="${SCRIPT_DIR}/compose.cluster.yml"
  old_volume="$(pg_volume_name "${PG_LEGACY_VOLUME}")"
  new_volume="$(pg_volume_name "${PG_VOLUME}")"
  dump_dir="$(get_var "${DIR}/.env" STUDYATRIUM_BACKUP_DIR)"
  dump_dir="${dump_dir:-${DIR}/backups}"
  dump="${dump_dir}/${PG_DUMP_NAME}"

  step "Database: PostgreSQL ${old_major} -> ${PG_TARGET_MAJOR}"
  info "This release runs PostgreSQL ${PG_TARGET_MAJOR}, which cannot read the data directory of PostgreSQL ${old_major}."
  info "The update therefore copies the database over:"
  info "  1. StudyAtrium is stopped (it is unavailable until the update is finished),"
  info "  2. the database is dumped from a temporary PostgreSQL ${old_major} that runs on the old volume ${old_volume},"
  info "  3. the dump is restored into PostgreSQL ${PG_TARGET_MAJOR} on a new volume ${new_volume}, and the row counts of every table are compared,"
  info "  4. the new release is started."
  info "The old volume and the dump (${dump}) are kept. If anything fails,"
  info "the previous release is started again on the old data. Removing the old volume later is up to you."
  info "Copy the newest nightly dump in ${dump_dir} off this machine first if you have not."
  confirm "Migrate the database now?" y || die "Cancelled. Nothing was changed; the installation keeps running as it was."

  mkdir -p "${dump_dir}"
  size_kib="$(volume_size_kib "${old_volume}")"
  pg_check_disk_space "${size_kib}" "${dump_dir}"
  pg_prepare_new_volume

  trap 'pg_migrate_fail "Interrupted."' INT TERM
  set_var "${DIR}/${MARKER}" postgres migrating

  step "Stopping StudyAtrium"
  dc stop || pg_migrate_fail "Could not stop the stack."

  step "Reading the old database (temporary PostgreSQL ${old_major})"
  pg_start_old "${old_major}" || pg_migrate_fail "The temporary PostgreSQL ${old_major} did not start on ${old_volume}. Its log: docker logs ${PG_OLD_CONTAINER}"
  before="$(pg_fingerprint psql_old)" || pg_migrate_fail "Could not read the old database."
  [ -n "${before}" ] || pg_migrate_fail "The old database holds no tables; refusing to migrate nothing."
  info "$(printf '%s\n' "${before}" | grep -c '^rows ') tables."
  pg_dump_old "${dump}" || pg_migrate_fail "pg_dump failed."
  ok "Dump written to ${dump} (mode 0600)."
  docker rm -f "${PG_OLD_CONTAINER}" >/dev/null 2>&1 || true

  step "Creating the new database (PostgreSQL ${PG_TARGET_MAJOR})"
  dc_with "${PG_NEW_COMPOSE}" pull --quiet postgres || pg_migrate_fail "Could not pull the PostgreSQL ${PG_TARGET_MAJOR} image."
  dc_with "${PG_NEW_COMPOSE}" up -d --wait --wait-timeout "${WAIT_SECONDS}" postgres || pg_migrate_fail "The new PostgreSQL ${PG_TARGET_MAJOR} did not become healthy."
  dc_with "${PG_NEW_COMPOSE}" exec -T postgres pg_restore -U studyatrium -d studyatrium --clean --if-exists --no-owner --exit-on-error < "${dump}" \
    || pg_migrate_fail "pg_restore failed."
  psql_new -c 'ANALYZE' >/dev/null || warn "ANALYZE failed; PostgreSQL will gather statistics on its own."

  step "Checking the copy"
  after="$(pg_fingerprint psql_new)" || pg_migrate_fail "Could not read the new database."
  [ "${before}" = "${after}" ] || pg_migrate_fail "The new database differs from the old one: $(diff -u <(printf '%s\n' "${before}") <(printf '%s\n' "${after}") | grep '^[-+][^-+]' | head -n 5 | tr '\n' ';')"
  ok "Every table has the same number of rows; indexes and constraints match."

  trap - INT TERM
  set_var "${DIR}/${MARKER}" postgres "${PG_TARGET_MAJOR}"
  ok "Database moved to PostgreSQL ${PG_TARGET_MAJOR}."
  info "The old volume ${old_volume} is kept. Once you are sure all is well, free its disk space with:"
  info "  sudo docker volume rm ${old_volume}"
}

# migrate_postgres_if_needed: cluster variant only. Runs BEFORE the new compose file is installed
# and the version is changed, so that a stopped migration leaves the previous release as it was.
migrate_postgres_if_needed() {
  [ "${VARIANT}" = "cluster" ] || return 0
  local marked legacy
  marked="$(get_var "${DIR}/${MARKER}" postgres)"
  legacy="$(legacy_pg_major)"
  case "$(pg_migration_action "${marked}" "${legacy}")" in
    migrate) migrate_postgres "${legacy}" ;;
    unsupported) die "The old database volume holds PostgreSQL ${legacy} data, which this script cannot migrate. Nothing was changed." ;;
    *) [ "${marked}" = "${PG_TARGET_MAJOR}" ] || set_var "${DIR}/${MARKER}" postgres "${PG_TARGET_MAJOR}" ;;
  esac
}

# ---------------------------------------------------------------------------------------------
# Update and uninstall

do_update() {
  DIR="${OPT_DIR:-${DEFAULT_DIR}}"
  load_install
  check_files "${VARIANT}"
  resolve_version
  local old
  old="$(get_var "${DIR}/.env" STUDYATRIUM_VERSION)"
  step "Updating ${old:-unknown} -> ${VERSION} (${VERSION_SOURCE})"
  if [ "${old}" = "${VERSION}" ]; then info "The installation already runs ${VERSION}; the images are refreshed anyway."; fi
  info "The server migrates the database when it starts; going back to an older release means"
  info "restoring a backup from before the update (deploy/README.md, \"Updates\")."
  confirm "Continue?" y || die "Cancelled."
  migrate_postgres_if_needed
  copy_files "${VARIANT}" "${DIR}"
  set_var "${DIR}/.env" STUDYATRIUM_VERSION "${VERSION}"
  start_stack
  wait_healthy || die "The stack started but is not answering. See the logs above."
  ok "Updated to ${VERSION}."
}

do_uninstall() {
  DIR="${OPT_DIR:-${DEFAULT_DIR}}"
  load_install
  if [ "${PURGE}" -eq 1 ]; then
    warn "--purge deletes the database and every other volume of this installation. This cannot be undone."
    if interactive; then
      local reply
      read -r -p "Type DELETE to confirm: " reply || die "No input."
      [ "${reply}" = "DELETE" ] || die "Cancelled, nothing was removed."
    fi
    step "Removing the containers and the data volumes"
    dc down --volumes --remove-orphans
    # `down --volumes` only removes volumes a container of the current file uses: the PostgreSQL 16
    # volume that --update keeps after the migration is not one of them.
    if [ "${VARIANT}" = "cluster" ] && docker_volume_exists "$(pg_volume_name "${PG_LEGACY_VOLUME}")"; then
      docker volume rm "$(pg_volume_name "${PG_LEGACY_VOLUME}")" >/dev/null
    fi
    info "Configuration (${DIR}/.env) and backup dumps were left on disk; delete ${DIR} yourself if you do not need them."
  else
    step "Stopping and removing the containers (the data volumes are kept)"
    dc down --remove-orphans
    info "Start again with this script, or: docker compose -f ${DIR}/compose.${VARIANT}.yml up -d"
  fi
}

# ---------------------------------------------------------------------------------------------

main() {
  ORIGINAL_ARGS=("$@")
  parse_args "$@"
  require_root "$@"
  check_platform
  check_docker
  case "${MODE}" in
    install) do_install ;;
    update) do_update ;;
    uninstall) do_uninstall ;;
  esac
}

# Run only when executed, so deploy/tests can source this file.
if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
  main "$@"
fi
