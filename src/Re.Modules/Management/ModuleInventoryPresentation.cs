using System.Globalization;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

/// <summary>Renders passive module list/show/audit results from a catalog-bound inventory snapshot.
/// It preserves the typed payload and text layout of the active commands without reading package
/// roots, product state or invoking any provider.</summary>
internal static class ModuleInventoryPresentation
{
    internal static ProductCommandResult List(
        ModuleInventorySnapshot snapshot,
        bool details,
        bool health)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var entries = snapshot.Modules
            .Select(entry => ToListEntry(entry))
            .ToList();
        var diagnostics = snapshot.Audit.Errors.ToList();
        var fields = new List<ResultField>
        {
            new("Modules", entries.Count == 0
                ? "none"
                : entries.Count.ToString(CultureInfo.InvariantCulture)),
            new("Trust", snapshot.TrustMode),
            new("Root", snapshot.Root),
            new("Warning", snapshot.Warning),
        };
        foreach (var bundledRoot in snapshot.BundledRoots)
            fields.Insert(fields.Count - 1, new ResultField("Bundled", bundledRoot));
        var settingsSection = new FieldsSection(fields.Skip(1)
            .Select(field => PresentedField.Of(field.Label, field.Value)).ToArray())
        {
            Title = "Module settings",
        };
        foreach (var entry in entries)
        {
            var permissions = entry.Permissions.Count == 0
                ? "no declared permissions"
                : string.Join(", ", entry.Permissions);
            var settings = entry.Settings.Count == 0
                ? "no declared settings"
                : "settings: " + string.Join(", ", entry.Settings);
            var capabilities = entry.Capabilities.Count == 0
                ? "no declared capabilities"
                : "capabilities: " + string.Join(", ", entry.Capabilities);
            fields.Add(new ResultField(
                entry.Id,
                $"{entry.Version}  {entry.Entry}  ({entry.Assembly})"
                + $"  [{entry.Kind}; {entry.Distribution}; {entry.Execution}; {entry.Origin}; "
                + $"{entry.Verification}; "
                + $"{permissions}; {settings}; {capabilities}]"));
        }
        foreach (var diagnostic in diagnostics)
            fields.Add(new ResultField("Warning", diagnostic));

        var healthFields = new List<ResultField>();
        string? healthUnavailable = null;
        if (health)
        {
            healthUnavailable = "unavailable in this passive snapshot; run an active command to refresh";
            healthFields.Add(new ResultField("Health", healthUnavailable));
        }
        fields.AddRange(healthFields);

