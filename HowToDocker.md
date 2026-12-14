# How to run the discovery server in Docker (step by step)

This guide assumes you have never done it before. The commands are for **Windows PowerShell**.

## Words you will see

| Word | Meaning |
|---|---|
| **Image** | A packaged copy of the server, ready to run. Like an installer that is already installed. |
| **Container** | A running copy of an image. You can start, stop and delete it. |
| **Volume** | A folder managed by Docker that survives when the container is deleted. Here it keeps your settings. |
| **Docker Compose** | Reads `docker-compose.yml` and does all the work with one command. |
| **Registry** | A website that stores images (for example Docker Hub). You only need it to run the image on another machine. |

The image of each version is published in `ghcr.io/dilandau2001/dilan-servicediscovery`, so you do not need to build it.

## What you need

- [Docker Desktop](https://www.docker.com/products/docker-desktop/), **open and running**.
- This repository on your computer.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download), only for the test client of step 6.

Open PowerShell **in the root folder of the repository** (the one with `docker-compose.yml`). Run every command from there.

Ports **5294**, **5295** and **6000** must be free: close the server if you are running it outside Docker.

## Step 1. Create the certificate (only once)

The server uses a certificate to encrypt the communication. If you already have
`Src\BlazorServer\dilan.serviceDiscovery.pfx` and you know its password, **skip this step**: running it again replaces the file.

```powershell
.\scripts\New-ServiceDiscoveryCertificate.ps1 -Password (Read-Host -AsSecureString) -Trust
```

- Type a password and press Enter. Use letters and numbers, and remember it.
- Windows asks if you want to trust the certificate. Say **Yes**.
- If other computers will connect, add their way of reaching this one with `-ExtraDnsNames` or `-ExtraIpAddresses`.

## Step 2. Tell Docker the passwords (only once)

Create a file called `.env` next to `docker-compose.yml`:

```powershell
notepad .env
```

Write these lines, with your own values, and save:

```
CERT_PASSWORD=yourpassword
API_KEY=a-long-secret-for-clients
WEB_USER=admin
WEB_PASSWORD=another-secret
```

- `CERT_PASSWORD` is the one of step 1.
- `API_KEY`: the services need it to register. `WEB_USER` and `WEB_PASSWORD`: to enter the web.
- They are required because the ports are open to your network. To leave one of the protections out, write it empty (`API_KEY=`).

Never commit `.env` or the `.pfx` file to git. Both are already ignored.

## Step 3. Download and start

```powershell
docker compose pull
```

```powershell
docker compose up -d
```

The first command downloads the image (about 110 MB). The second one creates the container and starts it. `-d` leaves it running
in the background.

- It uses the latest version. For a specific one, add for example `VERSION=1.0.4` to `.env`.
- If you change the code, build your own image instead: `docker compose up --build -d`. The first time takes a few minutes.

## Step 4. Check that it is alive

```powershell
docker compose ps
```

The status must say `Up` and, after some seconds, `(healthy)`.

```powershell
docker compose logs
```

You should see that it is listening on ports 5294, 5295 and 6000, without errors.

- The warning `No XML encryptor configured` is normal here.

In Docker Desktop you will now see the image under **Images**, the container under **Containers** and the data under **Volumes**.

## Step 5. Open the web

