<div align="center">

<img src="docs/logo.svg" width="96" alt="RouteSplit logo">

# RouteSplit

**Split Windows traffic by domain, IP, or process — using two gateways at once.**

RouteSplit sends only the traffic you choose through a second network,
while everything else keeps using your normal connection. No TUN/TAP,
no proxy, no packet capture, no per-application configuration.

[English](README.md) · [简体中文](README.zh-CN.md)

[![Release](https://img.shields.io/github/v/release/Litchi01421/RouteSplit?style=for-the-badge&logo=github)](https://github.com/Litchi01421/RouteSplit/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e?style=for-the-badge)](LICENSE)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=for-the-badge&logo=windows)](https://github.com/Litchi01421/RouteSplit/releases)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4?style=for-the-badge&logo=dotnet)](BUILD.md)
[![Status](https://img.shields.io/badge/status-stable-22c55e?style=for-the-badge)](CHANGELOG.md)

[Download](#quick-start) · [How it works](#how-it-works) · [Features](#features) · [Build from source](BUILD.md) · [Security](SECURITY.md)

</div>

<p align="center">
  <img src="docs/screenshots/targets.png" width="860" alt="RouteSplit targets page">
</p>

> **One service, one routing table, two uplinks.** RouteSplit runs as a native
> Windows service, watches DNS and TCP ownership locally, and applies `/32`
> routes for the destinations you select. Everything else stays untouched.

### What's new in V1.0.1

- **Faster dashboard** — adapter enumeration is cached and the state API has a
  1-second budget, so a hung VPN or virtual adapter cannot block first paint.
- **Safer policy routing** — default gateways, DNS servers, on-link hosts and the
  default route are protected from policy routing.
- **Reliable in-place updates** — replaces a running executable by renaming it,
  not deleting it; failed upgrades roll back to the previous service.
- **Public desktop shortcut** — install and update create a shortcut every local
  user can see.
- **One-click uninstall** — Settings → Background service → Uninstall, with an
  option to delete configuration and logs.
- **Simpler codebase** — RouteSplit manages only its current configuration and
  routes, with no built-in exclusion templates or legacy migration paths.

---

## Why RouteSplit?

Most “dual network” tools work by creating a virtual adapter, intercepting
packets, or running a local proxy. That works, but it also changes how every
application reaches the network.

RouteSplit takes a smaller, more transparent path:

- **Uses the Windows routing table** — the same mechanism as `route.exe`.
- **No virtual NIC or proxy** — applications keep their normal sockets.
- **Per-domain, per-IP, or per-process** — a rule is a route, not a global switch.
- **Both gateways remain usable** — wired + Wi-Fi, office + home, local + remote.
- **Local-only control plane** — the UI talks to `127.0.0.1`; no cloud account.
- **Non-admin everyday use** — administrator is needed only to install, upgrade,
  or uninstall the service.

### Built for real dual-network setups

| Scenario | Primary | Secondary | Example target |
|---|---|---|---|
| Work laptop with wired office LAN + Wi-Fi | Ethernet | Wi-Fi | `internal.company.com` → wired |
| Home lab with a second ISP | Home router | LTE / travel router | `*.lab.example` → LTE |
| International / local split | Local ISP | Remote gateway | `github.com` → remote |
| Microservice debugging | Corporate LAN | Developer network | `api.example.com` → dev |
| Per-app isolation | Default network | Test network | `idea64.exe` → test network |

---

## How it works

```mermaid
flowchart LR
    A[Application] --> B[Windows DNS + TCP stack]
    B --> C[RouteSplit service]
    C --> D{Policy engine}
    D -->|domain / IP / process| E[Primary gateway]
    D -->|selected targets| F[Secondary gateway]
    E --> G[Default network]
    F --> H[Second network]
```

1. The service observes DNS lookups through **ETW** and tracks TCP owners.
2. A matching target is resolved to IPv4 addresses.
3. RouteSplit adds a host route (`/32`) through the configured gateway.
4. A periodic reconcile keeps routes alive and removes stale entries.
5. If the secondary side fails, targets can fall back to the primary gateway
   automatically, then switch back after recovery.

The UI is a normal local web application served by the service. It can be opened
from the Start Menu or by running the executable; it does **not** require a
browser extension or a separate server.

---

## Features

| Area | What you get |
|---|---|
| **Targets** | Domain, IPv4 / CIDR, or process. Optional subdomain matching and wildcards such as `*.example.com`. |
| **Exclusions** | Keep specific domains out of a split, with optional hosts-file pinning. |
| **Routing** | Per-target primary/secondary gateway, per-route TTL, route cap, and periodic reconciliation. |
| **Failover** | Health probes (auto / ping / DNS / TCP), failure and recovery thresholds, automatic fallback to the primary gateway. |
| **Process rules** | Pin a process to a gateway; optional reconnect of existing TCP connections. |
| **Network changes** | Follow DHCP gateway changes automatically without rerunning the wizard. |
| **Visibility** | Live DNS decisions, route table, rotating logs, and archived-log browser. |
| **Diagnostics** | One-click JSON bundle with config, engine, ETW, hosts, adapters, routes, and service state. |
| **Maintenance** | In-place upgrade with rollback, public desktop shortcut, one-click in-app uninstall. |
| **Experience** | Chinese/English UI, first-run wizard, one-click apply, start-at-boot service. |

### Safety-minded defaults

- DNS infrastructure addresses (root DNS servers, custom DNS, adapter DNS) are
  never installed as policy routes.
- A failed secondary DNS query cannot leave a black-hole DNS route behind.
- On resume from sleep, stale ETW events are dropped and live routing pauses
  briefly to avoid a route-table storm.
- Route ownership is tracked; uninstall removes only routes created by RouteSplit.
- Updates replace the executable without deleting the running image, so an
  occupied file cannot break the upgrade.

---

## Quick start

### 1. Download

Get the latest release:

- [**RouteSplit releases**](https://github.com/Litchi01421/RouteSplit/releases)
- `RouteSplit.V1.0.1.exe` — single native executable
- `RouteSplit-v1.0.1-win-x64.zip` — portable package with README and checksums

**Requirements:** Windows 10/11 x64. .NET Framework 4.x is already present on
supported Windows versions; no SDK or runtime installation is needed.

### 2. Install once

Run the executable and approve the UAC prompt. The installer:

- stops/replaces the existing `RouteSplit` service if present;
- installs the service with automatic startup;
- creates Start Menu and public desktop shortcuts;
- keeps configuration under `%ProgramData%\RouteSplit`;
- opens the local UI.

On later versions, the same executable performs an in-place upgrade. It copies
the new binary first, renames the occupied old binary, and moves the new one into
place; if anything fails, the previous service is restored.

The service starts with Windows, so no console window, scheduled task, or
PowerShell window is involved.

### 3. Run the setup wizard

Choose:

- the **primary** adapter/gateway (the normal internet path);
- the **secondary** adapter/gateway (the split path);
- optional adapter metrics, custom DNS, and startup options.

### 4. Add a target

Open **Targets → Add target**, then select:

- a domain (`api.example.com`), an IP/CIDR (`203.0.113.0/24`), or a process;
- the gateway to use;
- whether subdomains should match.

Click **Save** and **Apply now**. RouteSplit resolves the target and creates
the route; the dashboard shows the applied result.

### 5. Verify

Open the **Routes** page to see the owned `/32` routes, or run `route print`
in a terminal. `Diagnostics → Export` produces a support bundle without
secrets or authentication tokens.

---

## Everyday use

| Task | Admin required? |
|---|---|
| Open the UI | No |
| Add/edit/delete targets | No |
| Change gateway/probe settings | No |
| Apply routes, inspect logs, export diagnostics | No |
| Install / upgrade / uninstall the service | Yes, one UAC prompt |

The UI is served only on loopback. The access token is stored in
`%ProgramData%\RouteSplit\ipc.json` and is rotated on service start.

### Update and uninstall

- **Update:** run the new executable and approve one UAC prompt. The installer
  stops the service, renames the old binary, puts the new binary in place, and
  starts the service again. If a step fails, it restores the previous service.
- **Desktop shortcut:** install and update create
  `C:\Users\Public\Desktop\RouteSplit.lnk`, visible to every local user.
- **Uninstall:** use **Settings → Background service → Uninstall** or the Start
  Menu shortcut. Configuration and logs are kept unless you tick the delete box
  (or pass `--remove-data` on the command line).

---

## CLI

```text
RouteSplit.exe --install        Install or upgrade the service (UAC)
RouteSplit.exe --uninstall      Remove the service, keep user data
RouteSplit.exe --uninstall --remove-data
                               Remove the service and RouteSplit data
RouteSplit.exe --selftest [file]
                               Run built-in checks and exit
RouteSplit.exe --version        Print version and channel
```

Uninstall is also available inside the app: **Settings → Background service →
Uninstall**. The in-app action runs in the background, cleans the routes and
shortcuts it owns, and optionally removes configuration and logs.

---

## Configuration

Settings are stored in `%ProgramData%\RouteSplit\config.json`.

| Setting | Default | Purpose |
|---|---:|---|
| Route TTL | 1800 s | Base lifetime for dynamic routes |
| Max routes | 300 | Safety cap for owned routes |
| Reconcile interval | 300 s | Route-table reconciliation period |
| Secondary probe | 8 s | Health-check interval (3–120 s) |
| Failure threshold | 2 | Consecutive failures before fallback |
| Recovery threshold | 2 | Consecutive successes before switching back |
| Probe mode | `auto` | `auto` (ping → DNS), `ping`, `dns`, or `tcp` |
| Probe domain | `www.baidu.com` | Domain used by DNS-mode probes |
| TCP probe port | 53 | Port used by TCP-mode probes |
| Live route TTL | 3600 s | Lifetime for wildcard / observed-IP routes |
| Hosts sync | On | Pin excluded domains to their real IPs |
| Auto-follow gateway | On | Follow DHCP gateway changes |

The UI exposes these values under **Settings → Engine & routing**; the same
settings can be changed over the local API.

---

## Build from source

The project is intentionally buildable with the C# compiler that ships with
Windows; no .NET SDK, NuGet restore, or internet connection is required.

```bat
build.cmd
bin\RouteSplit.exe --selftest
```

See [BUILD.md](BUILD.md) for prerequisites, CI, release packaging, and the
source-tree layout. The current release is built and tested on Windows 10/11
x64 with the in-box .NET Framework compiler.

---

## Security model

RouteSplit runs a **LocalSystem** service because changing the routing table
requires elevation. The control plane is a loopback-only HTTP server with a
per-install token. The UI is a local HTML application; there is no remote
service, telemetry, or cloud account.

- The token file is readable by local users by design; do not expose the port
  to a network.
- Install/upgrade/uninstall require administrator approval.
- Diagnostics bundles contain configuration and network metadata, not the token.
- See [SECURITY.md](SECURITY.md) for reporting and hardening notes.

---

## Limitations

- **IPv4 only.** IPv6 routing is not implemented yet.
- **Process rules cover connection ownership, not every transport.** TCP
  connections can be reconnected on switch; UDP/QUIC flows are not individually
  steered.
- **Wildcard domains are best-effort.** They depend on observed DNS addresses;
  prefer exact domains where reliability matters.
- **Routing is not a VPN.** Applications that bypass the Windows resolver
  (for example, some DoH/DoQ clients or hard-coded endpoints) may not follow
  domain rules.
- **Third-party dependencies remain third-party.** A split domain can still
  load assets from another host that is not in the target list.
- **No TUN/TAP or proxy.** RouteSplit changes routes; it does not inspect or
  decrypt traffic.

---

## Related projects

| Project | Focus | How RouteSplit differs |
|---|---|---|
| [HypoMux](https://github.com/Hypostasis-Cat/HypoMux) | Multi-NIC aggregation and smart traffic scheduling (Go/Wails) | RouteSplit is a native Windows service and uses the OS routing table directly; no Wails runtime. |
| [NetRedirector](https://github.com/tokyoxpa3/NetRedirector) | WinDivert-based multi-process and multi-NIC routing with failover | RouteSplit has no packet capture or virtual adapter. |
| [GateShift](https://github.com/ourines/gateshift) | Gateway switching for OpenWrt bypass routers | RouteSplit keeps both gateways active simultaneously and routes per target. |
| [bindip](https://github.com/katlogic/bindip) | Bind applications to network interfaces | RouteSplit works at the route/DNS layer and supports domains and processes. |
| [Bifrost](https://github.com/bifrost-proxy/bifrost) | High-performance Rust proxy server with rule-based request handling | RouteSplit is not a proxy; applications use normal sockets. |

Have a similar project? Open an issue and we will add it.

---

## Contributing

Issues, test reports, and pull requests are welcome. Please read
[CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md) first.
For routing bugs, include the RouteSplit version, Windows build, adapter layout,
and a diagnostics export with secrets removed.

---

## License

[MIT](LICENSE) © RouteSplit contributors.

RouteSplit is an independent open-source project. It is not affiliated with
Microsoft, JetBrains, Tencent, or any network provider.
