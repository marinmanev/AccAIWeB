# Builds a small VMware Workstation VM that runs only AccAI Web: Debian 13, PostgreSQL, Caddy, nightly backups.
# Needs: VMware Workstation, the .NET 8 SDK and WSL (Ubuntu) on this PC. See vm/README.md.
#   powershell -ExecutionPolicy Bypass -File vm\build-vm.ps1
param(
    [string]$Out = "$PSScriptRoot\out\AccAI-VM",
    [int]$DiskGB = 20,
    [int]$MemoryMB = 2048,
    [int]$Cpus = 2,
    [string]$Distro = "Ubuntu",
    # For sharing (a GitHub release): no password is baked in. Each VM makes its own on first start and shows it
    # on its console; it must be changed at the first login.
    [switch]$Release
)
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$cache = "$PSScriptRoot\out\cache"
$stage = "$PSScriptRoot\out\stage"
$image = "debian-13-generic-amd64.qcow2"
$imageUrl = "https://cloud.debian.org/images/cloud/trixie/latest"

function Invoke-Wsl([string]$cmd) {
    wsl -d $Distro -u root -- bash -c $cmd
    if ($LASTEXITCODE -ne 0) { throw "WSL command failed: $cmd" }
}
function ConvertTo-WslPath([string]$p) { (wsl -d $Distro -- wslpath -a ($p -replace '\\', '/')).Trim() }

if (Test-Path "$Out\accai-disk.vmdk") { throw "$Out already holds a VM. Delete that folder (or pass -Out) to build a new one." }
New-Item -ItemType Directory -Force $cache, $stage, $Out | Out-Null

Write-Host "1/5 Tools in WSL (qemu-img, xorriso, openssl)"
Invoke-Wsl "command -v qemu-img >/dev/null && command -v xorriso >/dev/null || (apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq qemu-utils xorriso openssl >/dev/null)"

Write-Host "2/5 Debian 13 cloud image"
$sums = (Invoke-WebRequest "$imageUrl/SHA512SUMS" -UseBasicParsing).Content
if ($sums -is [byte[]]) { $sums = [Text.Encoding]::ASCII.GetString($sums) }
$expected = ($sums -split "`n" | Where-Object { $_ -match "\s$([regex]::Escape($image))$" }) -replace '\s.*$', ''
if (-not $expected) { throw "No checksum for $image in SHA512SUMS" }
$qcow = "$cache\$image"
if (-not (Test-Path $qcow) -or (Get-FileHash $qcow -Algorithm SHA512).Hash -ne $expected.ToUpper()) {
    Invoke-WebRequest "$imageUrl/$image" -OutFile $qcow -UseBasicParsing
    if ((Get-FileHash $qcow -Algorithm SHA512).Hash -ne $expected.ToUpper()) { throw "Checksum mismatch for $image" }
}

Write-Host "3/5 AccAI Web for Linux (self-contained, no .NET needed in the VM)"
Remove-Item -Recurse -Force "$stage\app", "$stage\seed" -ErrorAction SilentlyContinue
dotnet publish "$repo\src\AccAI.Web\AccAI.Web.csproj" -c Release -r linux-x64 --self-contained true -o "$stage\app" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "4/5 Seed CD (cloud-init settings, the app, the admin password)"
New-Item -ItemType Directory -Force "$stage\seed" | Out-Null
$userData = Get-Content "$PSScriptRoot\user-data.yaml" -Raw
if ($Release) {
    $firstBoot = @'
  - [sh, -c, "pw=$(tr -dc 'abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789' </dev/urandom | head -c 12); echo \"admin:$pw\" | chpasswd; chage -d 0 admin; printf '  First login:  admin  /  %s   (you then choose your own password)\\n\\n' \"$pw\" >> /etc/issue"]
'@
    $firstBoot += "`n"
    $userData = $userData.Replace("__PASSWORD_HASH__", "*").Replace("  # __RELEASE_RUNCMD__`n", $firstBoot).Replace("  # __RELEASE_RUNCMD__`r`n", $firstBoot)
} else {
    $password = (wsl -d $Distro -- bash -c "tr -dc 'abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789' </dev/urandom | head -c 16").Trim()
    if ($password.Length -ne 16) { throw "Could not make a password" }
    # Hash inside bash: a PowerShell pipe would add a carriage return to the password.
    $hash = (wsl -d $Distro -- bash -c "printf '%s' '$password' | openssl passwd -6 -stdin").Trim()
    if (-not $hash.StartsWith('$6$')) { throw "Could not hash the password" }
    $userData = $userData.Replace("__PASSWORD_HASH__", $hash)
}
[IO.File]::WriteAllText("$stage\seed\user-data", ($userData -replace "`r`n", "`n"))
[IO.File]::WriteAllText("$stage\seed\meta-data", "instance-id: accai-$([guid]::NewGuid().ToString('N').Substring(0,8))`nlocal-hostname: accai`n")
$s = ConvertTo-WslPath $stage
$o = ConvertTo-WslPath $Out
Invoke-Wsl "tar czf '$s/seed/accai-web.tar.gz' -C '$s' app && xorriso -as mkisofs -quiet -V cidata -J -r -o '$o/seed.iso' '$s/seed'"

