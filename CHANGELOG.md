# Changelog

All notable changes to the public RouteSplit edition are documented here.

## 1.0.0 - 2026-11-30

First independent public release. RouteSplit is a Windows dual-gateway
policy-routing tool with a native service and a local-only control UI.

### Added

- Per-domain, per-IP-range and per-process routing through a chosen gateway.
- ETW DNS visibility plus TCP connection-owner tracking on Windows 10/11.
- Wildcard domains, exclusions, hosts synchronization and route reconciliation.
- Secondary-gateway health probing, automatic failover and recovery hysteresis.
- One-click in-place update with rename-first replacement, retry and rollback.
- Public desktop shortcut created during install and update.
- In-app uninstall from Settings, with optional configuration/log removal.
- Diagnostics export and archived log browser.
- Bilingual Chinese/English UI.
- Self-tests and an HTTP API regression suite for a local-only service.

### Security and privacy

- The control API listens on loopback only and requires a per-install token.
- No telemetry, cloud account or remote control channel.
- Exclusions are always user-defined; this edition ships **no built-in
  company or tenant templates**.

### Verification

- Self-tests: 46 checks.
- API regression: 45 checks.
- UI JavaScript syntax checked with Node.

### Notes

- RouteSplit is IPv4-only.
- QUIC/UDP application traffic is not attributed per process; TCP ownership
  and DNS events are used for policy decisions.
- Exact domains are recommended over wildcards for the most stable behavior.
