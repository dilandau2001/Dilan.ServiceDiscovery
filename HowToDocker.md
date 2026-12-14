# How to run the discovery server in Docker (step by step)

This guide assumes you have never done it before. The commands are for **Windows PowerShell**.

## The short version

```powershell
docker run -d --name discovery --restart unless-stopped -p 5294:5294 -p 5295:5295 -p 6000:6000 -v discovery:/data ghcr.io/dilandau2001/dilan-servicediscovery
```

Open <https://localhost:5295>, type the code shown by `docker logs discovery`, and create your user. That is all: the rest is
configured in the web. The steps below explain it.

## Words you will see

| Word | Meaning |
|---|---|
| **Image** | A packaged copy of the server, ready to run. Like an installer that is already installed. |
| **Container** | A running copy of an image. You can start, stop and delete it. |
| **Volume** | A folder managed by Docker that survives when the container is deleted. Here it keeps your settings. |
| **Registry** | A website that stores images. The one of this project is `ghcr.io/dilandau2001/dilan-servicediscovery`. |

The image has no passwords nor certificates inside. Each installation has its own.

## What you need

- [Docker Desktop](https://www.docker.com/products/docker-desktop/), **open and running**. Nothing else.
- Ports **5294**, **5295** and **6000** free: close the server if you are running it outside Docker.

## Step 1. Start it

Run the command of the short version. The first time it downloads the image (about 110 MB).

| Part | What it does |
|---|---|
| `-d` | Leaves it running in the background. |
| `--name discovery` | The name of the container, used by the other commands. |
| `--restart unless-stopped` | Starts it again with Docker, until you stop it. |
| `-p 5294:5294 -p 5295:5295 -p 6000:6000` | Opens the ports: web, encrypted web and services. |
| `-v discovery:/data` | Keeps the settings in a volume. **Do not leave it out**: without it you lose them when you update. |

## Step 2. Check that it is alive

```powershell
docker ps
```

The status must say `Up` and, after some seconds, `(healthy)`.

```powershell
docker logs discovery
```

The last line has the code you need now:

```
First start: open the web and create the user. ... it asks for the code 384AAC816732
```

The warnings about the api key, the certificate and the encryption are normal now: they tell you what is left to protect.

## Step 3. Create your user

1. Go to <https://localhost:5295>.
2. The browser says that the connection is not private. It is expected: the server created its own certificate. Choose to continue.
3. Type the code, a user name and a password.

The code is needed because the ports are open to your network: only somebody with access to the server can read its log.
There is a new one every time the server starts.

You can also press *Continue without login*, which does not need the code. Then anyone who reaches the web can see the services, and
changing the settings asks for the code.

## Step 4. Connect a service

Services can already register, without TLS nor key. With this repository and the
[.NET 10 SDK](https://dotnet.microsoft.com/download) you can try it with the test client:

```powershell
dotnet run --project Test/Samples/SampleClient1 -- --name Demo --callback-port 5000 --no-tls
```

It must say `Connected: the service is registered.`, and `Demo` appears in the web. Press Enter to close it.

The [Manual](https://localhost:5295/manual/start) has the code for your own services.

## Step 5. Protect it

Do it before using it seriously. Everything is in **Settings**:

1. **Certificate**: upload your pfx and write its password. It must include the name that the services use to reach the server.
   To create one for tests: `.\scripts\New-ServiceDiscoveryCertificate.ps1 -Password (Read-Host -AsSecureString) -Trust`
2. **gRPC server**: turn on *Encrypt gRPC with TLS*.
3. Restart it: `docker restart discovery`
4. **gRPC server**: *Generate a key*, and copy it to your services.

From then on the services need `UseSecureConnection = true` and the key. With the test client, use
`--api-key YOUR_KEY` instead of `--no-tls`.

## Everyday commands

| I want to... | Command |
|---|---|
| Stop the server (keeps the settings) | `docker stop discovery` |
| Start it again | `docker start discovery` |
| Apply new ports, TLS or certificate | `docker restart discovery` |
| See the logs live (Ctrl+C to leave) | `docker logs -f discovery` |
| **Delete everything**, also the settings | `docker rm -f discovery`, and `docker volume rm discovery` |

To update, download the new version, delete the container and run the command of step 1 again. The settings are in the volume, so you
do not lose them:

```powershell
docker pull ghcr.io/dilandau2001/dilan-servicediscovery
```

```powershell
docker rm -f discovery
```

**To change a port**, change only the number on the left, for example `-p 7000:6000`. Do not change the ports in Settings: inside the
container they must stay as they are.

## With Docker Compose

The same, written in a file, so you do not need to remember the command. From the root folder of this repository:

```powershell
docker compose up -d
```

| I want to... | Command |
|---|---|
| See the code of the first start, and the logs | `docker compose logs` |
| Stop it (keeps the settings) | `docker compose down` |
| Restart it | `docker compose restart` |
| Update it | `docker compose pull`, and `docker compose up -d` |
| Use your own code | `docker compose up --build -d` |
| **Delete everything**, also the settings | `docker compose down -v` |

## Optional: fix the values without the web

Useful to install it automatically. Create a file called `.env` next to `docker-compose.yml`, with the lines you need:

```
API_KEY=a-long-secret-for-clients
WEB_USER=admin
WEB_PASSWORD=another-secret
METRICS_TOKEN=a-third-secret
VERSION=1.0.4
```

- Apply it with `docker compose up -d`.
- They win over the web, which shows them as locked.
- With `WEB_USER` and `WEB_PASSWORD` the web does not ask to create the user.
- `METRICS_TOKEN` is the one that Prometheus needs to read `/metrics`. See [Metrics and health](README.md#metrics-and-health).
- For the certificate, see [docker-compose.certificate.yml](docker-compose.certificate.yml).
- Any other option of `appsettings.json` is also an environment variable, with `__` between levels: `ServiceConfigurationOptions__RefreshTimeInSeconds`.

Never commit `.env` or the `.pfx` file to git. Both are already ignored.

### If you already used the first docker-compose.yml of 1.0.4

It required a certificate file and the passwords in `.env`. Your settings are kept, but to continue using the certificate of the file
add these lines to `.env`:

```
COMPOSE_PATH_SEPARATOR=,
COMPOSE_FILE=docker-compose.yml,docker-compose.certificate.yml
```

## Why does auto discovery not work in Docker?

The container is not in your local network, it lives in a **virtual network of Docker**:

```
Your network ---- Your PC ---- Docker Linux VM ---- Docker network ---- container
                                                                        (announces here)
```

- The server announces itself with **multicast**, and those messages do not leave the Docker network. A higher TTL does not help:
  nobody forwards them.
- Publishing ports only forwards connections that **come in**. The announcement goes **out**, to nobody in particular.
- The announced address would be an internal one that your network cannot reach.

What you can do:

- **Recommended:** tell each client where the server is (`DiscoveryServerHost`, or `--host` in the test client).
  Use a name or IP included in the certificate, and the client machine must trust the certificate.
- **Docker on native Linux:** `network_mode: host` or a `macvlan`/`ipvlan` network should allow multicast (not tested with this project).
  In Docker Desktop, host networking is not enough.
- If you need auto discovery on Windows, run the server outside Docker.

## Something fails

| What you see | What to do |
|---|---|
| `failed to connect to the docker API` | Docker Desktop is not running. Open it and wait until it is ready. |
| `port is already allocated` | Something else uses 5294, 5295 or 6000. Close it, or use another port on the left. |
| `Wrong code` | The server has started again since then. Look for the last code in the log. |
| The web asks to create the user again | The container was created without `-v`, or with another volume. |
| `Cannot write in '/data'` | You mounted a folder that the server cannot write. Use a volume, or give permission to the user 1654. |
| The container restarts again and again | Look at `docker logs discovery`. Usually a certificate that cannot be read. |
| The browser or the client rejects the certificate | Upload one that they trust, and connect with a name included in it. |
| `Set CERT_PASSWORD in a .env file` | You use `docker-compose.certificate.yml` without its password. |
| `running scripts is disabled on this system` | Run `Set-ExecutionPolicy -Scope Process RemoteSigned` and try again. |

## Advanced: build your own image

```powershell
docker build -t dilansd .
```

Use `dilansd` instead of `ghcr.io/dilandau2001/dilan-servicediscovery` in the command of step 1.

To copy it to another machine without Internet, save it to a file (about 290 MB), copy the file and load it there:

```powershell
docker save -o dilansd.tar dilansd
```

```powershell
docker load -i dilansd.tar
```

The settings and certificates are not in the file: that machine starts from the beginning.
