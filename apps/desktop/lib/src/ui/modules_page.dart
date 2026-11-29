import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_form.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

/// Lists the protocol modules the core reports and drives their lifecycle
/// through the declared `module` commands. Nothing here is game-specific: the
/// page only knows the `module list` payload and the command catalog.
class ModulesPage extends StatefulWidget {
  const ModulesPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<ModulesPage> createState() => _ModulesPageState();
}

class _ModulesPageState extends State<ModulesPage> {
  List<_CliModule> _modules = const [];
  List<_ModuleAuditEntry> _audit = const [];
  List<String> _auditFindings = const [];
  List<String> _diagnostics = const [];
  String _trustMode = '';
  String _root = '';
  String _trustWarning = '';
  String? _error;
  String? _notice;
  CommandResult? _result;
  String? _pendingModuleVerb;
  var _wasOperationRunning = false;
  var _audited = false;
  var _auditHealthy = false;
  var _loading = true;
  var _busy = false;

  LauncherController get _controller => widget.controller;
  bool get _locked => _busy || _controller.operationRunning;

  @override
  void initState() {
    super.initState();
    _controller.addListener(_onControllerChanged);
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _controller.removeListener(_onControllerChanged);
    super.dispose();
  }

  void _onControllerChanged() {
    final running = _controller.operationRunning;
    final pending = _pendingModuleVerb;
    if (_wasOperationRunning && !running && pending != null) {
      _pendingModuleVerb = null;
      final result = _controller.lastCommand;
      final succeeded =
          result?.succeeded ?? _controller.operationStatus == 'succeeded';
      if (!mounted) return;
      setState(() {
        _busy = false;
        _result = result;
        if (succeeded) {
          _notice = switch (pending)
          {
            'install' => 'Module installed. New commands see it after the next reload.',
            'update' => 'Module updated. New commands see it after the next reload.',
            'rollback' => 'Module rolled back. New commands see it after the next reload.',
            _ => 'Module removed. New commands see the change after the next reload.',
          };
          _error = null;
        } else {
          _error = result?.error.isNotEmpty == true
              ? result!.error
              : (_controller.error ?? 'The module operation failed.');
        }
      });
      if (succeeded) {
        unawaited(_reloadAfterChange());
      }
    }
    _wasOperationRunning = running;
  }

  Future<void> _reloadAfterChange() async {
    await _load();
    await _controller.refresh();
    if (mounted) await _controller.loadCommandCatalog(force: true);
    if (mounted) await _runAudit();
  }

  Future<void> _load() async {
    final result = await _controller.runCommand(['module', 'list']);
    if (!mounted) return;
    final payload = commandPayload(result);
    final modules = payload == null ? const <_CliModule>[] : _modulesFromPayload(payload);
    setState(() {
      _loading = false;
      if (result.succeeded) {
        _modules = modules;
        _diagnostics = [
          for (final diagnostic
              in (payload?['diagnostics'] as List? ?? const []))
            if (diagnostic is String) diagnostic,
        ];
        _audited = false;
        _audit = const [];
        _auditFindings = const [];
        _trustMode = text(payload?['trustMode']);
        _root = text(payload?['root']);
        _trustWarning = text(payload?['warning']);
        _error = null;
      } else if (payload == null) {
        _modules = const [];
        _error = 'module list returned no typed payload; this GUI does not parse flat labels.';
      } else {
        _error = result.error.isEmpty
            ? 'The core did not list its modules.'
            : result.error;
      }
    });
  }

  static List<_CliModule> _modulesFromPayload(Map<String, dynamic> payload) {
    return [
      for (final module in objectList(payload['modules']))
        _CliModule(
          id: text(module['id']),
          version: text(module['version']),
          entry: text(module['entry']),
          assembly: text(module['assembly']),
          directory: text(module['directory']),
          permissions: [
            for (final permission
                in (module['permissions'] as List? ?? const []))
              if (permission is String) permission,
          ],
          capabilities: [
            for (final capability
                in (module['capabilities'] as List? ?? const []))
              if (capability is String) capability,
          ],
          signed: boolean(module['signed']),
          verification: text(module['verification']),
          kind: text(module['kind']),
          origin: text(module['origin']),
        ),
    ];
  }