        var sections = new List<PresentationSection>();
        if (entries.Count == 0)
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("Library", "No modules installed."),
                PresentedField.Of("Next", "rl module registry list", Emphasis.Accent),
            ])
            {
                Title = "Installed modules (0)",
            });
        }
        else
        {
            sections.Add(new TableSection(
                ["Module", "Version", "Origin", "Signature"],
                entries.Select(entry => (IReadOnlyList<PresentedValue>)[
                    new(entry.Id, Emphasis.Accent),
                    new(entry.Version),
                    new(entry.Origin),
                    new(entry.Verification, entry.Signed ? Emphasis.Positive : Emphasis.Warning),
                ]).ToArray())
            {
                Title = $"Installed modules ({entries.Count})",
            });
        }
        if (diagnostics.Count > 0)
        {
            sections.Add(new FieldsSection(diagnostics.Select(message =>
                PresentedField.Of("Warning", message, Emphasis.Warning)).ToArray())
            {
                Title = "Warnings",
            });
        }
        if (healthFields.Count > 0)
        {
            sections.Add(new FieldsSection(healthFields.Select(field =>
                PresentedField.Of(field.Label, field.Value ?? string.Empty)).ToArray())
            {
                Title = "Module health",
            });
        }
        if (details)
            sections.Add(settingsSection);
        else
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("Trust", snapshot.TrustMode),
                PresentedField.Of("Warning", snapshot.Warning),
                PresentedField.Of("Details", "rl module list --details", Emphasis.Accent),
            ]));
        }
        if (details && entries.Count > 0)
        {
            var manifests = entries.Select(entry =>
                new PresentedCard(entry.Id, null, ManifestFields(entry))
                {
                    TitleEmphasis = Emphasis.Accent,
                }).ToArray();
            sections.Add(new CardsSection(manifests) { Title = "Manifest details" });
        }
        return new RichProductResult(
            true,
            fields,
            new PresentationView(sections),
            new ModuleListView(
                entries,
                snapshot.TrustMode,
                snapshot.Root,
                diagnostics,
                snapshot.Warning)
            {
                BundledRoots = snapshot.BundledRoots,
                Health = health ? [] : null,
                Conflicts = health ? [] : null,
                HealthUnavailable = healthUnavailable,
            });
    }

    internal static ProductCommandResult Show(ModuleInventorySnapshot snapshot, string id)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var matches = snapshot.Modules
            .Where(module => string.Equals(module.Id, id, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
        {
            return ProductCommandResult.Refusal(
                "module.not-found", $"No installed module has id '{id}'.");
        }
        if (matches.Length > 1)
        {
            return ProductCommandResult.Refusal(
                "module.duplicate-id",
                $"Module '{id}' is installed in more than one root; remove the duplicate first.");
        }
        if (matches[0].Error is { } trustError)
            return ProductCommandResult.Refusal("module.untrusted", trustError);

        var module = matches[0];
        var entry = ToListEntry(module);
        var fields = new List<ResultField>
        {
            new("Id", entry.Id),
            new("Version", entry.Version),
            new("Kind", entry.Kind),
            new("Distribution", entry.Distribution),
            new("Execution", entry.Execution),
            new("Origin", entry.Origin),
            new("Verification", entry.Verification),
            new("Assembly", entry.Assembly),
            new("Entry", entry.Entry),
            new("Directory", entry.Directory),
        };
        var games = module.Games.ToArray();
        foreach (var game in games)
            fields.Add(new ResultField("Game", $"{game.Name} ({game.Id})"));
        if (entry.Capabilities.Count > 0)
            fields.Add(new ResultField("Capabilities", string.Join(", ", entry.Capabilities)));
        if (entry.Permissions.Count > 0)
            fields.Add(new ResultField("Permissions", string.Join(", ", entry.Permissions)));
        if (entry.Settings.Count > 0)
            fields.Add(new ResultField("Settings", string.Join(", ", entry.Settings)));
        var summary = new FieldsSection([
            PresentedField.Of("Version", entry.Version, Emphasis.Accent),
            PresentedField.Of("Origin", entry.Origin),
            PresentedField.Of(
                "Verification",
                entry.Verification,
                entry.Signed ? Emphasis.Positive : Emphasis.Warning),
            .. games.Select(game => PresentedField.Of("Game", $"{game.Name} ({game.Id})")),
        ])
        {
            Title = entry.Id,
        };
        return new RichProductResult(
            true,
            fields,
            new PresentationView([
                summary,
                new FieldsSection(ManifestFields(entry)) { Title = "Manifest" },
            ]),
            new ModuleShowView(entry, games));
    }

    internal static ProductCommandResult Audit(ModuleInventorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var audit = snapshot.Audit;
        var modules = snapshot.Modules
            .Select(module => new ModuleAuditEntry(
                module.Id,
                module.Verification,
                module.Permissions,
                module.Capabilities)
            {
                Kind = module.Kind,
                Origin = module.Origin,
                Distribution = module.Distribution,
                Execution = module.Execution,
            })
            .ToArray();
        var errors = audit.Errors.ToArray();
        var fields = new List<ResultField>
        {
            new("Trust", snapshot.TrustMode),
            new("Modules", modules.Length.ToString(CultureInfo.InvariantCulture)),
            new("Healthy", audit.Healthy && errors.Length == 0 ? "yes" : "no"),
            new("Warning", snapshot.Warning),
        };
        foreach (var bundledRoot in snapshot.BundledRoots)
            fields.Insert(fields.Count - 1, new ResultField("Bundled", bundledRoot));
        foreach (var module in modules)
        {
            var capabilities = module.Capabilities.Count == 0
                ? "no declared capabilities"
                : "capabilities: " + string.Join(", ", module.Capabilities);
            fields.Add(new ResultField(
                module.Id,
                $"{module.Kind}; {module.Distribution}; {module.Execution}; {module.Origin}; "
                + $"{module.Verification}; "
                + (module.Permissions.Count == 0
                    ? "no declared permissions"
                    : string.Join(", ", module.Permissions))
                + $"; {capabilities}"));
        }
        fields.Add(new ResultField("Revocation", audit.Revocation));
        foreach (var note in audit.Notes)
            fields.Add(new ResultField("Warning", note));
        fields.Add(new ResultField(
            "TrustStore",
            $"{audit.TrustStore} ({audit.TrustRecords} records) {audit.TrustStorePath}"));
        foreach (var error in errors)
            fields.Add(new ResultField("Finding", error));

        var healthy = audit.Healthy && errors.Length == 0;
        var sections = new List<PresentationSection>
        {
            new FieldsSection([
                PresentedField.Of(
                    "Healthy",
                    healthy ? "yes" : "no",
                    healthy ? Emphasis.Positive : Emphasis.Negative),
                PresentedField.Of("Trust", snapshot.TrustMode),
                PresentedField.Of("Revocation", audit.Revocation),
                PresentedField.Of(
                    "TrustStore",
                    $"{audit.TrustStore} ({audit.TrustRecords} records) {audit.TrustStorePath}"),
                .. snapshot.BundledRoots.Select(path => PresentedField.Of("Bundled", path)),
            ])
            {
                Title = $"Module audit ({modules.Length})",
            },
        };
        if (errors.Length > 0)
        {
            sections.Add(new FieldsSection(errors.Select(message =>
                PresentedField.Of("", message, Emphasis.Negative)).ToArray())
            {
                Title = $"Findings ({errors.Length})",
            });
        }
        var auditNotes = audit.Notes.ToArray();
        var auditWarnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot.Warning))
            auditWarnings.Add(snapshot.Warning);
        var notes = new List<PresentedField>(audit.Notes.Select(note =>
            PresentedField.Of("Warning", note)));
        notes.Add(PresentedField.Of("Warning", snapshot.Warning));
        sections.Add(new FieldsSection(notes));
        if (modules.Length > 0)
        {
            sections.Add(new CardsSection(modules.Select(module => new PresentedCard(
                module.Id,
                null,
                [
                    PresentedField.Of(
                        "Signature",
                        module.Verification,
                        module.Verification == "signed" ? Emphasis.Positive : Emphasis.Warning),
                    PresentedField.Of(
                        "Package",
                        $"{module.Kind} · {module.Origin} · {module.Distribution} · {module.Execution}"),
                    PresentedField.Of(
                        "Permissions",
                        module.Permissions.Count == 0
                            ? "none declared"
                            : string.Join(", ", module.Permissions)),
                    PresentedField.Of(
                        "Declared capabilities",
                        module.Capabilities.Count == 0
                            ? "none"
                            : string.Join(", ", module.Capabilities)),
                ])
            {
                TitleEmphasis = Emphasis.Accent,
            }).ToArray())
            {
                Title = "Access by module",
            });
        }
        var response = new RichProductResult(
            healthy,
            fields,
            new PresentationView(sections),
            new ModuleAuditView(
                snapshot.TrustMode,
                healthy,
                modules,
                errors,
                audit.Revocation,
                audit.TrustStore,
                audit.TrustStorePath,
                audit.TrustRecords,
                snapshot.Warning)
            {
                BundledRoots = snapshot.BundledRoots,
                Warnings = auditWarnings,
                Notes = auditNotes,
            });
        return healthy
            ? response
            : response with
            {
                Error = new ProductError(
                    "module.audit-failed",
                    "The module audit reported findings: " + string.Join("; ", errors)),
            };
    }

    private static ModuleListEntry ToListEntry(ModuleInventoryModule module) => new(
        module.Id,
        module.Version,
        module.Entry,
        module.Assembly,
        module.Directory,
        module.Permissions,
        module.Settings,
        module.Capabilities,
        module.Signed,
        module.Verification)
    {
        Kind = module.Kind,
        Root = module.Root,
        Origin = module.Origin,
        Distribution = module.Distribution,
        Execution = module.Execution,
    };

    private static IReadOnlyList<PresentedField> ManifestFields(ModuleListEntry entry)
    {
        var fields = new List<PresentedField>
        {
            PresentedField.Of("Kind", entry.Kind),
            PresentedField.Of("Distribution", entry.Distribution),
            PresentedField.Of("Execution", entry.Execution),
            PresentedField.Of("Assembly", entry.Assembly),
            PresentedField.Of("Entry", entry.Entry),
        };
        if (entry.Capabilities.Count > 0)
            fields.Add(PresentedField.Of("Capabilities", string.Join(", ", entry.Capabilities)));
        if (entry.Permissions.Count > 0)
        {
            fields.Add(PresentedField.Of(
                "Permissions",
                string.Join(", ", entry.Permissions),
                Emphasis.Warning));
        }
        if (entry.Settings.Count > 0)
            fields.Add(PresentedField.Of("Settings", string.Join(", ", entry.Settings)));
        return fields;
    }
}
