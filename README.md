# FL.LigArchivar

A web-based archive management tool for the Ligachiv photo/audio/video archive.
Runs as a single Docker container; the archive directory is mounted as a volume.

LigArchivar uses the [Film-Liga archive structure specification](https://github.com/filmliga66/archivstruktur)
as the reference for the archive hierarchy and for folder and file naming rules.

## Features

- Browse the 5-level archive hierarchy (Asset → Year → Club → Event → Files)
- Open **Jahresübersicht** next to a Digitalfoto or Video year for a fresh overview with one row per event. Copy it using **Für Excel kopieren**.
- An unknown event month stays `00` in folder and file names. The year overview
  and its Excel copy show `2022 (Monat unbekannt)`, or
  `2022 (Monat unbekannt, Tag: 15)` when the name specifies a day.
- Validity color-coding — invalid paths are highlighted in red
- Sequential rename: renumber files starting from a given number
- Date-time rename: rename files using their `LastWriteTimeUtc`
- Both rename modes check all targets before writing and ask for confirmation before permanently deleting DNG-only groups
- Convert camera RAW files to checked DNGs from the event view
- The **Protokoll** view shows renames, DNG deletions and RAW conversion results
- Sort files by name or by date before renaming
- Cookie-based authentication (single user, credentials via environment variables)
- Write operations are serialized — concurrent rename attempts return `409 Conflict`

---

## Quick start (Docker Compose)

1. Create a `docker-compose.yml` file:

   ```yaml
   services:
     ligarchivar:
       image: ghcr.io/filmliga66/ligarchivar:latest
       ports:
         - "8080:8080"
       volumes:
         - /path/to/your/archive:/archive:rw
         - rename-audit:/audit:rw
       environment:
         - AUTH_USERNAME=${AUTH_USERNAME:-fl-admin}
         - AUTH_PASSWORD=${AUTH_PASSWORD:?Set AUTH_PASSWORD to a non-empty password}
         - ARCHIVE_ROOT=/archive
         - RAW_DNG_VERSION=${RAW_DNG_VERSION:-1.4}
         # Set these to the UID/GID of the user that owns the archive files
         # on the host so the container process can read and rename them.
         # - PUID=1000
         # - PGID=1000
         # Set to "json" for structured JSON log output (default: plain text).
         # - LOG_FORMAT=json
       restart: unless-stopped

   volumes:
     rename-audit:
   ```

2. Replace `/path/to/your/archive` with the absolute path to your archive
   directory on the host. Set `AUTH_PASSWORD` to a strong value in your shell
   or a protected Compose `.env` file before starting Compose. Optionally set
   `AUTH_USERNAME`; otherwise the login username is `fl-admin`. Keep your
   password out of version control.

3. Start the container:

   ```sh
   docker compose up -d
   ```

4. Open `http://<server>:8080` in a browser and log in.

### Releases and Docker tags

Each merge to `main` gets a [GitHub prerelease](https://github.com/filmliga66/ligarchivar/releases)
such as `v0.1.1-pre`. The patch number counts commits on `main` from the start
of the release series. The login screen and the archive and audit header display
the version baked into the running image. Local builds display `0.1.0-dev` by
default.

Use `ghcr.io/filmliga66/ligarchivar:latest` to follow the newest successfully
published build of `main`. To pin a deployment, use the versioned image tag
shown in its GitHub prerelease. A manually pushed stable Git tag such as
`v0.1.0` builds an image tagged `0.1.0` and `0.1`.

The prerelease workflow checks for missing releases every 15 minutes. This
covers automatic merges that did not start a push workflow, as well as failed
publication attempts. To retry immediately, run **Publish Prereleases** on
`main` from the Actions tab. A retry reuses the version assigned to that commit.

### Upgrading an existing installation

There is no longer a bundled password. If you relied on the previous default
(`changeme`), configure `AUTH_PASSWORD` before upgrading or restarting; choose
a new strong password. The default username has changed from `admin` to
`fl-admin`. Set `AUTH_USERNAME=admin` explicitly if you need to keep the old
username. Existing authentication cookies are not automatically revoked by a
credential change.

When upgrading an existing deployment, add the `rename-audit:/audit:rw`
mount and top-level volume shown above before replacing the container. For
`docker run`, use `--mount type=volume,source=ligarchivar-audit,target=/audit`.
Without a persistent mount, the history is lost when the container is replaced.

---

## Environment variables

| Variable        | Default    | Description                                             |
| --------------- | ---------- | ------------------------------------------------------- |
| `AUTH_USERNAME` | `fl-admin` | Login username                                          |
| `AUTH_PASSWORD` | *required* | Login password                                          |
| `ARCHIVE_ROOT`  | `/archive` | Absolute path inside the container to the archive root  |
| `AUDIT_DIRECTORY` | `/audit` (Docker) | Writable local directory for the SQLite audit log, outside the archive and web root |
| `VIDEO_PROBE_MAX_CONCURRENCY` | `2` | Maximum number of simultaneous `ffprobe` processes across all video overviews per server |
| `VIDEO_PROBE_TIMEOUT_SECONDS` | `30` | Maximum time each file can be probed once a process slot is available |
| `FFPROBE_PATH` | `ffprobe` | Optional path to the `ffprobe` executable |
| `RAW_EXCLUSIVE_ARCHIVE` | `false` | Allow confirmed RAW removal only with the exclusive local-archive setup described below |
| `RAW_DNG_VERSION` | `1.4` | DNG output profile: `1.4` (lossless JPEG) or `1.7` (lossless JPEG XL) |
| `RAW_DNG_CONVERTER_PATH` | `ligarchivar-dng` | Path to the bundled converter, useful for installations outside Docker |
| `RAW_DNG_TIMEOUT_SECONDS` | `90` | Timeout in seconds for each conversion or verification process (1–3600) |
| `PUID`          | (unset)    | UID of the user that owns the archive files on the host |
| `PGID`          | (unset)    | GID of the user that owns the archive files on the host |

Setting `PUID`/`PGID` causes the container process to run as that user via
[gosu](https://github.com/tianon/gosu), following the same pattern as
[LinuxServer.io](https://docs.linuxserver.io/general/understanding-puid-and-pgid/) images.

The API refuses to start if `AUTH_PASSWORD` is missing, empty, or whitespace.
Compose also rejects an unset or empty password before starting the container.

## Rename history

Open **Protokoll** in the header after signing in. All signed-in users can browse
the archive-wide history and open a recorded operation at
`/protokoll/<operation-id>`. An operation is listed once its first entry has been
saved. The log records each changed file (including companions and confirmed
DNG deletions), the account, UTC time, mode and archive-relative paths. Previews
and unchanged files are not recorded.

The database, `rename-audit.sqlite`, is separate from application logs and is
never pruned automatically. Give only the service user write access to its
directory; SQLite needs to create journal files there as well as write the
database. With `PUID`/`PGID`, the entrypoint assigns an empty, root-owned
`/audit` directory with mode `0700` to those IDs. If you change IDs after
the database has been created, update the directory and database ownership
before restarting. For a bind mount, you can provision the host directory
explicitly (for example with
`sudo install -d -m 0700 -o 1000 -g 1000 /path/to/audit`) and use
`/path/to/audit:/audit:rw` in place of the named volume.
Keep the audit directory on a local disk. For backups, use SQLite's `.backup`
command with the appropriate filesystem access, or stop LigArchivar and copy
the audit volume. Retain the volume through container replacements and do not
remove it with `docker compose down -v`. Outside Docker the default location
is `LigArchivar/audit` under the service user's local application data.

If the database is not writable before a rename, LigArchivar changes no files.
If an audit write fails later, file processing continues unless a file operation
itself fails. The response includes the number of renames and deletions that
actually happened, the number of missing audit entries and the operation ID;
the application log records each unsaved change if available. A crash between a
file change and its audit commit can leave an entry missing from both logs.
LigArchivar does not reconstruct missing entries. If no entry was saved for
an operation, looking it up by ID returns no result.

## Camera RAW to DNG

Open an event, choose **RAW zu DNG**, and create a preview. The preview lists
direct RAW files, their DNG names, collisions and whether each RAW can be
removed after verification. A changed event requires a new preview. The job
continues if you close the panel or browser. Reopen the event action to check
progress or cancel between files. Final results and source status are also in
**Protokoll**.

The Docker image contains `ligarchivar-dng`. LibRaw decodes the camera RAW and
the [Adobe DNG SDK](https://helpx.adobe.com/camera-raw/desktop/dng-and-file-formats/digital-negative.html)
writes and reads the DNG. The SDK build is pinned and its license is included in
the image. Outside Docker, put the helper with the pinned SDK on `PATH` or set
`RAW_DNG_CONVERTER_PATH`. See the [converter decision](docs/adr/0001-kamera-raw-konverter.md)
for the build and reference checks.

Set `RAW_DNG_VERSION` on the application container to choose the output profile
for future conversions. With the provided `docker-compose.yml`, set
`RAW_DNG_VERSION=1.7` in the Compose `.env` file and recreate the container.
Omit it or use `1.4` for the default: DNG 1.4.0.0 with lossless JPEG. The
`1.7` profile uses lossless JPEG XL and writes DNG 1.7.1.0 for mosaics
or 1.7.0.0 for linear images. Existing DNGs are not changed. The profile does not
change the verification or removal rules.

Candidate extensions, in any case: `3FR`, `ARI`, `ARW`, `CR2`, `CR3`, `CRM`,
`CRW`, `DCR`, `DCS`, `ERF`, `FFF`, `IIQ`, `KDC`, `MEF`, `MOS`, `MRW`, `NEF`,
`NRW`, `ORF`, `ORI`, `PEF`, `QTK`, `RAF`, `RAW`, `RW2`, `RWL`, `SR2`, `SRF`,
`SRW` and `X3F`. DNGs, companion files and nested directories are ignored.
Candidate status does not imply support. The converter handles single-image,
16-bit integer buffers in a supported Bayer, monochrome or linear RGB layout
when the required sensor and color data are available. LigArchivar decodes the
source again, reads back the written DNG and compares all samples including
sensor margins, dimensions, crop, layout, black and white levels, camera,
orientation and capture time (when present). Failed decoding or differing
values are reported per file; the RAW stays and no DNG is published.

**Canon EOS 350D full CR2** has a reference-checked sensor layout and is eligible
for RAW replacement. The **Canon EOS 40D sRAW** reference also passes the
round-trip check, but its source stays because LibRaw reconstructs and clips the
linear channels when decoding sRAW. Sources from other unapproved variants also
stay. The DNG keeps the RAW's filesystem modification time. It does not embed
the original or preserve all camera metadata (including MakerNotes and XMP).
Existing targets are never overwritten.

### Optional RAW replacement on an exclusive local archive

By default, conversion keeps the original. Set `RAW_EXCLUSIVE_ARCHIVE=true`
only when one LigArchivar instance, running as a dedicated non-root `PUID`/`PGID`,
is the sole writer to the archive and audit database. The storage and service
UID must not be shared with another container, host process, importer, or
network share that can write concurrently. The environment variable asserts
this deployment condition; a bind mount alone cannot enforce it.

LigArchivar also checks that the event is on a local `ext4`, `xfs` or `btrfs`
mount; parent directories are not writable by group or others; and each RAW
is a regular, singly linked, service-owned file with no group/other write
permission. If any check fails, the RAW stays. **Konvertieren und RAW-Originale
entfernen** confirms permanent removal for the eligible files. The app removes a
source only after verification, durable publication and recording the DNG and
removal intent in the audit database. An interrupted or uncertain removal is
reported on restart without retrying it. Leftover private `.ligarchivar-raw-*`
directories after a crash can contain temporary copies; inspect them with the
service stopped and keep the original and the audit history when reconciling.

Generated DNGs carry a marker in the file itself and a record in the local
audit database. The marker survives ordinary file copies without extended
attributes. On Linux, LigArchivar also stores protected names in a private
`.ligarchivar-raw-provenance` directory inside the event, including new names
from LigArchivar's own renames. This protects a known path even if external
software replaces the DNG and drops its marker. Previously protected names
remain reserved because a file at one of those names may be a rewritten copy.

LigArchivar blocks deletion of DNGs whose provenance cannot be checked. Before
releasing an unmarked DNG for deletion or starting a RAW job, LigArchivar checks
that the audit database recognizes the archive's protection records. An empty,
unrelated or older audit volume does not substitute for the matching history.
An archive with no protection records can initialize the store when previewing
deletion of ordinary standalone DNGs, even if it has no camera RAWs.
Back up the audit volume along with the archive, including the hidden provenance
directories, and restore them together.

---

## Building from source

See [Contributing](CONTRIBUTING.md) for local checks and PR review guidance.

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Node.js 24](https://nodejs.org/) + npm
- [FFmpeg](https://ffmpeg.org/download.html) on `PATH`: the backend uses `ffprobe`
  for video overviews, and the API tests also use `ffmpeg` to generate test videos.
  The Docker image includes both executables.

### Backend

```sh
cd src/backend
dotnet build
dotnet test
```

To run the API locally, set `AUTH_PASSWORD` in your environment (or via .NET
user secrets) before starting it. The default username is `fl-admin`. For the
Bruno collection, set the local environment's `password` to the configured API
password and adjust `username` if you use a custom one; do not commit secrets.

### Frontend (dev server with hot reload)

```sh
cd src/frontend
npm install
npm run dev
```

The Vite dev server proxies `/api` and `/health` to `http://localhost:5118`
(the default ASP.NET dev port), so both can run side-by-side without CORS issues.

### Build Docker image

```sh
docker build -t ligarchivar .
```

---

## Project structure

```text
FL.LigArchivar/
├── src/
│   ├── backend/
│   │   ├── FL.LigArchivar.Core/        # Domain logic (.NET 11)
│   │   ├── FL.LigArchivar.Core.Tests/  # xUnit tests
│   │   ├── FL.LigArchivar.Api/         # ASP.NET Core Web API
│   │   └── FL.LigArchivar.Api.Tests/   # Integration tests
│   └── frontend/                       # React + TypeScript (Vite)
├── Dockerfile                          # Multi-stage build
├── docker-compose.yml
└── entrypoint.sh                       # PUID/PGID user-switching
```

---

## Tech stack

| Layer                       | Technology                       | Version       |
| --------------------------- | -------------------------------- | ------------- |
| **Backend language**        | C#                               | 15            |
| **Backend framework**       | ASP.NET Core Web API             | .NET 11       |
| **Frontend library**        | React                            | 19            |
| **Frontend language**       | TypeScript                       | 6             |
| **Frontend build tool**     | Vite                             | 8             |
| **Server state / caching**  | TanStack Query (React Query)     | 5             |
| **Backend testing**         | xUnit + FluentAssertions         | xUnit 2, FA 8 |
| **Integration testing**     | Microsoft.AspNetCore.Mvc.Testing | .NET 11       |
| **File-system abstraction** | System.IO.Abstractions           | 21            |
| **Containerization**        | Docker (multi-stage build)       | —             |
| **CI/CD**                   | GitHub Actions                   | —             |
| **API testing**             | Bruno                            | —             |

---

## Architecture notes

- **Single container**: the frontend is built to static files and served by the
  ASP.NET backend via `UseStaticFiles` + `MapFallbackToFile("index.html")`.
- **Archive and audit storage**: the archive directory remains the source of
  truth for files. The tree is loaded from disk on every request. SQLite stores
  only rename history on a separate local volume.
- **Authentication**: persistent `HttpOnly` + `SameSite=Strict` authentication cookie.
  Deploy behind a TLS-terminating reverse proxy (Caddy, nginx, Traefik) in production.
- **Write locking**: `SemaphoreSlim(1,1)` in `ArchiveService` serializes rename
  operations. Concurrent requests get `409 Conflict` immediately.

---

## API endpoints

| Method | Path                                      | Description                      |
| ------ | ----------------------------------------- | -------------------------------- |
| POST   | `/api/auth/login`                         | Log in (sets session cookie)     |
| POST   | `/api/auth/logout`                        | Log out                          |
| GET    | `/api/auth/status`                        | Check authentication status      |
| GET    | `/api/archive/tree`                       | Full archive tree                |
| GET    | `/api/archive/tree?path=...`              | Subtree at relative path         |
| GET    | `/api/archive/year-overview/photos?year=...` | Digitalfoto events and counts of JPG and JPEG files |
| POST   | `/api/archive/year-overview/video`        | Start with `{ "year": "2022", "jobId": "<new UUID>" }`; returns `202 Accepted` with the job ID and status URL |
| GET    | `/api/archive/year-overview/video/<id>`   | Poll scanning/probing progress, then read the result or error |
| DELETE | `/api/archive/year-overview/video/<id>`   | Cancel pending and running probes for the job |
| GET    | `/api/events?path=...`                    | Event details + file list        |
| POST   | `/api/events/rename?path=...`             | Sequential rename                |
| POST   | `/api/events/rename-by-datetime?path=...` | Date-time rename                 |
| GET    | `/api/audit?before=...&limit=...`          | Audit operations, newest first; omit `before` for the first page, then use `nextBefore` |
| GET    | `/api/audit/<operation-id>`               | Recorded file changes for a single operation |
| GET    | `/health`                                 | Health check (for Docker/probes) |

Video jobs belong to the account that starts them and run in memory. An active
job expires after two minutes without polling; finished results expire after
five minutes. An overview counts only files directly in each event directory,
and any missing video duration marks the entire event's total as incomplete.

Both rename endpoints return `200 OK` with updated event details and a `rename`
summary (`operationId`, `renamed`, `deleted`, `missingAuditEntries`) when the
operation completes. A no-op has no operation ID. If a checked plan includes permanent deletions, they
instead return `202 Accepted` with `filesToDelete` (exact filenames) and an
opaque `confirmationToken`, without changing files. To proceed, repeat the
same request after the user confirms and include `confirmationToken` in the
JSON body. Sequential rename also requires the original `startNumber` and
`fileOrder` (if provided); date-time rename needs only the token. A changed plan
is not executed with an old token: review any newly returned `202` preview before
retrying. Tokens are invalidated by a server restart.

Preflight conflicts return `422`; an unwritable audit store returns `503`
before any file changes. An execution or audit write failure during the
operation returns `500` with a message and `rename` summary. Earlier steps
may already have changed files, so reload the event before retrying. Preflight
is not a filesystem transaction or a lock against external archive writers.
