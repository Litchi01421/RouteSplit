# Architecture

## Components

| Component | File(s) | Responsibility |
|---|---|---|
| Launcher / entry | `src/Program.cs`, `src/Launcher.cs` | CLI modes, single-instance UI, open Edge/WebView2, install/upgrade entry |
| Service host | `src/Svc.cs`, `src/Installer.cs` | SCM install/uninstall, LocalSystem service lifecycle, upgrade safety |
| Backend | `src/Backend.cs` | starts HTTP server, owns port/token, waits for readiness |
| Local API | `src/HttpServer.cs`, `src/Api.cs` | loopback HTTP, token auth, JSON API |
| Engine | `src/Engine.cs` | event loop, target/exclusion application, health/failover, maintenance |
| ETW DNS watcher | `src/EtwDnsWatcher.cs` | DNS-Client ETW session, DNS query/response events |
| Resolver | `src/Dns.cs` | custom A/PTR query client, cache, probes, DNS infrastructure filtering |
| Route ledger | `src/RouteManager.cs` | route ownership, add/remove/reconcile, TTL, DNS route safety |
| Hosts / rules | `src/Hosts.cs`, `src/Rules.cs` | managed hosts block, domain/CIDR/pattern helpers |
| Config / store | `src/Config.cs`, `src/Store.cs` | JSON config, validation, targets/excludes, backups |
| UI | `web/index.html`, `web/app.css`, `web/i18n.js`, `web/ui.js`, `web/pages.js` | local web console, DOM morph refresh, settings/wizard |

## Startup

1. `Program` detects CLI mode.
2. In UI mode, it checks the service; if needed, elevates once to install/repair.
3. Service `RouteSplit` starts `Backend`, which binds `127.0.0.1:<port>` and writes `ipc.json` (port + random token).
4. Launcher waits for `/api/ping`, then opens:
   `http://127.0.0.1:<port>/?k=<token>#dashboard`
5. Engine starts ETW DNS session, loads config, applies targets/exclusions, starts health and maintenance loops.

## Data flow

- DNS event -> `EtwDnsWatcher` -> `Engine.HandleDnsEvent`.
- Domain target -> resolver -> observed IPs -> `/32` route via selected gateway.
- Process target -> TCP owner table -> per-process route for the connection's remote IP; optionally reset connections.
- Exclusions -> no route; optional hosts block maps first successful IP.
- Periodic full apply re-resolves targets and reconciles rules.
- `RouteCheckInterval` only repairs the route ledger; it does not resolve DNS.

## Route ownership and safety

- Every owned route is recorded in `owned_routes.json` with source, gateway and timestamps.
- Uninstall, pause and reconcile only touch routes recorded as owned.
- DNS server addresses and DNS infrastructure must never be policy-routed through the secondary gateway; doing so can black-hole all name resolution.
- `SecondaryAvailable=false` disables secondary DNS routes and forces safe fallback.
- The service does not create a default route; it only adds `/32` policy routes.

## UI refresh

`ui.js` uses a small DOM morph (`RT.morphNode`/`RT.morphChildren`) to update the
current page without replacing the whole tree. Full render is forced on page
change, language change or first paint. Settings edits and open modals suppress
auto-refresh.

## Limitations

- IPv4 only for policy routing; `ipv6` config is reserved but not implemented.
- UDP/QUIC process-level routing is incomplete; domains are learned via DNS
  events and TCP ownership is used for process identification.
- TUN/WFP-based tools cover more traffic classes; this project intentionally
  avoids kernel drivers and proxy hijacking.