  Future<void> _runAudit() async {
    if (_locked) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await _controller.runCommand(['module', 'audit']);
    final payload = commandPayload(result);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _audited = payload != null;
      _auditHealthy = boolean(payload?['healthy']);
      if (text(payload?['warning']).isNotEmpty) {
        _trustWarning = text(payload?['warning']);
      }
      _audit = payload == null ? const [] : _auditFromPayload(payload);
      _auditFindings = payload == null
          ? const []
          : [
              for (final finding in (payload['errors'] as List? ?? const []))
                if (finding is String) finding,
            ];
      if (payload == null && !result.succeeded) {
        _error = result.error.isEmpty
            ? 'The core did not audit its modules.'
            : result.error;
      }
    });
  }

  static List<_ModuleAuditEntry> _auditFromPayload(
    Map<String, dynamic> payload,
  ) {
    return [
      for (final module in objectList(payload['modules']))
        _ModuleAuditEntry(
          id: text(module['id']),
          verification: text(module['verification']),
          permissions: [
            for (final permission
                in (module['permissions'] as List? ?? const []))
              if (permission is String) permission,
          ],
          capabilities: [
            for (final capability
                in (module['capabilities'] as List? ?? const []))
              if (capability is String) capability,
          ],
        ),
    ];
  }

  Future<void> _open(String verb) async {
    if (_locked) return;
    if (_controller.catalog.isEmpty) {
      await _controller.loadCommandCatalog();
      if (!mounted) return;
    }
    final path = 'module $verb';
    CatalogCommand? command;
    for (final candidate in _controller.catalog) {
      if (candidate.path.join(' ') == path) {
        command = candidate;
        break;
      }
    }
    if (command == null) {
      setState(() {
        _error = 'The core catalog does not declare "$path".';
      });
      return;
    }
    final argv = await showCommandForm(
      context,
      _controller,
      command,
      returnArgv: true,
    );
    if (!mounted || argv == null) return;
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
      _result = null;
    });
    final longRunning = command.isLongRunning || command.isExternalHandoff;
    if (longRunning) {
      _pendingModuleVerb =
          verb == 'install' ||
              verb == 'remove' ||
              verb == 'update' ||
              verb == 'rollback'
          ? verb
          : null;
      await _controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
      if (mounted) setState(() => _busy = false);
      return;
    }
    final result = await _controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) {
        _error = result.error.isEmpty
            ? 'The core refused ${argv.join(' ')}.'
            : result.error;
      } else if (verb == 'install' ||
          verb == 'remove' ||
          verb == 'update' ||
          verb == 'rollback') {
        _notice = verb == 'install'
            ? 'Module installed. New commands see it after the next reload.'
            : verb == 'update'
            ? 'Module updated. New commands see it after the next reload.'
            : verb == 'rollback'
            ? 'Module rolled back. New commands see it after the next reload.'
            : 'Module removed. New commands see the change after the next reload.';
      }
    });
    if (result.succeeded &&
        (verb == 'install' ||
            verb == 'remove' ||
            verb == 'update' ||
            verb == 'rollback')) {
      await _load();
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // MODULES',
                title: 'Modules',
                subtitle:
                    'Modules the core discovered and the declared commands '
                    'that manage them.',
                trailing: TextButton(
                  onPressed: _locked ? null : _reloadAfterChange,
                  child: const Text('Refresh'),
                ),
              ),
              if (_error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: _error!,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              if (_controller.error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: _controller.error!,
                  onDismiss: _controller.dismissError,
                ),
              ],
              if (_notice != null) ...[
                const SizedBox(height: 18),
                _NoticeBanner(
                  message: _notice!,
                  onDismiss: () => setState(() => _notice = null),
                ),
              ],
              if (_result != null) ...[
                const SizedBox(height: 18),
                CommandResultCard(
                  result: _result!,
                  title: 'Module command result',
                  onRunNext: _controller.runCommand,
                ),
              ],
              const SizedBox(height: 22),
              SectionHeader(
                title: 'Installed modules',
                caption: _trustMode.isEmpty
                    ? 'The core did not report a trust mode.'
                    : 'Trust mode: $_trustMode'
                          '${_root.isEmpty ? '' : ' · root: $_root'}',
                trailing: Wrap(
                  spacing: 6,
                  children: [
                    TextButton(
                      onPressed: _locked ? null : _runAudit,
                      child: const Text('Audit trust'),
                    ),
                    TextButton(
                      onPressed: _locked ? null : () => _open('install'),
                      child: const Text('Install package'),
                    ),
                    TextButton(
                      onPressed: _locked ? null : () => _open('update'),
                      child: const Text('Update'),
                    ),
                    TextButton(
                      onPressed: _locked ? null : () => _open('rollback'),
                      child: const Text('Rollback'),
                    ),
                    TextButton(
                      onPressed: _locked ? null : () => _open('verify'),
                      child: const Text('Verify'),
                    ),
                    TextButton(
                      onPressed: _locked ? null : () => _open('remove'),
                      child: const Text('Remove'),
                    ),
                  ],
                ),
              ),
              const SizedBox(height: 10),
              if (_trustWarning.isNotEmpty) ...[
                const SizedBox(height: 10),
                _TrustWarningCard(message: _trustWarning),
              ],
              const SizedBox(height: 10),
              if (_loading)
                const LinearProgressIndicator(minHeight: 3)
              else if (_modules.isEmpty)
                Text(
                  'The core reported no modules.',
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                )
              else
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.symmetric(
                    horizontal: 16,
                    vertical: 6,
                  ),
                  child: Column(
                    children: [
                      for (final module in _modules) _ModuleRow(module: module),
                    ],
                  ),
                ),
              if (_diagnostics.isNotEmpty) ...[
                const SizedBox(height: 12),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.symmetric(
                    horizontal: 16,
                    vertical: 6,
                  ),
                  child: Column(
                    children: [
                      for (final diagnostic in _diagnostics)
                        Padding(
                          padding: const EdgeInsets.symmetric(vertical: 6),
                          child: Row(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              StatusDot(color: scheme.tertiary, size: 6),
                              const SizedBox(width: 9),
                              Expanded(
                                child: Text(
                                  diagnostic,
                                  style: AppTextStyle.caption1
                                      .of(context)
                                      .copyWith(color: scheme.tertiary),
                                ),
                              ),
                            ],
                          ),
                        ),
                    ],
                  ),
                ),
              ],
              if (_trustMode.isNotEmpty || _root.isNotEmpty) ...[
                const SizedBox(height: 14),
                Row(
                  children: [
                    if (_trustMode.isNotEmpty) ...[
                      StatusPill(
                        label: 'TRUST ${_trustMode.toUpperCase()}',
                        color: scheme.secondary,
                        icon: LauncherGlyphs.info,
                      ),
                      const SizedBox(width: 8),
                    ],
                    if (_root.isNotEmpty)
                      Expanded(
                        child: SelectableText(
                          _root,
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      ),
                  ],
                ),
              ],
              if (_audited) ...[
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Trust audit',
                  caption: _auditHealthy
                      ? 'Every installed manifest passed the configured trust check.'
                      : 'The audit found a manifest that needs attention.',
                  trailing: StatusPill(
                    label: _auditHealthy ? 'AUDIT HEALTHY' : 'FINDINGS',
                    color: _auditHealthy ? scheme.primary : scheme.error,
                    icon: LauncherGlyphs.activity,
                  ),
                ),
                const SizedBox(height: 10),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.symmetric(
                    horizontal: 16,
                    vertical: 6,
                  ),
                  child: Column(
                    children: [
                      for (final module in _audit)
                        _ModuleAuditRow(module: module),
                      for (final finding in _auditFindings)
                        Padding(
                          padding: const EdgeInsets.symmetric(vertical: 6),
                          child: Row(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              StatusDot(color: scheme.error, size: 6),
                              const SizedBox(width: 9),
                              Expanded(
                                child: Text(
                                  finding,
                                  style: AppTextStyle.caption1
                                      .of(context)
                                      .copyWith(color: scheme.error),
                                ),
                              ),
                            ],
                          ),
                        ),
                    ],
                  ),
                ),
              ],
            ],
          ),
        );
      },
    );
  }
}

