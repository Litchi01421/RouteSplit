# RouteSplit v1.0.1

Small stability release focused on desktop startup and routing safety.

## Fixed

- **Faster dashboard:** adapter enumeration is cached for 2 seconds, and the
  state API uses a 1-second budget. A hung VPN, WSL/Docker adapter, or stale
  virtual NIC can no longer block the first dashboard paint.
- **Safer policy routing:** configured default gateways, adapter addresses,
  DNS servers, on-link hosts, and the default route are rejected as policy
  destinations. Route cleanup also skips `0.0.0.0/0`.
- **IDEA/local-debug network loss:** the guard above prevents a domain,
  wildcard, process, or exclusion rule from sending local network
  infrastructure through the secondary gateway.

## Verification

- Self-tests: 51/51.
- API smoke: `/api/system/templates` is gone (404); template import adds 0;
  generic text import still works.
- The dev machine that reported the original issue had no logs and could not be
  reproduced locally, so these are defensive fixes and need user re-testing.

## Assets

- `RouteSplit.V1.0.1.exe` - single native executable
- `RouteSplit-v1.0.1-win-x64.zip` - portable package with docs and checksums
- `SHA256-v1.0.1.txt`

Requirements: Windows 10/11 x64. Administrator is required only for
install/upgrade/uninstall.
