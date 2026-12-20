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

Installs StudyAtrium with Docker Compose. Run it as root (or with sudo) on Debian, Ubuntu or
Raspberry Pi OS (amd64 or arm64); other Linux distributions work if Docker is already installed.

Mode (default: install):
  --update              Move an existing installation to another release (--version, or the
                        release this script belongs to) and restart it. Keeps .env and all data.
  --uninstall           Stop and remove the containers. Volumes (the data) are kept.
    --purge             With --uninstall: also delete the data volumes. Asks you to type DELETE
                        (with --yes: the two flags --purge --yes are the confirmation).

Install options (every question has a flag; --yes answers the rest with the default):
  --yes                 Never ask, use flags and defaults. Without it the script asks.
  --variant NAME        single (one container, SQLite; default) or cluster (PostgreSQL, Redis,
                        several web replicas, load balancer, nightly backup)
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
  --install-docker      Install Docker from Docker's apt repository when it is missing
                        (Debian/Ubuntu). Interactive runs ask instead.
  -h, --help            This text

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

install_docker_apt() {
  # Docker's official apt repository, as documented at docs.docker.com/engine/install: the
  # repository key is fetched over HTTPS, packages are verified by apt. Never `curl | sh`.
  local family
  case "${OS_ID}" in
    ubuntu) family="ubuntu" ;;
    debian|raspbian) family="debian" ;;
    *)
      case " ${OS_LIKE} " in
        *" ubuntu "*) family="ubuntu" ;;
        *" debian "*) family="debian" ;;
        *) family="" ;;
      esac ;;
  esac
  if [ -z "${family}" ] || [ -z "${OS_CODENAME}" ] || ! command -v apt-get >/dev/null 2>&1; then
    die "Automatic Docker installation supports Debian and Ubuntu only. Install Docker Engine and the Compose plugin as described at https://docs.docker.com/engine/install/ and run this script again."
  fi
  step "Installing Docker Engine from Docker's apt repository"
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq ca-certificates curl
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL "https://download.docker.com/linux/${family}/gpg" -o /etc/apt/keyrings/docker.asc
  chmod a+r /etc/apt/keyrings/docker.asc
  cat > /etc/apt/sources.list.d/docker.sources <<EOF
Types: deb
URIs: https://download.docker.com/linux/${family}
Suites: ${OS_CODENAME}
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
  apt-get update -qq
  apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
  systemctl enable --now docker >/dev/null 2>&1 || true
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
  if [ "${INSTALL_DOCKER}" -eq 1 ] || { interactive && confirm "Install Docker Engine and the Compose plugin from Docker's official apt repository (Debian/Ubuntu)?" n; }; then
    install_docker_apt
    docker_ready || die "Docker is still not usable after the installation."
    return 0
  fi
  die "Docker Engine with Compose v2 is required. Install it as described at https://docs.docker.com/engine/install/ (or run this script with --install-docker on Debian/Ubuntu)."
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

dc() { # arguments after the compose files
  docker compose --project-directory "${DIR}" --env-file "${DIR}/.env" -f "${DIR}/compose.${VARIANT}.yml" ${PROFILE_ARGS[@]+"${PROFILE_ARGS[@]}"} "$@"
}

load_install() { # reads the marker of an existing installation
  [ -f "${DIR}/${MARKER}" ] && [ -f "${DIR}/.env" ] || die "No StudyAtrium installation found in ${DIR}."
  VARIANT="$(get_var "${DIR}/${MARKER}" variant)"
  [ "${VARIANT}" = "single" ] || [ "${VARIANT}" = "cluster" ] || die "${DIR}/${MARKER} does not name a variant."
  PROFILE_ARGS=()
  if [ "$(get_var "${DIR}/${MARKER}" caddy)" = "1" ]; then PROFILE_ARGS=(--profile caddy); fi
  PORT="$(get_var "${DIR}/.env" STUDYATRIUM_PORT)"; PORT="${PORT:-8080}"
  BIND="$(get_var "${DIR}/.env" STUDYATRIUM_BIND_ADDRESS)"; BIND="${BIND:-127.0.0.1}"
  DOMAIN=""
  if [ "$(get_var "${DIR}/${MARKER}" caddy)" = "1" ]; then DOMAIN="$(get_var "${DIR}/.env" STUDYATRIUM_DOMAIN)"; fi
}