class _TrustWarningCard extends StatelessWidget {
  const _TrustWarningCard({required this.message});

  final String message;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.tertiary.withValues(alpha: 0.10),
      radius: 14,
      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          GlyphIcon(
            LauncherGlyphs.info,
            size: 16,
            color: scheme.tertiary,
          ),
          const SizedBox(width: 10),
          Expanded(
            child: Text(
              message,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ),
        ],
      ),
    );
  }
}

class _ModuleAuditEntry {
  const _ModuleAuditEntry({
    required this.id,
    required this.verification,
    required this.permissions,
    required this.capabilities,
  });

  final String id;
  final String verification;
  final List<String> permissions;
  final List<String> capabilities;
}

class _ModuleAuditRow extends StatelessWidget {
  const _ModuleAuditRow({required this.module});

  final _ModuleAuditEntry module;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final verification = module.verification.isEmpty
        ? 'unknown'
        : module.verification;
    final color = switch (verification) {
      'signed' => scheme.primary,
      'digest-only' => scheme.secondary,
      _ => scheme.tertiary,
    };
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          StatusDot(color: color, size: 6),
          const SizedBox(width: 9),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  module.id,
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                if (module.permissions.isNotEmpty)
                  Text(
                    module.permissions.join(', '),
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                if (module.capabilities.isNotEmpty)
                  Text(
                    module.capabilities.join(', '),
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.primary),
                  ),
              ],
            ),
          ),
          const SizedBox(width: 8),
          StatusPill(label: verification.toUpperCase(), color: color),
        ],
      ),
    );
  }
}