Write-Host "5/5 Disk and VM"
$q = ConvertTo-WslPath $qcow
Invoke-Wsl "cp '$q' /tmp/accai.qcow2 && qemu-img resize -q /tmp/accai.qcow2 ${DiskGB}G && qemu-img convert -O vmdk -o subformat=monolithicSparse /tmp/accai.qcow2 '$o/accai-disk.vmdk' && rm /tmp/accai.qcow2"

@"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "21"
displayName = "AccAI Web"
guestOS = "debian12-64"
memsize = "$MemoryMB"
numvcpus = "$Cpus"
pciBridge0.present = "TRUE"
pciBridge4.present = "TRUE"
pciBridge4.virtualDev = "pcieRootPort"
pciBridge4.functions = "8"
vmci0.present = "TRUE"
sata0.present = "TRUE"
sata0:0.present = "TRUE"
sata0:0.fileName = "accai-disk.vmdk"
sata0:1.present = "TRUE"
sata0:1.deviceType = "cdrom-image"
sata0:1.fileName = "seed.iso"
ethernet0.present = "TRUE"
ethernet0.connectionType = "nat"
ethernet0.virtualDev = "vmxnet3"
ethernet0.addressType = "generated"
floppy0.present = "FALSE"
usb.present = "FALSE"
sound.present = "FALSE"
tools.syncTime = "TRUE"
"@ | Set-Content "$Out\AccAI-Web.vmx" -Encoding ascii

if ($Release) {
    @"
AccAI Web virtual machine (VMware Workstation / Player)

1. Unzip this folder and open AccAI-Web.vmx in VMware.
2. Press Play. The first start needs internet and takes about 2 minutes:
   it installs PostgreSQL, Caddy and AccAI Web.
3. The VM's screen then shows the address to open (http://<ip>/ or http://accai.local/)
   and a one-time password for the "admin" user. At the first login you choose your own.
4. Open the address in your browser and register the first office at /account/signup.

Backups: every night at 02:30 in /var/backups/accai inside the VM, kept 30 days.
More: https://github.com/marinmanev/AccAIWeB/blob/main/vm/README.md
"@ | Set-Content "$Out\README.txt" -Encoding utf8
} else {
    @"
AccAI Web VM - keep this file private.

Console / SSH login:  admin
Password:            $password
(change it after the first login with: passwd)
"@ | Set-Content "$Out\LOGIN.txt" -Encoding utf8
}

Remove-Item -Recurse -Force $stage
Write-Host ""
Write-Host "Done: $Out\AccAI-Web.vmx"
if ($Release) { Write-Host "Release build: no password inside. The VM shows a one-time password on its console at first start." }
else { Write-Host "Login: admin / $password   (also in $Out\LOGIN.txt)" }
Write-Host "Start it:  & 'C:\Program Files\VMware\VMware Workstation\vmrun.exe' -T ws start '$Out\AccAI-Web.vmx'"
Write-Host "The first start installs PostgreSQL and the app (about 2 minutes, needs internet); the console then shows the address."