Go to <https://localhost:5295>. (<http://localhost:5294> takes you there too.)
Enter with `WEB_USER` and `WEB_PASSWORD`.
The [Manual](https://localhost:5295/manual/start) has the code for your services and explains each option. It does not need the login.

## Step 6. Register a test client

Open **another** PowerShell window in the repository folder:

```powershell
dotnet run --project Test/Samples/SampleClient1 -- --name Demo --callback-port 5000 --api-key a-long-secret-for-clients
```

1. It must say `Connected: the service is registered.`
2. Press `1` and Enter: it finds `Demo`.
3. `Demo` appears in the web.
4. Press Enter to close the client. The web shows it as offline.

## Step 7. Change settings from the web

1. Go to <https://localhost:5295/settings>.
2. Change what you need and save. The values written in `.env` can only be changed there.

If you left the web login empty, it asks for a code, because for Docker your PC is "another machine". Use the one in the last
line of the logs. There is a new one every time the server starts.

Your settings are kept in a volume, so they survive when the container is recreated.

## Everyday commands

| I want to... | Command |
|---|---|
| Stop the server (keep settings) | `docker compose down` |
| Start it again | `docker compose up -d` |
| Update to the latest version | `docker compose pull`, and `docker compose up -d` |
| Apply changes in `docker-compose.yml` or `.env` | `docker compose up -d` |
| Apply a new certificate | `docker compose up -d --force-recreate` |
| Apply changes in the code | `docker compose up --build -d` |
| See the logs live (Ctrl+C to leave) | `docker compose logs -f` |
| **Delete the saved settings** and stop | `docker compose down -v` |

You can also start and stop the container with the buttons of Docker Desktop.
If you do not stop it, it starts again by itself when Docker Desktop starts.

**Do not press "Run" on the image** in Docker Desktop: that new container has no certificate nor password.
Always create the container with `docker compose`.

## Optional: metrics for Prometheus

Add `METRICS_TOKEN=a-third-secret` to `.env` and run `docker compose up -d` again. Prometheus reads
`https://localhost:5295/metrics` with that token. See [Metrics and health](README.md#metrics-and-health).

## Why does auto discovery not work in Docker?

The container is not in your local network, it lives in a **virtual network of Docker**:

```
Your network ---- Your PC ---- Docker Linux VM ---- Docker network ---- container
                                                                        (announces here)
```

- The server announces itself with **multicast**, and those messages do not leave the Docker network.
- Publishing ports only forwards connections that **come in**. The announcement goes **out**, to nobody in particular.
- The announced address would be an internal one that your network cannot reach.

So `docker-compose.yml` disables it. What you can do:

- **Recommended:** tell each client where the server is (`DiscoveryServerHost`, or `--host` in the test client).
  Use a name or IP included in the certificate, and the client machine must trust the certificate.
- **Docker on native Linux:** `network_mode: host` or a `macvlan`/`ipvlan` network should allow multicast (not tested with this project).
  In Docker Desktop, host networking is not enough.
- If you need auto discovery on Windows, run the server outside Docker.

## Something fails

| What you see | What to do |
|---|---|
| `failed to connect to the docker API` | Docker Desktop is not running. Open it and wait until it is ready. |
| `Set CERT_PASSWORD...`, `Set API_KEY...`, `Set WEB_USER...` | Something of step 2 is missing, or you are in the wrong folder. |
| `port is already allocated` | Something else uses 5294, 5295 or 6000. Close it. |
| The container restarts again and again | Look at `docker compose logs`. Usually a wrong password or a missing `.pfx`. |
| The browser or the client rejects the certificate | Create it with `-Trust`, and connect with a name included in it. |
| `running scripts is disabled on this system` | Run `Set-ExecutionPolicy -Scope Process RemoteSigned` and try again. |
| `MSB3021 ... being used by another process` | A previous test client is still open. Close it. |

## Advanced: doing it by hand, without Compose

You do not need this. It shows what Compose does for you. Stop Compose first (`docker compose down`) to free the ports.

Build the image:

```powershell
docker build -t dilansd .
```

Create and start the container (replace `YOUR_PASSWORD`):

```powershell
docker run -d --name dilansd `
  -p 5294:5294 -p 5295:5295 -p 6000:6000 `
  -e ServiceConfigurationOptions__UseCertificateFile=true `
  -e ServiceConfigurationOptions__CertificateFilePath=/certs/server.pfx `
  -e ServiceConfigurationOptions__UseCertificateFilePassword="YOUR_PASSWORD" `
  -e ServiceConfigurationOptions__EnableAutoDiscover=false `
  -e ServiceConfigurationOptions__ApiKey="YOUR_API_KEY" `
  -e WebAuthentication__UserName="YOUR_USER" `
  -e WebAuthentication__Password="YOUR_WEB_PASSWORD" `
  -v "${PWD}\Src\BlazorServer\dilan.serviceDiscovery.pfx:/certs/server.pfx:ro" `
  -v websettings:/app/web-settings `
  -v dataprotection:/home/app/.aspnet/DataProtection-Keys `
  dilansd
```

See the logs, and delete the container:

```powershell
docker logs dilansd
```

```powershell
docker rm -f dilansd
```

## Advanced: copy the image to another machine without Internet

Save it to a file (about 290 MB):

```powershell
docker save -o dilansd.tar dilansd
```

Copy the file, and load it in the other machine:

```powershell
docker load -i dilansd.tar
```

The certificate and the passwords are not in the file: that machine needs its own.

## Advanced: upload your own image to Docker Hub

Only needed if you change the code and want to run it on another machine. Replace `YOUR_USER`:

```powershell
docker login
```

```powershell
docker tag dilansd YOUR_USER/dilansd:1.0.4
```

```powershell
docker push YOUR_USER/dilansd:1.0.4
```

(With an image built by Compose, use the name shown by `docker images` instead of `dilansd`.)

Uploading publishes the image, and the repository may be public: check it first.
The certificate and `.env` are not inside the image, whoever runs it must provide their own.
