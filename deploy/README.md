# Self-hosting StudyAtrium with Docker Compose

Two ready-made setups for one Linux host with Docker (Compose v2). Both run the public image
`ghcr.io/lukislp/studylife-server` (amd64 and arm64, so a Raspberry Pi works) and are configured
only through one file, `deploy/.env`.

| | `compose.single.yml` | `compose.cluster.yml` |
|---|---|---|
| Containers | 1 | PostgreSQL, Redis, 2 web replicas (configurable), 1 worker, load balancer, backup |
| Database | SQLite in a named volume | PostgreSQL 19 in a named volume |
| Cache | in memory | Redis with a password |
| Background tasks (reminders, reports) | in the same process | in the one worker |
| Backup | the server's weekly backup, see below | nightly `pg_dump` into a host directory |
| Choose it for | one person, a family, a Raspberry Pi | a real database, more than one web process |

Start with the single container unless you know you need the other one. The cluster file is the
production-grade sibling of `docker-compose.scale.yml`, which stays a disposable learning stack.
A Kubernetes setup is in [`k8s/`](../k8s) and [docs/SCALING.md](../docs/SCALING.md).

The [install script](#install-script) does the steps below for you (and checks Docker first).

## Install script

`deploy/install.sh` installs either variant on a Debian, Ubuntu, Raspberry Pi OS, Rocky Linux, AlmaLinux, RHEL
or CentOS Stream host (amd64 or arm64; other distributions work when Docker is already installed). It checks the system, Docker
Engine and Compose v2, asks the few questions it needs, writes `.env` with freshly generated
passwords, starts the stack, waits for a real `200` from `/healthz/ready`, and prints the address
and the one-time setup code.

It only installs what lies next to it: `compose.single.yml`, `compose.cluster.yml`, `Caddyfile`,
`Caddyfile.lb` and `.env.example`. Use the signed bundle of a release (below) or a git checkout
(they are all in `deploy/`); nothing is fetched from a branch at run time.

### Signed release bundle

Every release carries `studyatrium-deploy.tar.gz`: `install.sh` and the five files, stamped with
that release, so the script installs exactly the release it came with. Next to it are
`studyatrium-deploy.tar.gz.sigstore.json` (Sigstore signature) and
`studyatrium-deploy.tar.gz.intoto.jsonl` (build provenance). Check it before you run anything from
it. This needs [cosign](https://docs.sigstore.dev/cosign/system_config/installation/) v2 or later,
which Debian 13, Ubuntu 24.04 and newer package: `sudo apt install cosign` (older systems: see the
cosign installation page, or use `gh attestation verify` below). Set `VERSION` to the release you
want, without the `v`:

```bash
VERSION=X.Y.Z   # a release that carries the bundle, see the releases page
BASE="https://github.com/lukislp/studyatrium/releases/download/v${VERSION}"
curl -fsSLO "${BASE}/studyatrium-deploy.tar.gz"
curl -fsSLO "${BASE}/studyatrium-deploy.tar.gz.sigstore.json"

cosign verify-blob studyatrium-deploy.tar.gz \
  --bundle studyatrium-deploy.tar.gz.sigstore.json \
  --certificate-identity-regexp '^https://github\.com/lukislp/studyatrium/\.github/workflows/ci-cd\.yml@refs/heads/main$' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
# or, with the GitHub CLI:
gh attestation verify studyatrium-deploy.tar.gz -R lukislp/studyatrium

tar -xzf studyatrium-deploy.tar.gz
cd "studyatrium-deploy-${VERSION}"
sudo ./install.sh
```

To update later, download and verify the newer bundle the same way, unpack it and run
`sudo ./install.sh --update --dir /opt/studyatrium` from the new folder; it moves the installation
to the release of that bundle. More on verifying releases: [SECURITY.md](../SECURITY.md#verifying-releases).

From a git checkout instead:

```bash
git clone https://github.com/lukislp/studyatrium.git
cd studyatrium/deploy
sudo ./install.sh                  # interactive
```

Without questions, for scripts:

```bash
sudo ./install.sh --yes --variant single --domain studyatrium.example.com
sudo ./install.sh --yes --variant cluster --replicas 3 --backup-dir /srv/studyatrium-backups \
  --proxy-ip 192.168.1.10 --public-host studyatrium.example.com
```

What it asks, in this order (every question has a flag, `--help` lists all of them; a flag that
answers a question skips it, and `--yes` takes the default everywhere):

1. **Docker**, only when it is missing: the script offers to install Docker Engine and the Compose
   plugin from Docker's official package repository (apt on Debian, Ubuntu and Raspberry Pi OS, dnf on
   Rocky Linux, AlmaLinux, RHEL and CentOS Stream; default answer: yes). On RHEL-family systems the
   package `podman-docker` conflicts with Docker: remove it first (`sudo dnf remove podman-docker`),
   the script never removes packages. If the installation brings a kernel update, the script asks
   you to reboot and run it again. SELinux and firewalld are left as they are; with a domain and
   an active firewalld the script prints the command that opens ports 80 and 443. With `--yes` it never
   installs software on its own: it stops and says how to install Docker, unless you pass
   `--install-docker`.
2. **Variant** (`--variant`): `1` single, one container with SQLite, for one person, a family or a
   small group (default); `2` cluster, PostgreSQL, Redis, several replicas and nightly backups, for
   many users. The words `single` and `cluster` work as well.
3. **Install directory** (`--dir`): `/opt/studyatrium` by default. The script copies the compose
   files there and writes `.env` (mode `0600`) and a small `.studyatrium-install` marker.
4. **How will people reach StudyAtrium?**
   1. *Own domain with automatic HTTPS (recommended)* (`--domain`): asks for the domain and turns on
      Caddy with a Let's Encrypt certificate. Ports 80 and 443 must be free and reachable. Before
      starting, the script warns (it does not stop) when they are taken, when the domain does not
      resolve, or when it resolves to an address that is not this host's. It only uses the system
      resolver and the host's own addresses, never an external "what is my IP" service; behind a
      router it cannot know the public address and tells you to check the port forwarding.
   2. *Behind a reverse proxy I already run* (nginx, Traefik, Nginx Proxy Manager, ...): asks whether
      the proxy runs on this machine. If yes, the app listens on `127.0.0.1` and only the port is
      asked (`--port`). If not, it listens on `0.0.0.0` (use a firewall; the script warns) and asks
      for the proxy's IP address **or** network in one question; an IP goes into
      `ForwardedHeaders__KnownProxies__0` (`--proxy-ip`), a CIDR network into
      `ForwardedHeaders__KnownNetworks__2` (`--proxy-network`). Last, it asks for the public name
      people sign in on, for example `studyatrium.example.com`, the address in the browser
      (`--public-host`): it pins the passkey domain.
   3. *Only try it on this machine for now*: listens on `127.0.0.1` (`--bind`, `--port` change it),
      no HTTPS. Sign-in from other devices needs HTTPS; the last lines of the run say how to switch
      later (see [HTTPS: Caddy or your own proxy](#https-caddy-or-your-own-proxy)).
5. **Cluster only:** number of web replicas, backup directory, UTC hour and retention of the
   nightly dump.

Any of the flags `--domain`, `--proxy-ip`, `--proxy-network` or `--public-host` answers question 4
(the first one wins: a domain means Caddy); without flags and with `--yes` the app is published on
`127.0.0.1:8080`, exactly as before.

The images are pulled quietly (one "Pulling images" step, no progress bars), so unattended runs and
logs stay short. At the end the script prints the setup code and the exact `docker compose ... logs`
command that shows it again: the server prints it at every start until the first account exists.

Passwords are generated on the host from `/dev/urandom` and are never printed. The release is the
one the script belongs to (`STUDYATRIUM_RELEASE_VERSION` at the top of the script, stamped by a
release); a checkout without it looks up the latest release through the GitHub API, or you pass
`--version X.Y.Z`. The cluster is started with one web replica first and scaled afterwards, as in
the quick start. Docker itself is only installed from Docker's official package repository, after a
question (or with `--install-docker`), never through a downloaded shell script.

Running it again on an existing installation never touches `.env`: it only makes sure the stack is
running. Update and removal:

```bash
sudo ./install.sh --update --dir /opt/studyatrium --version 5.10.1   # newer compose files + pinned version, then pull and restart
sudo ./install.sh --uninstall --dir /opt/studyatrium                # stops the containers, keeps the data
sudo ./install.sh --uninstall --purge --dir /opt/studyatrium        # also deletes the volumes; asks you to type DELETE
```

Run `--update` from the checkout or the release files of the version you move to: download and
verify the newer [signed bundle](#signed-release-bundle), unpack it and start `sudo ./install.sh
--update --dir /opt/studyatrium` from the new folder. Take a backup first, see [Updates](#updates).
A cluster made with an older release still runs PostgreSQL 16; `--update` moves its data to
PostgreSQL 19 on the way, see [Upgrading from PostgreSQL 16](#upgrading-from-postgresql-16).

### Tested systems

Tested on 2026-12-22 with the script as merged in #813 (commits `c8b1293` and `2e097c2`, same script),
each on a fresh official cloud image in a throwaway VM: `--install-docker`, then the single variant, `--uninstall --purge`, then the
cluster variant (all seven containers healthy, `/healthz/ready` answering `200`).

| System | Docker from | Single | Cluster | Notes |
|---|---|---|---|---|
| Debian 13 (trixie) | apt | ✓ | ✓ | |
| Debian 12 (bookworm) | apt | ✓ | ✓ | |
| Ubuntu 26.04 LTS | apt | ✓ | ✓ | |
| Ubuntu 24.04 LTS | apt | ✓ | ✓ | |
| Ubuntu 22.04 LTS | apt | ✓ | ✓ | |
| Rocky Linux 10.3 | dnf | ✓ | ✓ | Docker brought a newer kernel: the script asked for a reboot, the same command then went through |
| Rocky Linux 9.9 | dnf | ✓ | ✓ | |
| Rocky Linux 8.10 | dnf | ✓ | ✓ | |
| AlmaLinux 10.3 | dnf | ✓ | ✓ | |
| AlmaLinux 9.9 | dnf | ✓ | ✓ | |
| AlmaLinux 8.10 | dnf | ✓ | ✓ | |
| CentOS Stream 10 | dnf | ✓ | ✓ | |
| Debian 13 arm64 (emulated) | apt | ✓ | ✓ | The base of Raspberry Pi OS 64-bit; all images ran as arm64 |
| Fedora 45 | – | – | – | Not supported: the script stops with a clear message and installs nothing |

On every RHEL-family system SELinux stayed enforcing with no denials. CI also runs the full install test on every
pull request on an x64 and an arm64 runner (Ubuntu). Not tested: RHEL itself (needs a subscription;
Rocky Linux and AlmaLinux are built from the same sources) and the Raspberry Pi OS image on real Pi
hardware (it reports itself as Debian, so the script takes the tested Debian arm64 path). Any system can need the reboot step after a
kernel update, not only Rocky Linux 10.

## Quick start

```bash
git clone https://github.com/lukislp/studyatrium.git
cd studyatrium
cp deploy/.env.example deploy/.env        # edit it, see the comments inside
docker compose -f deploy/compose.single.yml up -d
```

Cluster instead (set both passwords in `deploy/.env` first, for example `openssl rand -hex 24`):

```bash
# First start with one web replica: replicas that create the database schema at the same moment
# can collide once (the loser restarts by itself).
docker compose -f deploy/compose.cluster.yml up -d --scale web=1
docker compose -f deploy/compose.cluster.yml up -d      # now the configured number of replicas
```

The app listens on `127.0.0.1:8080` (`STUDYATRIUM_BIND_ADDRESS`, `STUDYATRIUM_PORT`). It needs HTTPS
in front of it, see the next section.

**Setup code.** On the very first start the server prints a one-time code that the first passkey
registration asks for (it is cleared once the installation is claimed; treat it as a secret until then):

```bash
docker compose -f deploy/compose.single.yml logs studyatrium | grep -i -A2 "setup code"
docker compose -f deploy/compose.cluster.yml logs web | grep -i -A2 "setup code"
```

## HTTPS: Caddy or your own proxy

Passkeys and the HTTPS redirect of the server need a browser-facing HTTPS address. Choose one:

**Caddy (automatic Let's Encrypt).** Set `STUDYATRIUM_DOMAIN` in `deploy/.env`, point its DNS record
at this host, make ports 80 and 443 reachable, and add the profile:

```bash
docker compose -f deploy/compose.single.yml --profile caddy up -d
```

Caddy takes the certificate and renews it. In the cluster variant it sits in front of the load
balancer (`deploy/Caddyfile` for both variants). The load balancer therefore stays the single
balancing point whether Caddy is on or not; Caddy only adds TLS.

**Your own reverse proxy** (Nginx Proxy Manager, Traefik, nginx, Caddy elsewhere): without the
profile the app (single) or the load balancer (cluster) is published on
`STUDYATRIUM_BIND_ADDRESS:STUDYATRIUM_PORT` as plain HTTP. Point the proxy there and let it send
`Host` unchanged, `X-Forwarded-For` and `X-Forwarded-Proto`.

- Proxy on the same host: nothing else to configure (it reaches the port through the Docker
  bridge, which the compose files trust).
- Proxy on another machine: set `STUDYATRIUM_BIND_ADDRESS` to an address that machine reaches, restrict the
  port with a firewall, and set `ForwardedHeaders__KnownProxies__0` (its IP) or
  `ForwardedHeaders__KnownNetworks__2` (its network) in `deploy/.env`. Otherwise the server
  ignores `X-Forwarded-Proto`, treats every request as plain HTTP and redirects forever.
  See README, "Behind a reverse proxy".

Also pin the passkey domain (`Fido2__ServerDomain`, `Fido2__Origins__0` in `deploy/.env`) to the address
people sign in on; passkeys only work under it.

## How the cluster file is put together

- **Entry point:** the `lb` service (Caddy, plain HTTP) balances the web replicas, re-reads their
  addresses every 5 seconds, and drops a replica from rotation while `/healthz/ready` fails. It
  believes `X-Forwarded-*` only from the compose network, loopback and the proxy named in
  `deploy/.env`.
- **Replicas:** `STUDYATRIUM_WEB_REPLICAS` (default 2), or `docker compose ... up -d --scale web=N`.
  Never more than one worker: it sends the reminders and nothing coordinates two.
- **Redis** has `requirepass` and append-only persistence. There is no TLS between the app and Redis:
  both live on an internal Docker network of this one host that has no route out and no published
  port. Across hosts use the Kubernetes setup, which does Redis TLS.
- **Data Protection certificate:** with Redis the server encrypts its Data Protection key ring with a
  certificate and refuses to start without one. The one-shot `dp-cert` service creates a
  self-signed one in the `dataprotection` volume on the first start (it runs on the official `alpine` image and installs `openssl` with `apk` once, so the first start needs internet access; later starts find the certificate and exit). The certificate never leaves the host.
- **Hardening:** read-only root filesystems with small tmpfs scratch directories, all capabilities
  dropped (only what an image's binary needs added back), `no-new-privileges`, restart
  `unless-stopped`, log rotation, memory ceilings. PostgreSQL and Redis sit on a network with no
  route to the internet.
- **Health checks** call `/healthz/ready` (a real `SELECT 1`) and `/healthz/live` with
  `X-Forwarded-Proto: https`, because the server redirects plain HTTP to HTTPS before the endpoint
  runs and a redirect would look healthy.

Sizing: one web replica may use up to `STUDYATRIUM_MEMORY_LIMIT` (1200m by default, mostly for the
speech models once someone uses text-to-speech or dictation; the `medium` dictation model needs more). On a small board use
`STUDYATRIUM_WEB_REPLICAS=1`, or the single variant.

## Voice dictation (Whisper model)

Dictation turns a recording into text on your own server with a [Whisper](https://github.com/ggerganov/whisper.cpp)
model (MIT licence). The model is **not** in the image: the first dictation request downloads it, once,
from Hugging Face (a fixed whisper.cpp revision, checked against a sha256 that is part of the server;
a file that does not match is never used). Until it is there, dictation answers "try again" (HTTP
503, the app shows its dictation error), and a failed download (no internet, Hugging Face down) is
reported the same way and retried by the first request after 30 seconds. Take the first dictation
at a quiet moment, or run one yourself after the install.

Choose the model with `Stt__Model` in `deploy/.env`; the default is `small`:

| `Stt__Model` | Download | Speed on a CPU | Quality |
|---|---|---|---|
| `base` | about 150 MB | fastest | fine for English, poor for other languages |
| `small` (default) | about 490 MB | moderate | usable in the supported European languages |
| `medium` | about 1.5 GB | slow without a GPU, needs the memory (raise `STUDYATRIUM_MEMORY_LIMIT`) | best |

One user measured French dictation on a Xeon 8176 without a GPU: word error rate 80 % with `base`,
35 % with `small`, 8 % with `medium`; `medium` needed 70 to 165 seconds per clip. These numbers come
from one machine and one language, so measure on your own hardware before choosing `medium`. Changing
the value downloads the new model on the next dictation; the old file stays in the volume (delete it
with `docker run --rm -v <volume>:/m alpine rm /m/ggml-<name>.bin`).

Where the file lives: the `studyatrium-models` volume (single) or the `stt-models` volume (cluster),
mounted at `/app/stt-models` and kept across updates, so the download happens once per installation.
In the cluster all web replicas share the volume; the first one that needs the model downloads it and
the others wait for the finished file. The containers' root filesystem stays read-only. Outside
Docker the server uses `Stt__ModelDirectory` (default `stt-models` next to the server), and
`Stt__ModelPath` points at a ggml file of your own, which is then used as it is and never downloaded.
Without internet access, copy `ggml-small.bin` (or the model you chose) into the volume yourself;
it is used when its size matches. A server that must not reach Hugging Face needs this.

## Updates

The image tag is pinned in `STUDYATRIUM_VERSION`. To update: read the
[release notes](https://github.com/lukislp/studyatrium/releases), change the version in
`deploy/.env`, then

```bash
docker compose -f deploy/compose.single.yml pull
docker compose -f deploy/compose.single.yml up -d
```

(the same with `compose.cluster.yml`; add `--profile caddy` if you use it). The server migrates the
database when it starts, so take a backup first. Going back to an older version after a migration
means restoring the backup from before it.

## Upgrading from PostgreSQL 16

Releases before PostgreSQL 19 shipped the cluster on PostgreSQL 16. PostgreSQL cannot read the data
directory of another major version, and the 19 image keeps its data in a different place, so the
cluster now uses a new volume (`studyatrium_postgres19-data`) and **`sudo ./install.sh --update`
moves an existing installation over automatically**. It looks at the old volume
(`studyatrium_postgres-data`, version read from its `PG_VERSION` file), asks once (`--yes` answers
it) and then:

1. checks the free disk space (about twice the size of the database: the new volume under Docker's
   data directory and the dump in `STUDYATRIUM_BACKUP_DIR`), before anything is touched;
2. stops the stack (StudyAtrium is unavailable from here until the end);
3. starts a temporary PostgreSQL 16 without network on the old volume and dumps the application
   database with `pg_dump` to `STUDYATRIUM_BACKUP_DIR/pre-postgres19-upgrade.dump` (root only,
   mode 0600; the nightly cleanup never deletes it). `pg_dump` of that one database is enough: the
   image creates the database and its only role from `deploy/.env` on first start, so the password
   stays exactly as configured and there are no other roles to carry over;
4. starts PostgreSQL 19 on the new volume and restores the dump into it;
5. compares the old and the new database: the exact row count of every table, and the number of
   indexes and constraints;
6. installs the new compose file, starts the stack, and waits for `/healthz/ready`.

The old volume is never deleted. If any step before the final start fails, the script removes what
it created, starts the previous release again on the old data, prints why, and exits with an error;
run it again after fixing the cause. A second `--update` finds the installation marked
(`postgres=19` in `<dir>/.studyatrium-install`) and does nothing to the database. New installations
start on 19 directly. The single (SQLite) variant is not affected.

**Roll back** to PostgreSQL 16 (the old volume holds the state of the moment before the update;
whatever was written afterwards is only in the new one): unpack the bundle of the release you
updated from and run `sudo ./install.sh --update --dir /opt/studyatrium --version <that release>`
from it, then `sudo docker volume rm studyatrium_postgres19-data` and delete the `postgres=19` line
from `<dir>/.studyatrium-install`, so that a later update migrates again.

**Free the disk space** of the old data once you are sure all is well:
`sudo docker volume rm studyatrium_postgres-data` (and delete the dump file if you want to). `--uninstall --purge` removes it as well.

If you start the cluster by hand with `docker compose` instead of `install.sh`, a newer
`compose.cluster.yml` finds the new, empty volume and creates an empty database. Run the steps above
yourself first, or use `--update`.

## Backups and restore

**Single:** the server writes a weekly backup (the last four are kept) to `app_data/backups` inside
the `studyatrium_studyatrium-data` volume, and Setup offers a database download. Both live on the same
disk as the data, so copy them elsewhere. A cold copy of the volume (stop the container first):

```bash
docker compose -f deploy/compose.single.yml stop
docker run --rm -v studyatrium_studyatrium-data:/data -v "$PWD":/out alpine \
  tar czf /out/studyatrium-data.tar.gz -C /data .
docker compose -f deploy/compose.single.yml start
```

**Cluster:** the built-in backup covers SQLite only, so the `backup` service writes
`studyatrium-YYYY-MM-DD.dump` (PostgreSQL custom format) to `STUDYATRIUM_BACKUP_DIR` (default
`deploy/backups`): the first one right after the first start, then one a day from
`STUDYATRIUM_BACKUP_HOUR` (UTC), the last `STUDYATRIUM_BACKUP_KEEP_DAYS` days kept. `docker compose ps`
shows the service as unhealthy when the newest dump is older than 26 hours. The dumps are owned by root (mode 0600, hence `sudo` in the restore) and hold all user
data: restrict the directory and copy it off the machine. Restore:

```bash
docker compose -f deploy/compose.cluster.yml stop web worker lb
sudo cat deploy/backups/studyatrium-2026-01-31.dump | \
  docker compose -f deploy/compose.cluster.yml exec -T postgres \
  pg_restore -U studyatrium -d studyatrium --clean --if-exists --no-owner
```

Redis holds only caches, counters and the encrypted key ring, nothing to back up. If you ever
recreate the `dataprotection` volume, remove the `redis-data` volume too; users sign in again.

## CI

`test-compose-selfhost` in `.github/workflows/ci-cd.yml` validates both files with
`deploy/.env.example` and boots them: the single container, and the cluster (PostgreSQL 19) with two
web replicas behind the load balancer, which must answer `/healthz/ready` and leave a readable backup
dump. `test-compose-pg-migration` installs a cluster with the last release that shipped PostgreSQL 16,
fills the database, runs `install.sh --update` and checks that the data is on PostgreSQL 19, that the
old volume is still there, and that a second update leaves it alone.
