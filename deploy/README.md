# Self-hosting StudyAtrium with Docker Compose

Two ready-made setups for one Linux host with Docker (Compose v2). Both run the public image
`ghcr.io/lukislp/studylife-server` (amd64 and arm64, so a Raspberry Pi works) and are configured
only through one file, `deploy/.env`.

| | `compose.single.yml` | `compose.cluster.yml` |
|---|---|---|
| Containers | 1 | PostgreSQL, Redis, 2 web replicas (configurable), 1 worker, load balancer, backup |
| Database | SQLite in a named volume | PostgreSQL 16 in a named volume |
| Cache | in memory | Redis with a password |
| Background tasks (reminders, reports) | in the same process | in the one worker |
| Backup | the server's weekly backup, see below | nightly `pg_dump` into a host directory |
| Choose it for | one person, a family, a Raspberry Pi | a real database, more than one web process |

Start with the single container unless you know you need the other one. The cluster file is the
production-grade sibling of `docker-compose.scale.yml`, which stays a disposable learning stack.
A Kubernetes setup is in [`k8s/`](../k8s) and [docs/SCALING.md](../docs/SCALING.md).

An install script that creates `deploy/.env` for you will follow; the steps below are what it
will run.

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
speech models once someone uses text-to-speech or dictation). On a small board use
`STUDYATRIUM_WEB_REPLICAS=1`, or the single variant.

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
`deploy/.env.example` and boots them: the single container, and the cluster with two web replicas
behind the load balancer, which must answer `/healthz/ready` and leave a readable backup dump.
