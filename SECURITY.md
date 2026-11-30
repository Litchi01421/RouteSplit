# Security Policy

## Supported versions

Security fixes are applied to the latest supported release. Older builds may be
removed from the Releases page without notice.

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's
private vulnerability reporting:

<https://github.com/Litchi01421/RouteSplit/security/advisories/new>

Include:

- affected version;
- Windows version and architecture;
- reproduction steps;
- impact (network interruption, privilege boundary, data exposure, etc.);
- any relevant logs with secrets, tokens, public IPs and personal data removed.

## Threat model and scope

RouteSplit is a Windows service that runs as **LocalSystem** and can modify:

- the IPv4 route table;
- the Windows hosts file managed block;
- adapter metrics;
- a local HTTP control endpoint on `127.0.0.1`.

The installer and service operations require administrator rights. The UI is
opened by the current user and authenticates to the local API with a random
token stored in `ipc.json`.

Known design boundaries:

- `ipc.json` is readable by `BUILTIN\Users` so a non-admin UI can work. A local
  user who can read it can control the service. Do not deploy on a multi-user
  machine where local users are untrusted.
- The tool changes system network configuration. A bug or a conflicting VPN,
  firewall, or endpoint security product can interrupt connectivity.
- No code-signing certificate is included in this repository. Release binaries
  are unsigned unless stated otherwise; verify the SHA256 in the release notes.

## Safe use

- Test on a machine where you can recover the network locally.
- Keep a rollback installer available.
- Do not run the service on production servers without a maintenance window.
- Use `--uninstall --remove-data` only when you intend to remove the RouteSplit
  configuration, logs and local state as well.