start_stack() {
  step "Starting StudyAtrium (the first start pulls the images)"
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
  warn "No HTTP 200 from /healthz/ready (last answer: ${code:-none}). Logs: docker compose -f ${DIR}/compose.${VARIANT}.yml logs"
  return 1
}

print_setup_code() {
  local service="studyatrium" logs="" code="" i
  [ "${VARIANT}" = "cluster" ] && service="web"
  for ((i = 0; i < 10; i++)); do
    logs="$(dc logs --no-color "${service}" 2>/dev/null || true)"
    code="$(printf '%s\n' "${logs}" | grep -i -m1 -A2 'setup code' | grep -Eo '[A-Z0-9]{4}-[A-Z0-9]{4}' | head -n 1 || true)"
    [ -n "${code}" ] && break
    sleep 2
  done
  if [ -n "${code}" ]; then
    info "One-time setup code (the first passkey registration asks for it, keep it secret): ${C_BOLD}${code}${C_OFF}"
  else
    info "No setup code in the logs: the installation was probably claimed already."
    info "Look again with: docker compose -f ${DIR}/compose.${VARIANT}.yml logs ${service} | grep -i -A2 \"setup code\""
  fi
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

print_next_steps() {
  local url
  url="$(public_url)"
  step "Done"
  info "StudyAtrium is running."
  info "Address:  ${url}"
  if [ -z "${DOMAIN}" ]; then
    info "          That is plain HTTP for your own reverse proxy: passkeys and the server need HTTPS in"
    info "          front of it (see ${SCRIPT_DIR}/README.md, \"HTTPS: Caddy or your own proxy\")."
  fi
  print_setup_code
  cat <<EOF

Next steps
  - Open the address, then register the first passkey with the setup code. That makes you the owner.
  - Configuration: ${DIR}/.env (mode 0600, contains the generated passwords).
  - Backups: $( [ "${VARIANT}" = "cluster" ] && printf 'nightly PostgreSQL dumps in %s; copy them off this machine.' "$(get_var "${DIR}/.env" STUDYATRIUM_BACKUP_DIR)" || printf 'the server writes a weekly backup into its data volume; copy it off this machine (deploy/README.md, "Backups and restore").' )
  - Update:    sudo ${SCRIPT_DIR}/install.sh --update --dir ${DIR}   (with the newer release's files)
  - Uninstall: sudo ${SCRIPT_DIR}/install.sh --uninstall --dir ${DIR}  (add --purge to delete the data)
EOF
}

# ---------------------------------------------------------------------------------------------
# Install

gather_config() {
  ask OPT_VARIANT "Variant: single (one container, SQLite) or cluster (PostgreSQL, Redis, replicas)" "single"
  case "${OPT_VARIANT}" in single|cluster) VARIANT="${OPT_VARIANT}" ;; *) die "Variant must be single or cluster, not ${OPT_VARIANT}." ;; esac
  ask OPT_DIR "Install directory" "${DEFAULT_DIR}"
  DIR="${OPT_DIR}"
  case "${DIR}" in /*) ;; *) die "The install directory must be an absolute path." ;; esac

  OPT_TZ="${OPT_TZ:-$(detect_timezone)}"
  ask OPT_TZ "Time zone" "${OPT_TZ}"

  ask OPT_DOMAIN "Public domain for automatic HTTPS with Caddy (empty: use your own reverse proxy)" ""
  DOMAIN="${OPT_DOMAIN}"
  PROXY_IP="" PROXY_NET="" PUBLIC_HOST="${OPT_PUBLIC_HOST}"
  if [ -n "${DOMAIN}" ]; then
    valid_hostname "${DOMAIN}" || die "Not a valid domain name: ${DOMAIN}"
    CADDY=1
    BIND="${OPT_BIND:-127.0.0.1}"
    PORT="${OPT_PORT:-8080}"
    PUBLIC_HOST="${DOMAIN}"
    local p
    for p in 80 443; do
      if port_in_use "${p}"; then
        warn "Port ${p} is already in use on this host: Caddy needs ports 80 and 443 for Let's Encrypt."
        interactive && ! confirm "Continue anyway?" n && die "Stopped. Free the port, or install without --domain."
      fi
    done
    info "Let's Encrypt needs ${DOMAIN} to resolve to this host and ports 80 and 443 to be reachable from the internet."
  else
    CADDY=0
    ask OPT_PROXY_IP "IP address of your reverse proxy, if it runs on ANOTHER machine (empty: same host)" ""
    PROXY_IP="${OPT_PROXY_IP}"
    if [ -z "${PROXY_IP}" ]; then
      ask OPT_PROXY_NET "Or its network as CIDR (empty: none)" ""
      PROXY_NET="${OPT_PROXY_NET}"
    else
      PROXY_NET="${OPT_PROXY_NET}"
    fi
    local default_bind="127.0.0.1"
    if [ -n "${PROXY_IP}${PROXY_NET}" ]; then default_bind="0.0.0.0"; fi
    ask OPT_BIND "Address to publish the app on (0.0.0.0 = every interface, only behind a firewall)" "${default_bind}"
    BIND="${OPT_BIND}"
    ask OPT_PORT "Port to publish the app on" "8080"
    PORT="${OPT_PORT}"
    ask OPT_PUBLIC_HOST "Name people sign in on, for the passkey domain (empty: derived from each request)" ""
    PUBLIC_HOST="${OPT_PUBLIC_HOST}"
    if port_in_use "${PORT}"; then
      warn "Port ${PORT} is already in use on this host."
      interactive && ! confirm "Continue anyway?" n && die "Stopped. Choose another --port."
    fi
  fi
  is_uint "${PORT}" && [ "${PORT}" -ge 1 ] && [ "${PORT}" -le 65535 ] || die "Not a port: ${PORT}"
  [ -z "${PUBLIC_HOST}" ] || valid_hostname "${PUBLIC_HOST}" || die "Not a valid host name: ${PUBLIC_HOST}"
  [[ "${BIND}" =~ ^[0-9A-Fa-f.:]+$ ]] || die "Not an IP address: ${BIND}"
  [ -z "${PROXY_IP}" ] || [[ "${PROXY_IP}" =~ ^[0-9A-Fa-f.:]+$ ]] || die "Not an IP address: ${PROXY_IP}"
  [ -z "${PROXY_NET}" ] || [[ "${PROXY_NET}" =~ ^[0-9A-Fa-f.:]+/[0-9]+$ ]] || die "Not a CIDR network: ${PROXY_NET}"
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
  if [ -n "${DOMAIN}" ]; then
    info "HTTPS:        Caddy with Let's Encrypt for ${DOMAIN}"
  else
    info "Published on: ${BIND}:${PORT} (plain HTTP, for your own reverse proxy)"
  fi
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
  } > "${DIR}/${MARKER}"
  info "Configuration written to ${DIR}/.env (mode 0600)."

  start_stack
  wait_healthy || die "The stack started but is not answering. See the logs above."
  print_next_steps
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
  copy_files "${VARIANT}" "${DIR}"
  set_var "${DIR}/.env" STUDYATRIUM_VERSION "${VERSION}"
  dc pull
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
    info "Configuration (${DIR}/.env) and backup dumps were left on disk; delete ${DIR} yourself if you do not need them."
  else
    step "Stopping and removing the containers (the data volumes are kept)"
    dc down --remove-orphans
    info "Start again with this script, or: docker compose -f ${DIR}/compose.${VARIANT}.yml up -d"
  fi
}

# ---------------------------------------------------------------------------------------------

main() {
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

main "$@"
