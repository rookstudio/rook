# ADR 0003 — One generated contract and descriptor for guests and release members

Status: accepted · Owner: rook · Read next: [Module isolation](../module-sandbox.md), [Guest protocol](../sandbox-protocol.md), [Implementation roadmap](../sandbox-roadmap.md)

## Decision

1. Cut the public module contract once: `ModuleContract.Version` 5, manifest schema 5,
   package format 2 and signature 6. Require exact schema and protocol versions and refuse
   mismatches. Provide no legacy loading shims and do not migrate old roots, grants, trust,
   settings or prompts automatically.
2. Replace executable manifest self-description and runtime registration with static canonical
   JSON descriptors and closed operation schemas generated at build time from declarations.
   Sign a domain-separated canonical JSON descriptor with the existing module role, excluding
   only the detached signature. Bind publisher, id, version, host generation, targets, entry,
   every file size and SHA-256, dependencies, schemas, routes, imports, exports, requested
   scopes, optionality and limits. Reject duplicate keys, unknown fields, noncanonical
   identifiers and ambiguous encodings.
3. Generate host, client and handler code, WIT bindings, Dart payloads and fixtures from the
   same schema IR. Every release member and every guest that implements an operation uses the
   same generated handler interface and host request/validation path; only transport changes.
   Do not add a separate rich in-process API for release members or first-party tests.
4. Extend only the existing [extension model](../../workspace/extension-model.md) and keyed
   provider registries with descriptor-backed static points. Only catalog-declared points can
   be read passively or invoked; `InProcessOnly` points remain release-member-only until their
   contract is redesigned. No CLR type names, assembly-qualified payloads, live handles,
   callbacks, provider objects, reflection or generic service lookup cross the seam, and the
   launcher never scans packages or reflects over guest assemblies to discover features.
5. Generate one restricted schema vocabulary for records, bounded lists, UTF-8 strings,
   integers, bytes, enums, tagged results and opaque resources. Version operations by owner,
   name, major and exact schema digest; reject narrowing or reinterpretation under an existing
   digest. A new privileged effect requires reviewed host code, permission text, validator and
   denial tests.

## Consequences

The breaking cut rebuilds every consumer, public authoring package, testing package, registry
tool, analyzer and release gate in one coordinated change. Existing contracts and executable
integrations do not survive as parallel APIs. Descriptor and schema generation becomes the
single source of truth for validation and documentation; hand-edited schemas, runtime provider
registration and mechanical wrapping of rich interfaces are rejected.
