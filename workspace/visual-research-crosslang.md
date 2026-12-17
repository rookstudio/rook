# Cross-language neutral declarative UI research for `Respect.Views`

**Reviewed:** 2026-12-17  
**Method:** primary-source review of specifications, repositories, release pages, package metadata, and vendor/licensing docs. No files edited, no builds run.

## Bottom line

- **Closest semantic match:** **Milano 2.1** (Document-Driven UI). It is the only surveyed project whose core contract directly provides typed, consumer-defined semantic component vocabularies, typed host actions with result/failure payloads, typed host functions, per-surface action grants, unknown-type fallback policies, deterministic validation/conformance vectors, and explicit resource limits — all without executable UI code.
- **Milano does not have a C#/.NET engine**, and its public ecosystem is very young. The right adoption model is therefore to **port/vendor the stable Milano 2.1 contract and conformance suite into `Respect.Views`** rather than take a runtime package dependency.
- **Closest mature agent-UI protocol:** **A2UI 1.0**. It has broad multilingual SDK/renderer coverage and stronger momentum, but it is optimized for streaming, model-generated surfaces and does not model Rook's native host capabilities, frame surfaces, media/terminal controls, or module isolation.
- **Best WebView/HTML alignment:** **MCP Apps**, which standardizes sandboxed HTML `ui://` resources, CSP, permissions, auditable JSON-RPC, capability negotiation, and text fallback. It is a complement for embedded web content, not a neutral native-widget model.
- **No surveyed standard covers** binary RGBA `FrameSurface` + input + audio, content-addressed assets, or third-party module isolation. Those must remain neutral Rook host capabilities/widgets defined outside the core document contract.
- **Reject as the core:** DivKit, Adaptive Cards, JSON Forms, Beagle, Lona, Qt/QML, Slint, hypermedia formats, and platform-specific agent UI SDKs. Borrow specific patterns where useful.

---

# 1. Shortlist table

## A. Full-view-model / server-driven / generative UI

| Candidate | Scope | License | Status / current version | Renderers / .NET | Extension, capability, security model | Verdict |
|---|---|---|---|---|---|---|
| **Milano SDK + Specs** | Full document-driven UI: component vocabulary, properties, events, typed state/context, expressions, actions, host functions, lists/conditionals | Engines **Apache-2.0**; specifications **CC BY 4.0** | **Stable**: contract **2.1** (2026-08-31); SDK **v2.2.0** (2026-11-05); active but young/small public repo | SwiftUI, Compose Multiplatform/JVM desktop, React & React Native/TS. **No C#/.NET engine** | Consumer-defined vocabulary; renderer registry; typed custom actions with `result`/`failure`; per-surface action allowlist; unknown-type `skip`/`fail`/`placeholder`; limits and total validation; no executable UI code | **Adopt contract; port engine** |
| **A2UI** | Full agent-generated UI surfaces with semantic components, forms, lists, actions, functions, streaming updates | **Apache-2.0** | Spec **v1.0** current (created 2026-06-08, updated 2026-12-15); active (~19.9k stars); npm core 0.18.0 | React, Lit, Angular, Flutter, SwiftUI, Jetpack Compose; TS/Python/Dart/Swift/Kotlin core SDKs. **No official C#/.NET** | Catalog contract (`supportedCatalogIds`, inline catalogs); local/agent function RPC; optional/action boundaries; schema validation; regex safety; extensions namespace; no HTML/JS in core documents | **Align / optional agent adapter** |
| **DivKit** | Full SDUI layout model: div elements, variables, expressions, triggers, state transitions, network patches, actions | **Apache-2.0** | **33.15.0** (2026-12-08); active (Yandex) | Android, iOS, Web only. **No .NET/Avalonia/desktop renderer** | Custom action handler with arbitrary payload; expressions/variables; no typed capability grants or host-capability negotiation found; low-level layout/visual model | **Reject as core; inspiration only** |
| **json-render** | Generative UI specs constrained to a component catalog, streaming, actions/events, codegen | **Apache-2.0** | `@json-render/core` **0.24.0**; active (~20.1k stars) | React, Vue, Svelte, Solid, React Native, Next, Ink, chat/email/PDF renderers. **No C#/.NET** | Zod catalog + renderer registry; component props/slots/events; A2UI adapter; no built-in host capability negotiation or content-addressed assets | **Inspiration only** |
| **OpenUI** | Compact streaming UI language plus component-library-driven prompt generation; chat/platform messages | **MIT** | `@openuidev/react-lang` **1.3.1**; active (~24.3k stars) | React, Vue, Svelte, Angular, SwiftUI, Compose, chat channels. **No C#/.NET** | Component library + renderer-level functions/actions; framework-specific adapters; not JSON-first; no host capability model | **Inspiration only** |
| **Stac** | Flutter server-driven UI from JSON; forms, widgets, navigation, network actions | **MIT** | `stac` **1.6.0**; active | Flutter only (mobile/web/desktop via Flutter). **No C#/.NET** | Dart widget catalog, custom widgets, network/actions; no cross-toolkit capability contract | **Reject as core** |
| **Beagle** | Android/iOS/Web SDUI with backend-defined screens and actions | **Apache-2.0** | **Archived 2025-04-17** | Android, iOS, Web (archived) | Historical widget/action model; no active maintenance | **Reject** |
| **Lona** | Design-system component files compiled to Swift/React code | **MIT** | **Developer Preview**, explicitly unsupported by Airbnb | Codegen targets Swift/React; not a runtime UI renderer | Not remote-runtime/declarative-UI schema; design-system code generation | **Reject** |