class _CliModule {
  const _CliModule({
    required this.id,
    required this.version,
    required this.entry,
    required this.assembly,
    required this.directory,
    required this.permissions,
    required this.capabilities,
    required this.signed,
    required this.verification,
    required this.kind,
    required this.origin,
  });

  final String id;
  final String version;
  final String entry;
  final String assembly;
  final String directory;
  final List<String> permissions;
  final List<String> capabilities;
  final bool signed;
  final String verification;
  final String kind;
  final String origin;
}

class _ModuleRow extends StatelessWidget {
  const _ModuleRow({required this.module});

  final _CliModule module;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final source = module.assembly.isNotEmpty
        ? module.assembly
        : module.entry.isNotEmpty
        ? module.entry
        : module.directory;
    final verification = module.verification.isNotEmpty
        ? module.verification
        : module.signed
        ? 'signed'
        : 'unsigned';
    final verificationColor = switch (verification) {
      'signed' => scheme.primary,
      'digest-only' => scheme.secondary,
      _ => scheme.tertiary,
    };
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 10),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 38,
            height: 38,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.12),
              shape: AppShape.full,
            ),
            child: GlyphIcon(
              LauncherGlyphs.sparkle,
              size: 18,
              color: scheme.primary,
            ),
          ),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(
                      child: Text(
                        module.id,
                        style: AppTextStyle.subheadline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    const SizedBox(width: 8),
                    if (module.version.isNotEmpty)
                      Text(
                        module.version,
                        style: AppTextStyle.caption2
                            .of(context)
                            .copyWith(color: scheme.onSurfaceVariant),
                      ),
                  ],
                ),
                if (source.isNotEmpty) ...[
                  const SizedBox(height: 2),
                  Text(
                    source,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
                if (module.kind.isNotEmpty || module.origin.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Text(
                    [
                      if (module.kind.isNotEmpty) module.kind,
                      if (module.origin.isNotEmpty) module.origin,
                    ].join(' · '),
                    style: AppTextStyle.caption2
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
                if (module.permissions.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Wrap(
                    spacing: 6,
                    runSpacing: 4,
                    children: [
                      for (final permission in module.permissions)
                        MonoLabel(
                          permission.toUpperCase(),
                          size: 8.5,
                          color: scheme.tertiary,
                        ),
                    ],
                  ),
                ],
                if (module.capabilities.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Wrap(
                    spacing: 6,
                    runSpacing: 4,
                    children: [
                      for (final capability in module.capabilities)
                        MonoLabel(
                          capability.toUpperCase(),
                          size: 8.5,
                          color: scheme.primary,
                        ),
                    ],
                  ),
                ],
              ],
            ),
          ),
          const SizedBox(width: 10),
          StatusPill(
            label: verification.toUpperCase(),
            color: verificationColor,
          ),
        ],
      ),
    );
  }
}

class _NoticeBanner extends StatelessWidget {
  const _NoticeBanner({required this.message, required this.onDismiss});

  final String message;
  final VoidCallback onDismiss;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.tertiaryContainer,
      radius: 20,
      padding: const EdgeInsets.fromLTRB(16, 12, 8, 12),
      child: Row(
        children: [
          GlyphIcon(LauncherGlyphs.info, size: 18, color: scheme.tertiary),
          const SizedBox(width: 10),
          Expanded(
            child: Text(
              message,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onTertiaryContainer),
            ),
          ),
          IconButton(
            onPressed: onDismiss,
            icon: GlyphIcon(Glyphs.close, size: 16, color: scheme.tertiary),
            tooltip: 'Dismiss',
          ),
        ],
      ),
    );
  }
}
