Research date: **2026-12-17**. Scope: .NET/C# desktop and declarative/generative UI libraries, Avalonia ecosystem, runtime XAML, Blazor/WebView shells, and server-driven UI frameworks. No edits or builds were performed.

## Bottom line

No mature, toolkit-neutral C#/.NET 10 library was found that covers a versioned declarative visual model **plus** semantic desktop widgets, actions/queries, host-capability negotiation, secure module boundaries, and content-addressed assets.

The closest options are:

- **A2UI** — the strongest open protocol and .NET ecosystem for JSON-defined, catalog-based UI, but agent/streaming-oriented and with no official .NET/Avalonia renderer. Its best .NET pieces are a headless `A2UI.Core` engine (MIT, AOT/trim verified, active) and the Shiny A2UI implementation (MAUI/Blazor only, current packages target .NET 11).
- **OpenUISharp** — the closest native **.NET 10 + Avalonia 12** declarative renderer, but it implements the OpenUI Lang text format rather than a JSON `ViewDocument`, is **v0.1.1 published 2026-12-15**, has 0 GitHub stars/41 commits, and has no capability negotiation, FrameSurface, terminal, or asset-addressing layer.

**Recommendation:** keep a small neutral `Respect.Views` model after a validation spike, borrowing specific designs from A2UI and OpenUISharp rather than adopting either wholesale. If Rook later needs A2UI wire compatibility, wrap `A2UI.Core` behind an adapter instead of building an A2UI protocol engine.

---

## 1. Shortlist

### Declarative, schema-driven, and generative UI