## B. Forms/cards, embedded HTML, agent protocols, declarative toolkits, hypermedia

| Candidate | Scope | License | Status / current version | .NET / Avalonia | Capability / security model | Verdict |
|---|---|---|---|---|---|---|
| **JSON Forms** | JSON Schema + UI schema forms, validation, rules, custom controls | **MIT** | **v3.9.0** (2026-12-07); active; npm core 3.9.0 | React, Angular, Vue only. **No .NET** | Form validation/layout rules; no action dispatch, host capabilities, app surfaces, or media/WebView | **Reject as core** |
| **Adaptive Cards** | Cards/forms, inputs, actions, refresh, responsive layout | **MIT** source; **Microsoft EULA on NuGet binaries** | JS SDK **3.0.6** (2026-04-07); .NET object model **3.1.0** (2023-09-26); WinUI3 renderer **2.2.4-beta** (2026-01-07) | .NET object model, WinUI3 beta, legacy WPF/HTML. **No Avalonia** | Host config/actions with `fallback`; card/notification scope, not full app surface; binary licensing constraint | **Reject as core; borrow fallback pattern** |
| **MCP Apps** | Embedded HTML/JS apps in MCP hosts (`ui://` resources, `text/html;profile=mcp-app`) | Spec/new code **Apache-2.0**; MIT→Apache transition; docs CC BY 4.0; npm metadata still MIT | Stable extension **2026-01-26**; active; broad host support | Host WebView/iframe required; C# MCP SDK has **experimental** Apps server extension with source-gen/AOT support; no native renderer | Capability negotiation (`io.modelcontextprotocol/ui`), sandboxed iframe, CSP, permissions policy, auditable JSON-RPC, predeclared resource review, text fallback | **Complement for WebView only** |
| **MCP-UI** | Pre-standard HTML/UI resource protocol and SDKs | **Apache-2.0** | `@mcp-ui/client` **7.1.1**; now implements MCP Apps | TS/React client; server SDKs TS/Python/Ruby | Superseded in practice by MCP Apps; HTML/iframe model only | **Use only via MCP Apps** |
| **AG-UI** | Event protocol between agents and frontends: runs, text deltas, state deltas, tools, interrupts | **MIT** | **1.0**; first-class **.NET SDK** announced 2026-09-25 | .NET client/server SDK; framework-agnostic | No widget/component model; transport/event protocol; complements A2UI | **Optional transport only** |
| **OpenAI Apps SDK** | ChatGPT plugin/app UI resources, currently standards-first on MCP Apps plus `window.openai` extras | OpenAI app-developer terms; platform-specific | Active; terms updated 2026-09-28 | Web/iframe only; no native UI schema | `window.openai` host extensions are ChatGPT-specific; platform lock-in | **Reject as core; align on MCP Apps** |
| **Qt Quick / QML** | Declarative UI language with JS, QML components, C++/C# bridges | **LGPLv3/GPLv3/commercial**; some modules GPLv3-only | Qt 6.12 docs; **Qt Bridge for C# Technology Preview** (announced 2026-10-27, beta) | C# bridge exists as early technical preview; not Avalonia | QML is executable UI code; Qt explicitly states QML has no privacy domains and assumes trusted code | **Reject for untrusted UI** |
| **Slint** | Compiled declarative `.slint` UI toolkit | **GPLv3 / royalty-free / commercial**; not OSI-permissive | Active; .NET binding PR **open** (2026-11-17), not merged | Bindings still in review | Compiled declarative source, not a runtime JSON schema or capability boundary | **Reject as neutral model** |
| **Uno Platform** | C#/XAML cross-platform .NET UI toolkit | **Apache-2.0** | Active (~10.1k stars) | Full C#/.NET desktop/web/mobile toolkit | GUI toolkit, not a neutral external document schema | **Toolkit alternative only** |
| **Flutter** | Dart UI toolkit; renderer for A2UI/OpenUI | **BSD-3-Clause** | Active | Flutter/Dart; no C#/.NET | Toolkit, not a neutral model; renderer implementations exist | **Reject as neutral model** |
| **HAL-FORMS / Siren / Hydra** | Hypermedia actions, forms, links, API affordances | MIT repos/specs; W3C/community status | Community drafts / inactive; Hydra CG **closed 2026-05-21**; Siren says work in progress | No native UI toolkit renderer | Actions/API transitions only; no widget tree, layout, data binding, or capability system | **Reject; optional action vocabulary inspiration** |

