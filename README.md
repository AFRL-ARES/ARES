# ARES OS 2.0: Autonomous Self-Driving Lab Orchestration Software
ARES OS is a self-driving lab (SDL) orchestration software designed for closed-loop autonomous research and discovery. ARES serves as the central hub for integrating devices, planners, and analyzers for self-directed scientific campaigns.

## Documentation
You can find our main documentation on ARES as well as the rest of the ARES ecosystem by visting https://afrl-ares.github.io/ to browse our centralized documentation site.

## CLEARANCE
Distribution A. Approved for public release: distribution unlimited. AFRL-2025-5329

## Browser gRPC

The ARES host supports native gRPC over HTTP/2 and gRPC-Web for browser clients.
Generate the browser client from the matching `ARES-datamodel` protos and use a
gRPC-Web transport. Invoke `protoc` separately for each input proto, with both
the `protos/datamodel` and `protos/services` include roots, as the .NET build does.
Some existing enums share names across files. Server streams support cancellation
with an abort signal.

- **Local demo** uses the `UI` launch profile and loopback addresses. Browser calls
  are token-free. A separate development server can be allowlisted with
  `BrowserGrpc__AllowedOrigins__0=http://localhost:5173`.
- **Secured deployment** uses `BrowserGrpc__Mode=Secured`,
  `BrowserGrpc__Authority` (the HTTPS issuer), and `BrowserGrpc__Audience` (the API
  audience). Serve the browser and API on the same HTTPS origin. Both native and
  browser clients must send a bearer access token with a subject and the
  `AresUser` or `AresAdmin` role. The role claim defaults to `roles` and can be
  set with `BrowserGrpc__RoleClaimType`.
- **Private native service** keeps browser transport disabled when ARES is
  started outside demo mode with no browser configuration.

Demo notification clients can set `x-ares-client-id` to a per-tab UUID for
notification read state. Authenticated sessions use the issuer and subject.
Notification history and read state last for the lifetime of the ARES process.

For development against unpublished contracts, place the matching
`ARES-datamodel` checkout alongside `ARES` and build with
`-p:UseLocalAresDatamodel=true`. Package-only builds require the datamodel
version pinned by the project references.
