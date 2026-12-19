# AccAI Web as a small virtual machine

A VMware Workstation VM that runs only AccAI Web: Debian 13 (cloud image, no desktop), PostgreSQL 17, the app as a
systemd service, Caddy in front on port 80, and a nightly database backup. About 1.6 GB on disk, 2 GB RAM, 2 CPUs.

## Build it

On a Windows PC with VMware Workstation, the .NET 8 SDK and WSL (Ubuntu):

```powershell
powershell -ExecutionPolicy Bypass -File vm\build-vm.ps1
```

It downloads the Debian 13 cloud image (checked against Debian's SHA512SUMS), publishes the app for Linux, and writes
`vm\out\AccAI-VM\` with `AccAI-Web.vmx`, the disk, a small seed CD and `LOGIN.txt`. A random password for the
`admin` user is made on every build and only saved in `LOGIN.txt` (the `vm/out` folder is not committed).

Options: `-DiskGB 40`, `-MemoryMB 4096`, `-Cpus 4`, `-Out D:\VMs\AccAI`.

## Start it

Open `AccAI-Web.vmx` in VMware Workstation and press Play, or:

```powershell
& "C:\Program Files\VMware\VMware Workstation\vmrun.exe" -T ws start "vm\out\AccAI-VM\AccAI-Web.vmx"
```

The first start needs internet and takes about 2 minutes: it installs PostgreSQL, Caddy and the app. The VM's
console then shows the address, for example `http://192.168.42.132/`. `http://accai.local/` works too.
Register the first office at `/account/signup`.

The VM is on VMware's NAT network, so only this PC can open it. To let other computers on the office network in,
switch the network adapter to *Bridged* in the VM's settings.

## Inside the VM

| What | Where |
| --- | --- |
| Login (console or SSH) | `admin`, password in `LOGIN.txt`; change it with `passwd` |
| Settings (AI key, legal texts, sign-up) | `/etc/accai/accai.env`, then `sudo systemctl restart accai-web` |
| App files | `/opt/accai/app` |
| Cookie keys, SAF-T schema | `/var/lib/accai/keys`, `/var/lib/accai/nap` |
| Logs | `journalctl -u accai-web` |
| Backups | `/var/backups/accai`, every night at 02:30 (or at the next start if the VM was off), kept 30 days |
| Backup now | `sudo systemctl start accai-backup` |

The database uses a local socket with peer authentication, so there is no database password to keep. PostgreSQL and
the app listen only inside the VM; only port 80 (Caddy) and 22 (SSH) are open.

Copy the backups off the VM now and then (`scp admin@accai.local:/var/backups/accai/* .`). Restore into an empty
database with `gunzip -c accai-DATE.sql.gz | sudo -u accai psql accai`.

## Updating the app

Build a new VM, or copy a new Linux build in:

```powershell
dotnet publish src\AccAI.Web -c Release -r linux-x64 --self-contained -o publish\linux
scp -r publish\linux admin@accai.local:/tmp/app
```

```sh
sudo systemctl start accai-backup && sudo systemctl stop accai-web
sudo rm -rf /opt/accai/app && sudo mv /tmp/app /opt/accai/app && sudo chmod +x /opt/accai/app/AccAI.Web
sudo systemctl start accai-web
```

Database migrations run by themselves when the new version starts.

## On a VPS

`user-data.yaml` is plain cloud-init. For a public server with a domain, [DEPLOY.md](../docs/DEPLOY.md) (Docker) is
the tested path. In this VM, replacing `:80` with your domain in `/etc/caddy/Caddyfile` gives automatic HTTPS.