---

# 2. Deep dive: closest matches

## 2.1 Milano 2.1 — closest architectural match

Milano is a **client-only, design-system-agnostic Document-Driven UI contract**. Documents declare structure and behavior; the consuming application owns the component vocabulary and renders every pixel. It does not prescribe a network transport, server, deployment, or visual design system. ([Milano specs](https://github.com/get-milano/specs), [SDK overview](https://get-milano.dev/sdk/))

### Contract and API shape

Milano has seven normative stable specifications under contract 2.1:

- Foundations and versioning
- Document model
- Vocabulary schema
- Expression language
- State and actions
- Runtime API
- Conformance suite

A vocabulary is a machine-readable artifact defining component types, typed properties/events, custom actions, and host functions. A document references only names from that vocabulary and carries no data values; values come from host-injected context/state. ([Vocabulary spec](https://raw.githubusercontent.com/get-milano/specs/main/02-vocabulary-schema.md), [Document model](https://raw.githubusercontent.com/get-milano/specs/main/01-document-model.md))

Illustrative vocabulary in the documented format:

```json
{
  "milano": "2.1.0",
  "name": "items-ui",
  "version": "1.0.0",
  "components": {
    "Card": {
      "properties": { "title": "string" },
      "children": true
    },
    "TextField": {
      "properties": { "label": "string", "value": "string" },
      "events": { "change": "string" }
    },
    "Button": {
      "properties": { "label": "string", "enabled": "bool" },
      "events": { "tap": null }
    }
  },
  "actions": {
    "queryItems": {
      "parameters": { "filter": "string?" },
      "result": {
        "array": {
          "record": { "id": "string", "name": "string" }
        }
      },
      "failure": { "enum": ["offline", "denied"] }
    }
  }
}
```

Illustrative document using the documented `$expr`, `$set`, typed action result/failure, and expression wrappers:

```json
{
  "version": "2.1.0",
  "vocabulary": { "name": "items-ui", "min": "1.0.0" },
  "state": {
    "filter": "string",
    "status": { "enum": ["idle", "loading", "ready", "failed"] },
    "items": {
      "array": {
        "record": { "id": "string", "name": "string" }
      }
    }
  },
  "root": {
    "type": "Card",
    "id": "root",
    "properties": { "title": "Items" },
    "children": [
      {
        "type": "TextField",
        "id": "filter",
        "properties": {
          "label": "Filter",
          "value": { "$expr": "state.filter" }
        },
        "on": {
          "change": [
            { "action": "$set", "key": "filter", "value": { "$expr": "event" } }
          ]
        }
      },
      {
        "type": "Button",
        "id": "refresh",
        "properties": {
          "label": "Refresh",
          "enabled": { "$expr": "state.status != 'loading'" }
        },
        "on": {
          "tap": [
            { "action": "$set", "key": "status", "value": "loading" },
            {
              "action": "queryItems",
              "filter": { "$expr": "state.filter" },
              "onSuccess": [
                { "action": "$set", "key": "items", "value": { "$expr": "result" } },
                { "action": "$set", "key": "status", "value": "ready" }
              ],
              "onFailure": [
                { "action": "$set", "key": "status", "value": "failed" }
              ]
            }
          ]
        }
      }
    ]
  }
}
```

That example is illustrative, not copied verbatim; the rules are from the Milano specs and docs. ([Writing documents](https://get-milano.dev/sdk/documents.html), [Worked examples](https://raw.githubusercontent.com/get-milano/specs/main/examples.md))

### What Milano expresses well

- **Toolkit neutrality:** Milano ships zero components. The consumer vocabulary *is* the semantic widget set; renderers map node types to host-native views. This directly matches a toolkit-neutral `Respect.Views` core.
- **Typed action/query boundary:** Custom actions have typed parameters, an optional typed `result`, an optional typed `failure`, and asynchronous `onSuccess`/`onFailure` handling. Host functions are declared, typed, pure computations. This maps cleanly to Rook operations/queries and typed host adapters.
- **Strong validation gate:** Documents are validated before a view exists; both branches of `$if` and all `$switch` cases are validated; unknown properties on `strict` components fail; enum membership and expression types are checked. Validation/reporting order is specified and conformance-tested.
- **No embedded code:** Expressions are a typed expression language over declared roots (`state`, `context`, `event`, `result`, `failure`); documents cannot invoke host APIs except declared actions/functions.
- **Explicit failure/fallback behavior:** Unknown component types have per-engine/per-view policies: `skip`, `fail`, or `placeholder`. Build is all-or-nothing and replacement is atomic. This gives a concrete fallback mechanism for older/newer modules.
- **Capability narrowing:** A builder can allowlist custom actions per surface and override action/function signatures. A document binding an ungranted action fails the gate (`action-capability`).
- **Resource limits:** Defaults are encoded in the spec: tree depth 32, 10,000 nodes, 1 MiB document, 1,024-scalar expressions, 65,536 value size, with configurable limits and runtime rejection of oversized context/state updates. ([Guardrails](https://get-milano.dev/sdk/guardrails.html))
- **Deterministic runtime and observability:** FIFO dispatch, ordered mutations, duplicate-completion guards, document replacement atomicity, occurrence reporting, and user-interaction analytics are specified.
- **Permissive licensing:** Engines are Apache-2.0; specifications are CC BY 4.0. The SDK has a NOTICE file and attribution requirements.

### Gaps for Rook

1. **No C#/.NET engine or C# binding generator.** Existing engines are SwiftUI, Compose/JVM, and React/TypeScript. Current generators emit Swift, Kotlin, and TypeScript only. A C# implementation would be a port, using the conformance vectors as the oracle.
2. **No host-capability negotiation protocol.** Milano has version/vocabulary requirements, unknown-type policy, and per-surface action grants, but no handshake for “this host supports WebView / notifications / file picker / audio / terminal / frame surface” or per-module capability declarations.
3. **No WebView, frame-surface, media-control, or terminal vocabulary.** The vocabulary mechanism can express these component types, but the contract does not define their semantics or security boundary.
4. **No content-addressed asset model.** Image/media properties are ordinary typed properties/URLs; hashing, asset size limits, integrity verification, caching, and offline delivery are left to the host.
5. **No module/package identity or trust isolation.** Milano assumes the renderer is trusted host code. It prevents documents from executing code, but it does not define signed modules, process isolation, or extension loading.
6. **Young ecosystem and single-author footprint.** Public repository shows 0 stars/0 forks and `AUTHORS` lists one author; SDK 2.2.0 is recent (2026-11-05). The spec and conformance suite are usable independently, but tooling support and community review are limited.
7. **No built-in widget semantics to copy.** For Rook, a neutral built-in vocabulary would still need to be designed (sections, cards, tables, forms, tabs, progress, log, text, media, WebView, FrameSurface).
8. **Attribution obligations.** Adopting the spec requires CC BY 4.0 attribution; using or porting Apache-2.0 code/spec tooling requires preserving the license/NOTICE and stating modifications.

**Assessment:** Milano is the strongest fit for the *semantic layer* of `Respect.Views`, provided Rook accepts ownership of a C# port and explicitly adds host capabilities, assets, and surface widgets in a separate neutral layer.

---

## 2.2 A2UI 1.0 — closest mature agent/UI protocol

A2UI is an open JSON streaming protocol for agent-generated native surfaces. Its stated principles are data-not-code UI, schema validation, no arbitrary executable code, no HTML required, and rendering through the host app's native widgets. ([A2UI README](https://github.com/a2ui-project/A2UI), [v1.0 spec](https://a2ui.org/specification/v1.0-a2ui/), [Overview](https://a2ui.org/concepts/overview/))

### Contract and API shape

A2UI v1.0 uses transport-agnostic JSON messages:

- Agent → renderer: `createSurface`, `updateComponents`, `updateDataModel`, `deleteSurface`, `callRendererFunction`, `agentFunctionResponse`
- Renderer → agent: `action`, `callAgentFunction`, `rendererFunctionResponse`, `error`

Core examples from the spec/docs:

```json
{
  "id": "emailInput",
  "component": "TextField",
  "label": "Guest Email",
  "value": { "@path": "/reservation/guestEmail" }
}
```

```json
{
  "id": "confirm_button",
  "component": "Button",
  "child": "confirm_label",
  "action": {
    "event": {
      "name": "confirmReservation",
      "context": {
        "flightNumber": "UA-402",
        "seat": { "@path": "/selection/seatNumber" }
      }
    }
  }
}
```

Components are stored in a flat adjacency list (`components` array), data bindings use RFC 6901 JSON Pointers, input components establish local two-way binding, and catalogs define allowed components/functions/instructions. Renderer capabilities advertise `supportedCatalogIds`, optional `inlineCatalogs`, and catalog-level function declarations; v1.0 adds per-component `@catalogId` mixing and bidirectional function RPCs. ([Data binding](https://a2ui.org/concepts/data-binding/), [Catalogs](https://a2ui.org/concepts/catalogs/), [Actions/functions](https://a2ui.org/concepts/actions-and-functions/))

The Basic Catalog has 18 components: **Text, Image, Icon, Video, AudioPlayer, Row, Column, List, Card, Tabs, Modal, Divider, Button, CheckBox, TextField, DateTimeInput, ChoicePicker, Slider**, plus validation/formatting functions. It is not a complete app-surface catalog: there is no basic **Table, Progress, Log, WebView, FrameSurface, terminal, or file picker** component. ([Basic catalog](https://a2ui.org/specification/v1.0-basic-catalog-implementation-guide/))

### What A2UI expresses well

- **Broad native renderer ecosystem:** React, Lit, Angular, Flutter, SwiftUI, and Jetpack Compose renderers are official; the project lists additional desktop/mobile/terminal/community renderers. This is the strongest demonstrated cross-toolkit native renderer network surveyed. ([SDKs](https://a2ui.org/concepts/sdks/), [Community projects](https://a2ui.org/ecosystem/renderers/))
- **Agent-oriented streaming and data binding:** Progressive component/data updates, inline data model, relative/absolute JSON Pointer scopes, two-way inputs, and agent-readable action context are well specified.
- **Catalog as trust boundary:** Agents only produce component/function names known to the renderer; no raw HTML/CSS/JS is required. Functions declare typed argument/return schemas and caller/activation restrictions; the spec defines function fallback routing and async pending states. ([Actions/functions](https://a2ui.org/concepts/actions-and-functions/))
- **Safety details:** The v1.0 spec defines a safe regex dialect and static safety checks, input-length/progressive-rendering behavior, max traversal depth/expression nesting defaults, and explicit validation/error codes.
- **Conformance suite:** The repository includes YAML-based conformance suites and a schema for test vectors; SDK docs explicitly describe implementing a new language against them. ([Conformance README](https://github.com/a2ui-project/a2ui/blob/main/conformance/README.md))
- **Extensions facility:** Namespaced metadata extensions at catalog/surface/component/action scopes, with reserved `a2ui_` prefix and third-party prefixes, avoid breaking strict schema validation. ([v1.0 capabilities/extensions](https://a2ui.org/specification/v1.0-a2ui/))
- **Permissive license and active project:** Apache-2.0; significant public activity (~19.9k stars on the repository at review).

### Gaps for Rook

1. **No official C#/.NET core SDK or renderer.** Official SDKs are TypeScript, Python, Dart, Swift, and Kotlin; Avalonia/.NET is absent. A C# implementation would be possible using the schemas and conformance YAML, but it is not currently upstream.
2. **No general host-capability negotiation.** `supportedCatalogIds` and `inlineCatalogs` negotiate schema/catalog support, not capabilities such as file picker, notifications, terminal, media playback, WebView, or native frame surfaces.
3. **No FrameSurface/audio-input/WebView contract.** `AudioPlayer` and `Video` are URL media components; there is no RGBA frame/input stream, terminal, or sandboxed application surface model in the Basic Catalog. Custom catalogs can introduce component names, but not their security semantics.
4. **Table/progress/log/documentation widgets are not basic components.** Rook would need a custom catalog regardless, so Milano's vocabulary-only approach is not worse here.
5. **Less statically typed host integration than Milano.** A2UI uses JSON Schema/catalog declarations and runtime dynamic values; it does not provide Milano-style generated native enum/result/failure types and per-surface action allowlisting as a first-class contract.
6. **Resource limits are partial.** The spec has recursion/expression-depth limits, regex safety, and input bounds, but I did not find a published spec-level node-count/document-size/value-size limit table comparable to Milano's.
7. **No asset integrity/module isolation.** A2UI content is data, but the protocol does not define content-addressed assets, signed module packages, or process isolation. Asset references are URLs/bindings.
8. **Version/adoption skew:** Protocol v1.0 is current, but official package versioning is not uniform (for example npm `@a2ui/web_core` currently reports 0.18.0; Compose/Kotlin docs list v0.9.1 while some other renderers list v1.0). The repository also lists sandboxing/frame-catalog helpers as not yet published.
9. **Agent-streaming orientation:** A2UI is designed around model-generated surfaces and transport messages. Rook's primary need is a local, toolkit-neutral presentation contract for modules and host UI; A2UI is a natural optional adapter for remote/agent-generated surfaces, not necessarily the core local document format.

**Assessment:** A2UI is the strongest *interoperability and agent-surface* standard, not the best complete match for Rook's typed native host model. It is worth supporting as an optional profile/adapter, especially if remote agents will generate Rook UI.

---

## 2.3 MCP Apps — best complement for WebView/HTML surfaces

MCP Apps is the first official MCP extension, stable as of **2026-01-26**. It standardizes `ui://` resources served as `text/html;profile=mcp-app`, associated with tools via `_meta.ui.resourceUri`. The host renders them in sandboxed iframes and communicates through MCP JSON-RPC over `postMessage`. ([Specification](https://github.com/modelcontextprotocol/ext-apps/blob/main/specification/2026-01-26/apps.mdx), [Announcement](https://blog.modelcontextprotocol.io/posts/2026-01-26-mcp-apps/))

Its strongest reusable patterns for Rook:

- **Capability negotiation:** Clients advertise `io.modelcontextprotocol/ui` with supported MIME types; servers check capability and provide text-only fallback tools (`getUiCapability` example).
- **CSP/default-deny:** If `ui.csp` is omitted, the host uses a restrictive default (`default-src 'none'`, no external connect, restricted scripts/styles/media). Hosts must not permit undeclared domains.
- **Permissions policy:** Resource metadata declares optional camera, microphone, geolocation, or clipboard permissions; hosts map these to iframe `allow`.
- **Sandboxing:** Predeclared resources, sandboxed iframe/outer-proxy double-iframe pattern, auditable JSON-RPC, and user consent for sensitive UI-initiated actions are specified.
- **Display modes and host context:** `inline`, `fullscreen`, `pip`; CSS theme variables; size and host-context notifications.
- **Explicit limits gap:** The spec states hosts should implement resource-consumption limits; it does not define a complete native-widget/resource-limit table.

MCP Apps does **not** solve Rook's semantic-widget or binary-frame needs: its only MVP content type is executable HTML/JavaScript in an iframe. It is also not a native `.NET` renderer; the MCP C# SDK exposes an **experimental** `ModelContextProtocol.Extensions.Apps` server-side package with source-generated serialization and AOT support. ([MCP C# SDK apps docs](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/apps/apps.md))

License note: `ext-apps` is in an MIT→Apache-2.0 transition. The specification says new code/spec contributions are Apache-2.0, old MIT contributions remain MIT, and documentation (excluding specifications) is CC BY 4.0; npm metadata for `ext-apps` 2.2.0 still says MIT. Verify per-file licensing before copying code. ([ext-apps LICENSE](https://raw.githubusercontent.com/modelcontextprotocol/ext-apps/main/LICENSE))

---

# 3. Recommendation

## Adopt the Milano 2.1 contract, port it into `Respect.Views`, and extend outside the core

I recommend **adopting Milano 2.1 as the semantic document contract** for `Respect.Views`, implemented as a C#/.NET 10 engine owned by Rook, rather than adopting A2UI/DivKit/Adaptive Cards wholesale.

The practical form:

1. **Vendor the normative Milano 2.1 specs and conformance vectors** (with required CC BY 4.0 and Apache-2.0 notices) as the compatibility target.
2. **Implement the document gate, expression evaluator, state/action dispatcher, and runtime API in C#** under a neutral namespace such as `Respect.Views.Documents`. Use `System.Text.Json` source generation or equivalent AOT-safe JSON codecs; generated JSON Schema can support tooling.
3. **Define a neutral built-in vocabulary/profile** with generic semantic widget names and types — sections/containers, cards, text, table, form controls, tabs, progress, log, media, WebView, frame surface, actions. Keep Rook-specific names and capabilities out of this library.
4. **Keep transport, module permissions, and asset delivery outside the document contract** in a host session handshake.

Why not simply adopt A2UI as the core? A2UI is broader and better maintained for agent-generated streaming UI, but it lacks typed per-surface action grants/results/failures, full-app resource limits, native frame/media capability definitions, C# support, and the direct document-driven local-module model. A2UI is better treated as an optional external profile.

## Mapping Rook requirements to the proposed architecture

| Rook requirement | Where it lives | Recommended mechanism |
|---|---|---|
| Toolkit-neutral semantic widgets | `Respect.Views` core | Milano component vocabulary contract; neutral built-in vocabulary; renderer registry supplied by host/toolkit |
| Actions/queries bound to typed operations | Core + Rook host adapter | Milano custom actions (`parameters`, `result`, `failure`, `onSuccess`/`onFailure`) and pure host functions; host maps names to typed C# operations/queries |
| Versioned declarative model | Core | Milano `version` + vocabulary `milano`/`version`/`min`; contract-feature gating; atomic document replacement |
| Fallback/capability negotiation | Neutral host layer outside document | Host capability manifest + per-module/surface grants; reuse Milano's unknown-type policies (`skip`/`fail`/`placeholder`) for rendering fallback |
| Content-addressed assets | Neutral asset layer | `AssetRef` with digest, media type, byte length; verify before resolving into renderer properties; only allow network fetch under explicit host/network capability |
| WebView | WebView capability + neutral widget | Adopt MCP Apps patterns for resource declaration, CSP/default-deny, permissions, sandbox, auditable bridge, text fallback; optionally accept MCP Apps as an external HTML surface |
| FrameSurface (RGBA frames/input/audio) | New neutral capability/widget | Custom `FrameSurface` widget plus typed host frame/input/audio capability; no surveyed UI schema covers it |
| Media playback, file picker, notifications, terminal | Neutral widget + host capability | Semantic widgets/actions whose host handlers enforce capability grants; renderers never touch OS APIs directly |
| Third-party/sandboxed modules never load UI assemblies in host | Rook module/host boundary | Modules exchange documents/actions only; no renderer or UI assembly loading from third parties; first-party toolkit renderers registered via host-extension SPI |
| Secure by default | Cross-cutting | Strict schemas, typed expressions, limits, action allowlists, capability grants, asset verification, iframe/CSP isolation for HTML; validate action values in handlers (Milano explicitly warns handlers are the last capability check) |
| Source-gen JSON/AOT/trimming friendly | C# implementation | Source-generated JSON metadata; avoid reflection-based dynamic binding; keep the engine toolkit-independent |
| Permissive license | Legal | Apache-2.0 engines/conformance vectors; CC BY 4.0 spec attribution; do not copy GPL/commercial-only toolkit code |

## Concrete standards to align with

- **Milano 2.1:** adopt the semantic contract and validation/runtime semantics; port rather than reference an unavailable C# runtime.
- **MCP Apps:** align WebView resource metadata, CSP, permissions, capability negotiation, sandboxing, and text fallback. Do not use as the native widget model.
- **A2UI 1.0:** provide an optional adapter or compatible external surface profile if remote/agent-generated UI becomes a requirement. Its catalog and conformance approach is useful, but it should not dictate Rook's typed local host operations.
- **AG-UI:** optional transport/event layer for agent streams; not a view schema.
- **MCP C# SDK Apps extension:** consider for an MCP-facing adapter, but note it is server-side and experimental.

## What not to adopt

- **DivKit:** mobile/web-only, style/layout-heavy, no .NET desktop renderer, no capability-grant model.
- **JSON Forms:** forms only, JS web renderer only, no actions/capabilities.
- **Adaptive Cards:** card/notification scope, mature but not full app surfaces; binary NuGet packages have Microsoft EULA terms; no Avalonia renderer.
- **Beagle/Lona:** archived or developer-preview codegen; not viable neutral core.
- **Qt/QML, Slint:** not permissive and/or executable/compiled UI code with weaker trust isolation; C# bridges are early preview or unmerged.
- **HAL-FORMS/Siren/Hydra:** stale or closed community efforts; actions/API metadata only, no widget model.
- **OpenAI Apps SDK:** useful compatibility target only through MCP Apps; `window.openai` is platform-specific.
- **Uno/Flutter:** viable GUI toolkits, not neutral external presentation contracts.

## Content-addressed assets and FrameSurface are necessarily Rook-neutral extensions

No surveyed standard mandates content-addressed asset references or hash verification. MCP Apps suggests host-side hashing/review of predeclared resources, but that is a host policy, not an asset format. Rook should define a digest-addressed asset reference and host verification path.

Likewise, no surveyed declarative UI schema covers an RGBA frame surface with synchronized input and audio. **RFB (RFC 6143)** defines remote framebuffer rectangles and keyboard/pointer input for VNC, but it is a framebuffer transport, not a UI schema, and does not cover audio; WebRTC can transport media/input but likewise is not a semantic widget contract. ([RFC 6143](https://www.rfc-editor.org/rfc/rfc6143)) A neutral `FrameSurface` component with an explicit host capability/stream contract is therefore required.

---

# 4. Primary sources, status, and legal constraints

All accessed 2026-12-17.

### Milano

- Specifications repository, normative docs, versioning/conformance: <https://github.com/get-milano/specs> — **CC BY 4.0**; stable contract 2.1, repository release 2.1.0 (2026-08-31).
- SDK repository and license: <https://github.com/get-milano/sdk> — **Apache-2.0**, copyright 2026 Ezequiel (Kimi) Aceto; `AUTHORS` lists one author; public repo shows very small adoption footprint.
- Releases: <https://github.com/get-milano/sdk/releases> — v2.2.0 (2026-11-05), v2.1.0 (2026-08-31), v2.0.0 (2026-08-28).
- Normative specs: [document model](https://raw.githubusercontent.com/get-milano/specs/main/01-document-model.md), [vocabulary](https://raw.githubusercontent.com/get-milano/specs/main/02-vocabulary-schema.md), [state/actions](https://raw.githubusercontent.com/get-milano/specs/main/04-state-and-actions.md), [runtime API](https://raw.githubusercontent.com/get-milano/specs/main/06-runtime-api.md).
- Guardrails/limits: <https://get-milano.dev/sdk/guardrails.html>; bridge docs: <https://get-milano.dev/sdk/bridge.html>; worked examples: <https://github.com/get-milano/specs/blob/main/examples.md>.

### A2UI

- Repository: <https://github.com/a2ui-project/a2ui> — **Apache-2.0**; active, ~19.9k stars.
- v1.0 specification: <https://a2ui.org/specification/v1.0-a2ui/> — created 2026-06-08, last updated 2026-12-15.
- Catalogs: <https://a2ui.org/concepts/catalogs/>; actions/functions: <https://a2ui.org/concepts/actions-and-functions/>; data binding: <https://a2ui.org/concepts/data-binding/>; SDKs: <https://a2ui.org/concepts/sdks/>; community renderers: <https://a2ui.org/ecosystem/renderers/>.
- npm core metadata: <https://www.npmjs.com/package/@a2ui/web_core> — latest 0.18.0, Apache-2.0.
- Conformance suite: <https://github.com/a2ui-project/a2ui/blob/main/conformance/README.md>.
- Origin announcement: <https://developers.googleblog.com/introducing-a2ui-an-open-project-for-agent-driven-interfaces/>.

### MCP Apps / MCP-UI / OpenAI

- MCP Apps specification: <https://github.com/modelcontextprotocol/ext-apps/blob/main/specification/2026-01-26/apps.mdx> — Stable, 2026-01-26; HTML-only MVP.
- Launch announcement: <https://blog.modelcontextprotocol.io/posts/2026-01-26-mcp-apps/> — 2026-01-26.
- Repository: <https://github.com/modelcontextprotocol/ext-apps>; npm metadata: `@modelcontextprotocol/ext-apps` 2.2.0; **license transition**: <https://raw.githubusercontent.com/modelcontextprotocol/ext-apps/main/LICENSE>.
- MCP C# SDK Apps docs: <https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/apps/apps.md> — experimental (`MCPEXP003`), server-side extension.
- MCP-UI: <https://mcpui.dev/about> — **Apache-2.0**; npm `@mcp-ui/client` 7.1.1; states it implements MCP Apps.
- OpenAI Apps SDK/UI: <https://developers.openai.com/plugins/build/chatgpt-ui> — says new UI should start with MCP Apps; `window.openai` is ChatGPT compatibility extensions.
- OpenAI App Developer Terms: <https://openai.com/policies/developer-apps-terms/> — updated 2026-09-28; platform-specific contractual terms.

### Server-driven/generative UI and forms/cards

- **DivKit:** <https://github.com/divkit/divkit> — Apache-2.0; release **33.15.0** (2026-12-08): <https://github.com/divkit/divkit/releases/tag/33.15.0>; FAQ/platforms: <https://divkit.tech/docs/en/concepts/faq>; custom action docs: <https://divkit.tech/docs/en/concepts/divs/2/div-action-custom>.
- **JSON Forms:** <https://github.com/eclipsesource/jsonforms> — MIT; v3.9.0 (2026-12-07): <https://github.com/eclipsesource/jsonforms/releases/tag/v3.9.0>; architecture/form scope: <https://jsonforms.io/docs/architecture>; license: <https://raw.githubusercontent.com/eclipsesource/jsonforms/master/LICENSE>.
- **Adaptive Cards:** <https://github.com/microsoft/AdaptiveCards> — source MIT; binary NuGet EULA notice in README. Release page shows JS 3.0.6 (2026-04-07): <https://github.com/microsoft/AdaptiveCards/releases/tag/adaptivecards%403.0.6>. NuGet object model 3.1.0 (2023-09-26): <https://www.nuget.org/packages/AdaptiveCards>; WinUI3 renderer 2.2.4-beta (2026-01-07): <https://www.nuget.org/packages/AdaptiveCards.Rendering.WinUI3/2.2.4-beta>; universal actions/refresh: <https://learn.microsoft.com/en-us/adaptive-cards/authoring-cards/universal-action-model>.
- **Beagle:** <https://github.com/zup-archive/beagle-android> — Apache-2.0; archived 2025-04-17.
- **Lona:** <https://github.com/Lona/Lona> — MIT; Developer Preview, explicitly unsupported by Airbnb; codegen.
- **json-render:** <https://github.com/vercel-labs/json-render> — Apache-2.0; npm core 0.24.0: <https://www.npmjs.com/package/@json-render/core>.
- **OpenUI:** <https://github.com/thesysdev/openui> — MIT; npm `@openuidev/react-lang` 1.3.1.
- **Stac:** <https://github.com/StacDev/stac> — MIT; pub `stac` 1.6.0: <https://pub.dev/packages/stac>.

### Agent/event protocols and toolkits

- **AG-UI:** <https://github.com/ag-ui-protocol/ag-ui> — MIT; v1.0; first-class .NET SDK announcement 2026-09-25: <https://devblogs.microsoft.com/dotnet/ag-ui-dotnet-sdk/>.
- **Qt licensing:** <https://doc.qt.io/qt-6/licensing.html> — LGPLv3/GPLv3/commercial; some modules GPLv3-only.
- **QML trust model:** <https://doc.qt.io/QT-6/untrusteddata.html> — Qt states QML assumes trusted application code, has no privacy domains; “any code … can access all data in its scope.”
- **Qt Bridge for C#:** <https://doc.qt.io/qtbridge-csharp/introduction.html> — beta; technology preview announcement dated 2026-10-27: <https://www.qt.io/blog/qt-bridges-technology-preview-rust-csharp>.
- **Slint licensing:** <https://slint.dev/pricing> — GPLv3, royalty-free, commercial options; FAQ: <https://slint.dev/faqs>. .NET binding PR #15019 open 2026-11-17: <https://github.com/slint-ui/slint/pull/15019>.
- **Uno Platform:** <https://github.com/unoplatform/uno> — Apache-2.0.
- **Flutter:** <https://github.com/flutter/flutter> — BSD-3-Clause.
- **Hydra:** W3C Community Group page states it was **closed 2026-05-21**: <https://www.w3.org/groups/cg/hydra/>.
- **Siren:** <https://github.com/kevinswiber/siren> — MIT; README states Siren is still a work in progress.
- **HAL-FORMS:** <https://github.com/RWCBook/hal-forms> — MIT community repository; dynamic forms extension for HAL, not a UI toolkit standard.

**Legal note:** This is an engineering/licensing summary, not legal advice. In particular, Qt/Slint copyleft-commercial terms, Adaptive Cards binary EULA terms, and the MCP Apps MIT→Apache transition should be reviewed by counsel before adoption.