| Candidate / project | What it actually provides | License and maturity / maintenance | .NET 10 + Avalonia fit | Capabilities, extension, security | Verdict |
|---|---|---|---|---|---|
| **A2UI v1.0** — `a2ui-project/a2ui` ([repo](https://github.com/a2ui-project/a2ui), [spec](https://a2ui.org/specification/v1.0-a2ui/)) | Open JSON protocol: surfaces, flat component registry, data model + `@path`/`@call` bindings, actions, renderer/agent functions, catalogs, capability metadata. Official renderers: Lit, React, Angular, Flutter, SwiftUI, Jetpack Compose. | **Apache-2.0**. v1.0 created 2026-06-08, updated 2026-12-15; repo 19.9k stars, 2,182 commits, active. | Toolkit-neutral protocol; no official .NET or Avalonia renderer. JSON schemas are codegen/AOT-friendly in principle. | Catalog allowlists, strict schemas (`additionalProperties:false`), user-activation checks, UAX #31 IDs. Capability exchange is only catalogs/inline catalogs; no per-node fallback, queries, content-addressed assets, or desktop host capabilities. | **Inspiration / optional wire protocol** |
| **A2UI.Core + A2UI.Agent** — `bolorundurowb/a2ui-dotnet` ([repo](https://github.com/bolorundurowb/a2ui-dotnet), [NuGet](https://www.nuget.org/packages/A2UI.Core)) | Headless A2UI 1.0 engine: wire codec, surface sessions, JSON Pointer data model, bindings, node resolver, catalogs, actions, RPC, limits; agent SDK. No renderer. | **MIT**. `A2UI.Core` 1.0.1 published 2026-12-02; last commit 2026-12-03; 78 commits, 0 stars, single maintainer. Repo reports Native AOT/trimming checks and 1,713 conformance cases. | Targets `net8.0`, usable from .NET 10; no third-party dependencies. Excellent headless core; no Avalonia UI. | Host-registered catalogs/functions, strict validation, explicit limits (4 MiB messages, 10k components, 50 depth, etc.). Host owns auth, transport, sandboxing, and side effects. | **Partial / wrap only if A2UI wire compatibility is required** |
| **Shiny A2UI** — `Shiny.Controls.AgentUI.Shared` + MAUI/Blazor Agents ([docs](https://shinylib.net/controls/a2ui/), [NuGet](https://www.nuget.org/packages/Shiny.Maui.Controls.Agents)) | A2UI v1.0 host-neutral engine; native MAUI and Blazor renderers; basic catalog plus Shiny catalog (DataGrid, Gauge, ProgressBar, DateRangePicker, etc.); source-generated custom components. | **MIT**. 3.1.6 published 2026-12-15 (`net11.0`); 2.5.0 published 2026-11-15 (`net10.0`). Very active; separate MAUI/Blazor packages. | **No Avalonia.** MAUI has no Linux target; Blazor is web. Current 3.x targets .NET 11; 2.5.x is the .NET 10 line. Best .NET A2UI implementation to study. | `[A2UIComponent]` + `[A2UIProperty]` source generator, catalog and renderer registries. Enforces validation, regex safety, media URL policy, user activation. Custom components are host-compiled code, not module-supplied assemblies. | **Strong reference; partial only for MAUI/Blazor; reject for Avalonia** |
| **Blazejewicz.A2Ui** ([repo](https://github.com/peterblazejewicz/blazejewicz.a2ui)) | .NET 10 core + **Avalonia 12.1.5** renderer for A2UI v0.9/v0.9.1/v1.0; 18 basic controls, catalog registry, multi-catalog resolution, RPC handler. | **Apache-2.0**. Only 6 commits, 1 star; last commit 2026-11-17; **no NuGet package** (`Blazejewicz.A2Ui` returns 0 packages). | Native `net10.0` + Avalonia 12.1.5. Closest Avalonia/A2UI code, but unmaintained and unpublished. | Public `CatalogRegistry.Register` / `ICatalogEntry` / sub-catalogs; UAX #31, cycle checks, media scheme filtering. No WebView, FrameSurface, terminal, queries, assets, or capability negotiation. | **Inspiration/reference only** |
| **Syncfusion A2UI** ([Core NuGet](https://www.nuget.org/packages/Syncfusion.A2UI.Core), [MAUI docs](https://help.syncfusion.com/maui/syncfusion-a2ui/overview)) | `Syncfusion.A2UI.Core`: framework-agnostic port of **A2UI v0.9**. `Syncfusion.Maui.A2UI`: preview MAUI renderer with 74 components (18 basic + 56 Syncfusion adapters). | **Proprietary Syncfusion license**; 36.1.28 published 2026-12-17; docs label it preview/beta; license key needed for controls. | Core targets net8/10/11; renderer is MAUI only, pulls 30+ Syncfusion MAUI packages. No Avalonia/WPF renderer shipped. | Schema validation, catalogs, data binding; vendor-controlled. Older A2UI v0.9 wire format; no host-capability or asset model. | **Reject** |
| **A2UI.Blazor** — `23min/a2ui-blazor` ([repo](https://github.com/23min/a2ui-blazor), [NuGet](https://www.nuget.org/packages/A2UI.Blazor)) | Blazor WASM/Server renderer for A2UI; 16 basic components, component registration, local actions, streaming. | **MIT**. 0.5.0-preview published 2026-02-13; last commit 2026-02-13; 4 stars. Stale. | .NET 10 Blazor only; no desktop/Avalonia. | Component registration in-process; no query/host-capability/asset layer. | **Reject** |
| **OpenUISharp** ([repo](https://github.com/oanlit/OpenUISharp), [NuGet](https://www.nuget.org/packages/OpenUISharp.Avalonia)) | .NET 10 parser/runtime for **OpenUI Lang 1.1** (`OpenUISharp.Lang`, zero UI dependencies) + native **Avalonia 12.2.1** renderer; 3 libraries (52/45/23 components), optional `Avalonia.Controls.WebView` extension for `HtmlView`/`YouTube`. | **MIT**. v0.1.1 published 2026-12-15; 0 stars, 41 commits, 0.1.x. Very new. | Native .NET 10 + Avalonia 12 on Windows/macOS/Linux/Android; visual layer is Avalonia-only. Core Lang package is framework-agnostic. | Host-registered component libraries (`lib.Register`) returning Avalonia controls; sandboxed expression language (no reflection/filesystem/network); `Query`, `Mutation`, custom actions delegated to host callbacks; `@OpenUrl` defaults to HTTP(S). No capability negotiation, FrameSurface, terminal, asset hashing. Optional WebView explicitly warns HTML is untrusted. | **Closest Avalonia-native reference; inspiration only at v0.1.1** |
| **Polhem** ([repo](https://github.com/polhem-dev/polhem), [discussion](https://github.com/AvaloniaUI/Avalonia/discussions/22590)) | Definition-driven form/CRUD framework: `FormSchema` drives layout, database schema, and validation; Avalonia 12 controls plus Blazor heads. | **MIT**. All packages target `net10.0`; README demos recorded with 1.15.0; active in Oct–Nov 2026. | Native .NET 10 + Avalonia 12; tightly coupled to Polhem backend/repository and form/CRUD semantics, not a general visual model. | Form-level validation, permissions, lookup queries; portable expression engine. No host-capability negotiation, FrameSurface, WebView, terminal, or generic widget catalog. | **Inspiration for data-defined Avalonia forms; reject** |
| **Adaptive Cards + Avalonia renderer** ([AdaptiveCards](https://github.com/microsoft/AdaptiveCards), [renderer](https://github.com/tomlm/Iciclecreek.AdaptiveCards.Rendering.Avalonia)) | Card JSON schema with inputs, actions, versioning, **`fallback`/`requires`**; `AdaptiveCards` .NET SDK 3.1.0; Iciclecreek Avalonia renderer supporting schema 1.5. | Source **MIT**, but NuGet binaries are under Microsoft EULA per repo README. `AdaptiveCards` 3.1.0 published 2023-09-26 (net6 only); Avalonia renderer 1.0.4 published 2024-08-02 (968 downloads, net8, Avalonia 11.1.1). Main card repo active in 2026, but .NET renderer is stale. | Card/chat surfaces only; no app model; no net10/Avalonia 12 package. Renderer depends on `Avalonia.Markup.Xaml.Loader`. | Best available **fallback/requires/version** precedent. No WebView, FrameSurface, terminal, queries, content-addressed assets, or capability broker. | **Inspiration only; reject** |
| **JSON Forms and .NET Blazor ports** ([JSON Forms](https://github.com/eclipsesource/jsonforms), [Orbyss Blazor](https://www.nuget.org/packages/Orbyss.Blazor.JsonForms), [ConfigForge](https://www.nuget.org/packages/ConfigForge.Core)) | JSON Schema + UI schema form generation. Official JSON Forms is JS/TS for React/Angular/Vue; Orbyss/ConfigForge/BlazorJsonForm are Blazor-only ports. | JSON Forms MIT (2.8k stars, active JS ecosystem); Orbyss 1.1.5 published 2026-06-05 (MIT); ConfigForge 1.0.26 published 2026-11-16 (Apache-2.0). | Blazor/web only; no Avalonia or desktop. Form-only scope. | Custom renderer registries in Blazor; validation and conditional rules. No actions/queries beyond form handlers, no host capabilities or assets. | **Inspiration for schema forms; reject** |

### Toolkit-bound, code-first, runtime-XAML, and web-shell options

| Candidate / project | What it actually provides | License and maturity / maintenance | .NET 10 + Avalonia fit | Capabilities, extension, security | Verdict |
|---|---|---|---|---|---|
| **DynamicForms** ([repo](https://github.com/MattEqualsCoder/DynamicForms)) and **SideScroll** ([repo](https://github.com/SideScrollUI/SideScroll)) | DynamicForms: WPF/Avalonia form control generated from attributed C# view models/events. SideScroll: Avalonia 12 data-driven app framework with auto-generated forms, tabs, and data views. | DynamicForms **MIT**, last commit 2026-04-09. SideScroll **MIT**, .NET 10/Avalonia 12.2.1, active Dec 2026. | Avalonia-first; DynamicForms generates forms from host attributes/reflection; SideScroll is an application framework, not a neutral document model. | DynamicForms exposes form fields only, no schema/capability/asset layer. SideScroll is tightly coupled to its tab/data framework. | **Reject as core** |
| **Eto.Serialization.Json / Jeto** ([docs](https://eto.picoe.ca/docs/declarative-ui/jeto/), [NuGet](https://www.nuget.org/packages/Eto.Serialization.Json)) | JSON `.jeto` UI files for Eto.Forms: `$type` including local/assembly-qualified types, `$name`/`$ref`, event handlers by method name, markup extensions including `{x:Static}`. | **BSD-3**. Eto.Serialization.Json 2.13.0 published 2026-10-17; active toolkit. | Eto.Forms toolkit-bound; not Avalonia or neutral. | **Unsuitable for untrusted data:** arbitrary CLR type/static-member resolution plus method lookup in host process; no sandbox or allowlist. | **Reject** |
| **AvaloniaRuntimeXamlLoader / XamlX** ([source](https://github.com/AvaloniaUI/Avalonia/blob/main/src/Markup/Avalonia.Markup.Xaml.Loader/AvaloniaRuntimeXamlLoader.cs), [docs](https://docs.avaloniaui.net/api/avalonia/markup/xaml/avaloniaruntimexamlloader)) | Parses/compiles XAML at runtime from strings/streams (`Load`, `Parse`, `LoadGroup`). | Part of Avalonia, **MIT**; current. | Avalonia-specific; creates Avalonia controls, not a neutral visual model. | Resolves `clr-namespace`/`LocalAssembly` and instantiates loaded types; no untrusted-XAML boundary. Annotated `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`, so it conflicts with AOT/trimming goals. Compiled XAML is required for AOT. | **Reject for untrusted/neutral UI; trusted build-time XAML only** |
| **Avalonia.Markup.Declarative** ([repo](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative)) and **Microsoft.UI.Reactor** ([repo](https://github.com/microsoft/microsoft-ui-reactor)) | Code-first declarative C# UI over Avalonia or WinUI 3; Reactor provides components, reconciler, hooks, flex/charting experiments. | Avalonia.Markup.Declarative **MIT**, 513 stars, explicitly a community proof of concept. Reactor **MIT**, experimental (April 2026). | Code-first, not serializable data; require in-process UI code. Reactor is Windows/WinUI only. | No neutral document, capability broker, or module sandbox; UI extension means compiling code. | **Reject** |
| **eQuantic.UI** ([repo](https://github.com/eQuantic/equantic-ui), [docs](https://ui.equantic.tech/docs/Photon)) | C# components compiled once to web JS and to native **Photon** GPU pixels (Metal/Vulkan) on macOS, iOS, Android, Windows; no WebView/Skia. | **MIT**. Preview (`0.2.0-preview` README; `0.3.0-preview.1` docs); active commits 2026-12-17. | .NET 10, code-first; no Linux native backend; not dynamic data/document-driven. | Host-registered C# components and device capabilities; modules would require code/components compiled into the app. No sandbox for third-party UI code. | **Inspiration for multi-target visual vocabulary; reject** |
| **Uno Platform** ([repo](https://github.com/unoplatform/uno)) and **Ivy Framework** ([repo](https://github.com/Ivy-Interactive/Ivy-Framework)) | Uno: .NET 10 cross-platform WinUI-style XAML/C# app platform (Windows/macOS/Linux/Web/Android/iOS/tvOS; Skia/WebGPU). Ivy: C# full-stack app framework with server state sent over WebSocket to a React frontend. | Uno **Apache-2.0**, 10.1k stars, active. Ivy **Apache-2.0**, 441 stars, active. | Neither is a declarative JSON visual model for Avalonia. Uno is a renderer/app platform; Ivy is web UI. | Both are compiled-code UI frameworks; third-party UI means code in the app. No capability/asset/neutral-document layer. | **Reject as model** |
| **.NET MAUI Blazor Hybrid** ([docs](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/?view=aspnetcore-10.0), [MAUI platforms](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms?view=net-maui-10.0)) | `BlazorWebView` hosts Razor components in native apps. Components run natively in-process, not as WebAssembly, with full native access. | Official .NET 10; MAUI supports Android/iOS/macOS/Windows; **no Linux**. | Not Avalonia; no neutral model. A fixed JSON-to-Blazor renderer is possible, but Blazor components execute in-process. | Full native access from UI code; unsuitable for untrusted third-party UI assemblies. Could serve only as a renderer or trusted host. | **Reject as model; possible trusted renderer only** |
| **Photino.Blazor** ([repo](https://github.com/tryphotino/photino.Blazor), [releases](https://github.com/tryphotino/photino.Blazor/releases)) | Lightweight Blazor + OS WebView desktop shell using `Microsoft.AspNetCore.Components.WebView` and Photino.NET. | **Apache-2.0**. v4.0.13 released 2025-01-23; targets net8/net9; low activity. Community discussion in 2025–2026 points to forks **InfiniFrame** and **PhotinoX**. | No Avalonia/.NET 10 package in latest release; no neutral view model. | Blazor components run in-process; WebView/native bridge increases attack surface; no catalog/capability model. | **Reject as model; not current for .NET 10** |
| **Avalonia.Controls.WebView** ([repo](https://github.com/AvaloniaUI/Avalonia.Controls.WebView), [docs](https://docs.avaloniaui.net/docs/app-development/embedding-web-content), [NuGet](https://www.nuget.org/packages/Avalonia.Controls.WebView)) | `NativeWebView`, `NativeWebDialog`, `WebAuthenticationBroker`; platform WebViews (WebView2, WKWebView, WebKitGTK/WPE). | **MIT**. 12.1.2 published 2026-11-12; net10; active commits Dec 2026; AvaloniaUI OÜ. | Native Avalonia 12; `NativeWebView` supports Windows/macOS/Linux/iOS/Android (not browser); Linux needs WebKitGTK or optional WPE. | **Useful host capability primitive**; not a visual model. No sandbox or permission policy by itself; the host must restrict navigation, origins, and bridges. | **Adopt as WebView capability building block for the Avalonia adapter** |

---

## 2. Deep dive: top two closest matches

### 2.1 A2UI v1.0 and its .NET implementations

**What A2UI is.** A2UI is a JSON-based, streaming UI protocol for dynamically rendered interfaces. Its v1.0 model is unusually close to what a neutral presentation model needs:

- **Versioned envelope**: `version: "1.0"` plus `createSurface`, `updateComponents`, `updateDataModel`, `deleteSurface`, `callRendererFunction`, and `agentFunctionResponse` messages.
- **Flat component registry**: each component has an `id`, a `component` type string, properties, and optional `@catalogId`; children are referenced by ID. This avoids embedding renderer objects or type names.
- **Data model and bindings**: RFC 6901 JSON Pointer paths with `{"@path": "/name"}` and function calls `{"@call": "...", "args": {...}}`; no arbitrary code in expressions.
- **Catalog schemas**: catalogs define allowed component/function schemas; capabilities advertise `supportedCatalogIds` and optionally `inlineCatalogs` in transport metadata. Unknown catalogs/components are rejected or handled by the renderer rather than guessed.
- **Action/function safety controls**: `allowedCallers` and `requiresUserActivation`, strict schemas with `additionalProperties: false`, and UAX #31 identifiers.

Minimal v1.0 example from the [specification](https://raw.githubusercontent.com/a2ui-project/a2ui/main/specification/v1_0/docs/a2ui_protocol.md):

```json
{
  "version": "1.0",
  "createSurface": {
    "surfaceId": "user_profile_card",
    "catalogId": "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json",
    "sendDataModel": true,
    "components": [
      { "id": "root", "component": "Column", "children": ["user_name"] },
      { "id": "user_name", "component": "Text", "text": { "@path": "/name" } }
    ],
    "dataModel": { "name": "John Doe" }
  }
}
```

Shiny's host API shows how a .NET renderer consumes it:

```csharp
var host = new A2UISurfaceHost(
    new A2UICatalogRegistry().Add(A2UICatalog.CreateShiny()));
host.Outbound += (_, m) => SendToAgent(m.Message);
host.Apply(json); // createSurface / updateComponents / updateDataModel / ...
```

And Shiny's Avalonia-less renderer registration/source-generation model looks like:

```csharp
[A2UIComponent("Rating")]
public partial class Rating
{
    [A2UIProperty(Literal = true, Minimum = 1, Description = "How many stars.")]
    public int Max { get; init; } = 5;
    public required double Value { get; init; }
    public A2UIActionRef Action { get; init; }
}

var catalog = A2UICatalogBuilder
    .ExtendShiny("https://example.com/a2ui/my-app/v1.json")
    .Component<Rating>()
    .Build();
```

**The .NET implementation landscape is fragmented:**

| .NET implementation | What you get | Limit for Rook |
|---|---|---|
| `A2UI.Core` / `A2UI.Agent` (`bolorundurowb`) | MIT, net8-compatible, headless, no third-party dependencies, AOT/trim checks, extensive conformance coverage, host-boundary limits, `SurfaceSession`/`NodeResolver`/`CatalogRegistry` APIs | **No renderer at all**; 0 stars/young single-maintainer project; no queries, host capabilities, assets, or module sandbox |
| Shiny A2UI | MIT, host-neutral engine, MAUI + Blazor controls, source-generated catalogs, custom components, rich Shiny catalog | **No Avalonia**; MAUI has no Linux; current 3.1.6 targets net11; 2.5.0 is the last net10 line; components remain toolkit-specific host code |
| `Blazejewicz.A2Ui` | Apache-2.0, net10 + Avalonia 12.1.5, 18 basic controls, public catalog registry, RPC | 6 commits / 1 star / no NuGet; unmaintained; no capability broker, FrameSurface, WebView, terminal, or assets |
| Syncfusion A2UI | Proprietary, A2UI **v0.9** core, MAUI renderer preview, 74 components, schema validation, vendor support | Commercial, MAUI-only, older protocol version, very heavy dependency closure |
| `a2ui-blazor` | MIT, Blazor WASM/Server renderer, 16 controls, local actions, streaming | Blazor-only and stale since Feb 2026 |

**Fit against Rook requirements:**

| Rook requirement | A2UI coverage | Gap |
|---|---|---|
| Versioned declarative view model | Strong: v1.0 message schemas, catalog IDs, strict validation, JSON Schemas | Designed as a streaming **agent protocol**; no neutral C# `ViewDocument` object model or renderer-adapter contract |
| Semantic widgets | Basic catalog: Text, Image, Icon, Video, AudioPlayer, Row, Column, List, Card, Tabs, Divider, Modal, Button, TextField, CheckBox, ChoicePicker, Slider, DateTimeInput | **No** sections, table/form container, progress, log, WebView, FrameSurface, terminal, file picker, notifications; Video/AudioPlayer are URL media players only |
| Actions / queries | Actions, renderer/agent functions, RPC, local/host functions, activation rules | No first-class query lifecycle, caching, invalidation, or module-side query contract; `A2UI.Core` explicitly leaves side effects and authorization to the host |
| Host capabilities | Catalog negotiation only | No typed WebView / RGBA FrameSurface / input / audio / file picker / notifications / terminal capability model |
| Fallback / capability negotiation | `supportedCatalogIds`, inline catalogs, strict vs relaxed schema handling, progressive rendering | No per-node fallback tree; MCP/A2A fallback is transport-specific; no capability fallback for unavailable host features |
| Sandboxed third-party modules | JSON-only and catalog allowlist align well with data-only modules | No module sandbox, process isolation, or host-extension SPI; every custom component is host-compiled code |
| Content-addressed assets | URLs in component properties | No hash/integrity/cache/length metadata or content-addressed asset resolver |
| AOT / trimming | `A2UI.Core` reports Native AOT/trim verification on .NET 8 and .NET 10 | Shiny/Blazejewicz/Avalonia paths are not independently AOT-verified; Avalonia renderer uses runtime patterns |
| Maintenance / license | Strong permissive top-level license and active protocol; MIT headless core | Fragmented .NET packages; `A2UI.Core` is young/low-adoption; no mature maintained Avalonia renderer |

**Verdict:** A2UI is the best **design source and optional external protocol**, not the Rook core. Adopting A2UI wholesale would still leave Rook implementing an Avalonia renderer, Rook-specific catalog widgets, queries, host capabilities, assets, and extension isolation. The A2UI spec is also still moving rapidly (v1.0 published in 2026 and updated 2026-12-15). Use it as a compatibility boundary if agent/LLM UI interoperability becomes a requirement, preferably via `A2UI.Core`.

---

### 2.2 OpenUISharp — native Avalonia 12 declarative runtime

**What it is.** OpenUISharp is a .NET 10 implementation of **OpenUI Lang 1.1**, a flat declarative UI language designed for LLM/streaming output, plus a native Avalonia 12 renderer. It is split into:

- `OpenUISharp.Lang` — framework-agnostic parser, streaming auto-closer, incremental edit merger, reactive `$state` store, expression evaluator, validation, and action runtime; zero UI dependencies.
- `OpenUISharp.Avalonia` — native Avalonia 12.2.1 renderer, three component libraries (Intelligent UI 52 components, Dashboard 45, Standard 23), and Skia-drawn controls.
- `OpenUISharp.Avalonia.WebView` — optional `Avalonia.Controls.WebView` integration overriding `HtmlView` and `YouTube`.
- MIT license; v0.1.1 published 2026-12-15; 0 stars, 41 commits.

Concrete language and host API from the [Lang README](https://raw.githubusercontent.com/oanlit/OpenUISharp/main/src/OpenUISharp.Lang/README.md):

```csharp
var library = new OpenUILibrary(rootComponent: "Col");
library.Register("Col", [new("children", "Component[]", IsRequired: true)]);
library.Register("Text", [new("text", "string", IsRequired: true)]);

var engine = new OpenUIEngine(library);
engine.OnAction += evt => Console.WriteLine($"{evt.Type}: {evt.HumanFriendlyMessage}");

var result = engine.Update("""
    root = Col([greeting])
    greeting = Text("Hello from OpenUISharp.Lang!")
    """, isStreaming: false);
```

Avalonia host usage:

```csharp
GenUI.Library = IntelligentUILibrary.Create();
GenUI.OnAction += (_, evt) => { /* host-side action handling */ };
GenUI.IsStreaming = true;
GenUI.Response = accumulatedOpenUILangText;
```

Custom Avalonia component registration:

```csharp
var lib = StandardLibrary.Create();
lib.Register(
    "StatusLamp",
    "Shows an online/offline indicator lamp.",
    [new("label", "string", IsRequired: true),
     new("online", "boolean", IsRequired: true)],
    (el, ctx) => new TextBlock
    {
        Text = $"{(el.GetProp("online").ToBool() ? "●" : "○")} {el.GetProp("label").ToDisplayString()}"
    },
    group: "Custom");
```

According to its [SECURITY.md](https://raw.githubusercontent.com/oanlit/OpenUISharp/main/SECURITY.md), the Lang evaluator has no reflection, filesystem, network, or arbitrary code access; `Query`, `Mutation`, custom actions, `@ToAssistant`, and `@OpenUrl` are delegated to host-registered callbacks; `@OpenUrl`/Link helpers reject non-HTTP(S) schemes. The optional WebView extension warns that `HtmlView` input must be treated as untrusted content and that enablement depends on the host threat model.

**Fit against Rook requirements:**

| Rook requirement | OpenUISharp coverage | Gap |
|---|---|---|
| Versioned declarative view model | Declarative Lang AST, state, streaming parser, library/component schemas | **Not JSON**: no versioned `ViewDocument` schema, no JSON Schema validation for external modules; Lang is optimized for LLM streaming, not durable versioned documents |
| Semantic widgets | Rich chart/dashboard/generative component libraries; custom host-registered Avalonia controls | Built-in libraries are dashboard/generative-UI oriented; no Rook-specific sections/forms/log/FrameSurface/terminal/file picker/notifications; custom widgets are Avalonia code |
| Actions / queries | Host-delegated actions plus `Query`/`Mutation` callbacks; `@Set`/`@Reset`; `OnAction` | No documented query cache/invalidation/dependency model; host handles all policy and data fetching |
| Host capabilities | Optional WebView for `HtmlView`/`YouTube`; host callbacks | No typed capability manifest or fallback; no RGBA FrameSurface/input/audio, file picker, notifications, or terminal |
| Fallback / capability negotiation | Library prompt/spec generation and host registration | No capability negotiation between modules and host renderers; no per-node fallback contract |
| Sandboxed third-party modules | Lang is data-only and expression sandboxed; host registers all controls | No module runtime, process isolation, or host-extension SPI; visual extensions require host code |
| Content-addressed assets | Not documented | No hash-addressed asset store/verification |
| AOT / trimming | Pure .NET 10/Avalonia 12; zero UI dependencies in Lang | No AOT/trimming evidence found; Avalonia visual layer and `Avalonia.Controls.WebView` still require validation |
| Maintenance / license | MIT, active, native net10/Avalonia 12 | **Extremely new**: v0.1.1, 0 stars, 41 commits, single organization; not production-adoptable |

**Verdict:** OpenUISharp is the best evidence that a native, WebView-free, host-extensible Avalonia 12 renderer can be built in .NET 10, and its host-delegated `Query`/`Mutation` design is close to Rook's action/query needs. However, it is not a neutral JSON model, is Avalonia-bound at the renderer level, and is too immature to adopt. Use it as an architectural reference; do not fork/adopt it wholesale.

### Why Adaptive Cards is not a top recommendation

Adaptive Cards remains the best precedent for **explicit fallback and feature requirements**:

```json
{
  "type": "Graph",
  "someProperty": "foo",
  "fallback": {
    "type": "TextBlock",
    "text": "No graph support. Guess we'll just use this textblock instead.",
    "wrap": true
  }
}
```

Its schema also includes `requires` (feature/version map), `fallback: "drop"`, card `version`, and `fallbackText` ([TextBlock docs](https://learn.microsoft.com/en-us/adaptive-cards/schema-explorer/text-block), [fallback sample](https://adaptivecards-release-ci.azurewebsites.net/samples/SimpleFallback.html)). Rook should borrow that per-node fallback model.

But Adaptive Cards is cards/chat only, the .NET SDK and Avalonia renderer are effectively stale (2023/2024), the Avalonia renderer targets Avalonia 11.1.1 and depends on the runtime XAML loader, and the NuGet binaries carry a Microsoft EULA while source is MIT. It cannot serve as the app/presentation model.

---

## 3. Recommendation

**Keep a small toolkit-neutral `Respect.Views` after a validation spike; do not adopt or wrap a full UI library as the core.**

### Suggested boundary

1. **`Respect.Views` = pure data + validation, no UI toolkit references**
   - Versioned JSON `ViewDocument` (or a small set of versioned messages) with strict schemas (`additionalProperties: false`), source-generated `System.Text.Json` contexts, and no CLR type names, XAML, event names, markup extensions, or executable expressions.
   - Semantic widget catalog: `Section`, `Card`, `Table`, `Form`, `Tabs`, `Progress`, `Log`, `Text`, `Media`, `WebView`, `FrameSurface`, `Terminal`, `Actions`, etc. Define stable node IDs and a data model/binding layer.
   - Keep host-capability widgets separate from portable core widgets, so a renderer can support core UI without WebView/FrameSurface/terminal.

2. **Borrow A2UI's catalog and protocol discipline**
   - Catalog/component/function registries with JSON Schemas.
   - Capability advertisement restricted to catalogs and host capabilities.
   - Explicit `allowedCallers` / user-activation rules for actions/functions.
   - Progressive rendering, strict reference validation, resource limits, and unknown-component errors/placeholders.
   - Optional external A2UI adapter later via `A2UI.Core` (MIT, net8, no dependencies, Native AOT/trim verified, active). Do not expose A2UI's streaming/agent envelopes as Rook's internal contract unless there is a concrete interoperability requirement.

3. **Borrow OpenUISharp's native-renderer and host-action pattern**
   - Native Avalonia controls behind a neutral renderer interface, with **no WebView in the default path**.
   - Host-registered component libraries and host-delegated `Query` / `Mutation` / custom actions rather than callbacks embedded in module payloads.
   - Expression evaluation, if any, must be a closed interpreter with no reflection/filesystem/network access.

4. **Add what no existing library covers**
   - **Host capability broker**: versioned capability descriptors for `web-view`, `frame-surface`, `media`, `file-picker`, `notifications`, `terminal`; renderer advertises availability; module declares required/optional capabilities; unsupported nodes render a fallback.
   - **FrameSurface**: RGBA frame queue with backpressure, input event channel, audio stream, size/format negotiation, and explicit resource limits. No surveyed library provides a declarative FrameSurface.
   - **Queries/actions**: typed request/response/cancel/invalidate protocol handled by the module sandbox or host broker; no direct renderer-to-module callbacks.
   - **Fallback**: per-node fallback/placeholder plus capability-level degradation, inspired by Adaptive Cards' `fallback`/`requires` and A2UI's strict catalog resolution.
   - **Content-addressed assets**: hash + MIME + length + media type; verified fetch/cache; allowlisted schemes; no raw URLs for privileged capabilities. No surveyed library defines this.
   - **Trust boundary**: third-party modules send only validated view data and action/query requests; they never supply UI assemblies, XAML, or CLR types. First-party GUI extensions register only in the host through a toolkit-specific SPI keyed by widget/capability ID.
   - **Avalonia adapter as the first renderer**:
     - Use `Avalonia.Controls.WebView` 12.1.2 (MIT, net10) for the WebView host capability; enforce origin/navigation/permission policy in the host.
     - Implement FrameSurface as a custom Avalonia control backed by a GPU/texture path or `WriteableBitmap`, fed by a bounded frame broker.
     - Implement file picker, notifications, media playback, and terminal as host services; do not place them in `Respect.Views`.
   - **AOT/trimming**: source-generated JSON/serializers, no runtime XAML loader, no reflection-based form generation on untrusted payloads; validate with Native AOT/trimming early.

### Validation spike before committing

Build a narrow throwaway spike covering the hardest five requirements: `FrameSurface`, `WebView`, `Table`/`Form`, `Log`, and capability/fallback negotiation. Verify:

- ViewDocument schema versioning and strict validation in a Native AOT/trimmed build.
- Avalonia rendering with `Avalonia.Controls.WebView` and a custom FrameSurface control under backpressure.
- Query/action round-trip through a module broker with cancellation and permission checks.
- Unknown widget/capability fallback behavior.
- Content-addressed asset verification and cache behavior.

If the spike shows that Rook mainly needs agent-generated UI over a wire protocol, reconsider `A2UI.Core` as the protocol layer. If it mainly needs Rook-style desktop modules, `Respect.Views` is justified.

---

## 4. Sources

### A2UI and .NET implementations

- A2UI repository: <https://github.com/a2ui-project/a2ui> — Apache-2.0; 19.9k stars; 2,182 commits; official renderers Lit/React/Angular/Flutter/SwiftUI/Jetpack Compose; observed 2026-12-17.
- A2UI v1.0 protocol spec: <https://a2ui.org/specification/v1.0-a2ui/> — current v1.0; created 2026-06-08, last updated 2026-12-15.
- A2UI v1.0 JSON Schemas: <https://a2ui.org/specification/v1.0/schemas/>.
- A2UI v1.0 raw protocol schema/spec: <https://raw.githubusercontent.com/a2ui-project/a2ui/main/specification/v1_0/docs/a2ui_protocol.md>.
- A2UI MCP apps / double-iframe isolation: <https://a2ui.org/guides/mcp-apps-in-a2ui-surface>.
- `bolorundurowb/a2ui-dotnet`: <https://github.com/bolorundurowb/a2ui-dotnet> — MIT; 78 commits; last commit 2026-12-03; 0 stars.
- `A2UI.Core` NuGet: <https://www.nuget.org/packages/A2UI.Core> — 1.0.1 published 2026-12-02; MIT.
- `a2ui-dotnet` compatibility/conformance/AOT notes: <https://raw.githubusercontent.com/bolorundurowb/a2ui-dotnet/master/docs/compatibility.md> — reports 1,713 conformance cases and trimmed/Native AOT checks on .NET 8 and .NET 10.
- `a2ui-dotnet` host boundaries: <https://raw.githubusercontent.com/bolorundurowb/a2ui-dotnet/master/docs/host-boundaries.md>.
- `a2ui-dotnet` core quickstart: <https://raw.githubusercontent.com/bolorundurowb/a2ui-dotnet/master/docs/usage/core.md>.
- Shiny A2UI docs: <https://shinylib.net/controls/a2ui/> — A2UI v1.0, MAUI/Blazor, custom component source generator, Query/Mutation delegation.
- Shiny `Shiny.Maui.Controls.Agents` NuGet: <https://www.nuget.org/packages/Shiny.Maui.Controls.Agents> — 3.1.6 published 2026-12-15, MIT, net11.0.
- Shiny shared engine NuGet: <https://www.nuget.org/packages/Shiny.Controls.AgentUI.Shared> — 3.1.6 (2026-12-15, net11.0); 2.5.0 page: <https://www.nuget.org/packages/Shiny.Controls.AgentUI.Shared/2.5.0> (2026-11-15, net10.0).
- `peterblazejewicz/blazejewicz.a2ui`: <https://github.com/peterblazejewicz/blazejewicz.a2ui> — Apache-2.0; 6 commits; 1 star; last commit 2026-11-17; .NET 10/Avalonia 12.1.5; no NuGet package (`https://www.nuget.org/packages?q=Blazejewicz.A2Ui` returns 0; `https://api.nuget.org/v3-flatcontainer/blazejewicz.a2ui.avalonia/index.json` returns 404).
- Blazejewicz renderer/catalog source: <https://raw.githubusercontent.com/peterblazejewicz/blazejewicz.a2ui/main/src/A2Ui.Avalonia/A2UiRenderer.cs>, <https://raw.githubusercontent.com/peterblazejewicz/blazejewicz.a2ui/main/src/A2Ui.Avalonia/Catalog/CatalogRegistry.cs>.
- Syncfusion `Syncfusion.A2UI.Core` NuGet: <https://www.nuget.org/packages/Syncfusion.A2UI.Core> — 36.1.28 published 2026-12-17; proprietary license.
- Syncfusion MAUI A2UI docs: <https://help.syncfusion.com/maui/syncfusion-a2ui/overview> — preview; A2UI v0.9; 74 components; license key required.
- Syncfusion `Syncfusion.Maui.A2UI` NuGet: <https://www.nuget.org/packages/Syncfusion.Maui.A2UI> — 36.1.28 published 2026-12-17.
- `23min/a2ui-blazor`: <https://github.com/23min/a2ui-blazor> — MIT; 4 stars; last commit 2026-02-13; `A2UI.Blazor` 0.5.0-preview published 2026-02-13: <https://www.nuget.org/packages/A2UI.Blazor>.

### Native Avalonia declarative/definition-driven options

- OpenUISharp repository: <https://github.com/oanlit/OpenUISharp> — MIT; 0 stars; 41 commits; last commit 2026-12-15.
- OpenUISharp NuGet: <https://www.nuget.org/packages/OpenUISharp.Avalonia> — 0.1.1, 2026-12-15; depends on Avalonia 12.2.1. WebView extension: <https://www.nuget.org/packages/OpenUISharp.Avalonia.WebView> — 0.1.1, 2026-12-15.
- OpenUISharp Lang README: <https://raw.githubusercontent.com/oanlit/OpenUISharp/main/src/OpenUISharp.Lang/README.md>.
- OpenUISharp security model: <https://raw.githubusercontent.com/oanlit/OpenUISharp/main/SECURITY.md>.
- Polhem repository: <https://github.com/polhem-dev/polhem> — MIT; .NET 10/Avalonia 12 + Blazor heads; README demos recorded with 1.15.0.
- Polhem Avalonia discussion: <https://github.com/AvaloniaUI/Avalonia/discussions/22590> — 2026-10-24.

### Adaptive Cards, JSON Forms, and form generators

- Adaptive Cards repository: <https://github.com/microsoft/AdaptiveCards> — active commits through 2026-11; README lists .NET renderer last release 2022.
- `AdaptiveCards` NuGet: <https://www.nuget.org/packages/AdaptiveCards> — 3.1.0 published 2023-09-26; net6.0 only.
- AdaptiveCards-.NET README: <https://github.com/microsoft/AdaptiveCards-.NET> — source MIT; binary NuGet packages under Microsoft EULA; separate repo last commit 2023-03-15.
- Iciclecreek Avalonia renderer: <https://github.com/tomlm/Iciclecreek.AdaptiveCards.Rendering.Avalonia> — MIT; 20 stars; last commit 2024-09-06; schema 1.5 support.
- Iciclecreek NuGet: <https://www.nuget.org/packages/Iciclecreek.AdaptiveCards.Rendering.Avalonia> — 1.0.4 published 2024-08-02; net8; Avalonia 11.1.1; depends on `Avalonia.Markup.Xaml.Loader`.
- Adaptive Cards `fallback`/`requires` docs: <https://learn.microsoft.com/en-us/adaptive-cards/schema-explorer/text-block>; fallback sample: <https://adaptivecards-release-ci.azurewebsites.net/samples/SimpleFallback.html>.
- JSON Forms: <https://github.com/eclipsesource/jsonforms> — MIT; JS/React/Angular/Vue; <https://jsonforms.io/docs/>.
- Orbyss.Blazor.JsonForms: <https://www.nuget.org/packages/Orbyss.Blazor.JsonForms> — 1.1.5, 2026-06-05, MIT, net10.
- ConfigForge.Core: <https://www.nuget.org/packages/ConfigForge.Core> — 1.0.26, 2026-11-16, Apache-2.0, net10.
- DynamicForms: <https://github.com/MattEqualsCoder/DynamicForms> — MIT; last commit 2026-04-09; .NET 10 update 2026-01-15; WPF/Avalonia attribute-based forms.
- SideScroll: <https://github.com/SideScrollUI/SideScroll> — MIT; .NET 10/Avalonia 12.2.1; update 2026-12-08.

### XAML, Eto, code-first frameworks, and shells

- Avalonia XAML compilation: <https://docs.avaloniaui.net/docs/xaml/compilation> — compiled at build time; compiled bindings required for Native AOT.
- `AvaloniaRuntimeXamlLoader` docs: <https://docs.avaloniaui.net/api/avalonia/markup/xaml/avaloniaruntimexamlloader>; source: <https://github.com/AvaloniaUI/Avalonia/blob/main/src/Markup/Avalonia.Markup.Xaml.Loader/AvaloniaRuntimeXamlLoader.cs> — `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`.
- Eto Jeto docs: <https://eto.picoe.ca/docs/declarative-ui/jeto/>; Eto.Serialization.Json NuGet: <https://www.nuget.org/packages/Eto.Serialization.Json> — 2.13.0 published 2026-10-17; BSD-3 license: <https://raw.githubusercontent.com/picoe/Eto/master/LICENSE.txt>.
- Avalonia.Markup.Declarative: <https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative> — MIT; community proof of concept.
- Microsoft.UI.Reactor: <https://github.com/microsoft/microsoft-ui-reactor> — MIT; experimental April 2026; WinUI 3 only.
- eQuantic.UI: <https://github.com/eQuantic/equantic-ui> — MIT; preview; active 2026-12-17; Photon native targets macOS/iOS/Android/Windows.
- Uno Platform: <https://github.com/unoplatform/uno> — Apache-2.0; .NET 10; XAML/C#.
- Ivy Framework: <https://github.com/Ivy-Interactive/Ivy-Framework> — Apache-2.0; web/React frontend over WebSocket.
- Blazor Hybrid docs: <https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/?view=aspnetcore-10.0> — components run in-process with full native access; updated 2026-12-02.
- .NET MAUI supported platforms: <https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms?view=net-maui-10.0> — Android/iOS/macOS/Windows; no Linux.
- Photino.Blazor: <https://github.com/tryphotino/photino.Blazor> — Apache-2.0; v4.0.13 released 2025-01-23; csproj uses `Microsoft.AspNetCore.Components.WebView` and Photino.NET 4.0.16; activity discussion: <https://github.com/tryphotino/photino.NET/discussions/265> (Oct 2025–Apr 2026; forks InfiniFrame/PhotinoX).
- Avalonia.Controls.WebView: <https://github.com/AvaloniaUI/Avalonia.Controls.WebView> — MIT; latest commit 2026-12-04; NuGet 12.1.2 published 2026-11-12, net10: <https://www.nuget.org/packages/Avalonia.Controls.WebView>; docs: <https://docs.avaloniaui.net/docs/app-development/embedding-web-content>.