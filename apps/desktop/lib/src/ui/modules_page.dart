import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_form.dart';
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
  String _trustMode = '';
  String _root = '';
  String? _error;
  String? _notice;
  var _loading = true;
  var _busy = false;

  LauncherController get _controller => widget.controller;
  bool get _locked => _busy || _controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  Future<void> _load() async {
    final result = await _controller.runCommand(['module', 'list']);
    if (!mounted) return;
    final payload = commandPayload(result);
    final modules = payload == null
        ? _modulesFromFields(result.fields)
        : _modulesFromPayload(payload);
    setState(() {
      _loading = false;
      if (result.succeeded) {
        _modules = modules;
        _trustMode = text(payload?['trustMode']);
        _root = text(payload?['root']);
        _error = null;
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
          signed: boolean(module['signed']),
        ),
    ];
  }

  static List<_CliModule> _modulesFromFields(List<dynamic> fields) {
    const metadata = {'Modules', 'Trust', 'Root', 'Warning'};
    return [
      for (final field in fields)
        if (field is CommandField &&
            field.label.isNotEmpty &&
            !metadata.contains(field.label))
          _CliModule(
            id: field.label,
            version: field.value,
            entry: '',
            assembly: '',
            directory: '',
            permissions: const [],
            signed: false,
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
    });
    final longRunning = command.isLongRunning || command.isExternalHandoff;
    final result = longRunning ? null : await _controller.runCommand(argv);
    if (longRunning) {
      await _controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
    }
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (result != null && !result.succeeded) {
        _error = result.error.isEmpty
            ? 'The core refused ${argv.join(' ')}.'
            : result.error;
      }
      if (verb == 'install' || verb == 'remove') {
        _notice = 'Restart rl and the GUI to load the module.';
      }
    });
    if (result != null && result.succeeded && !longRunning) {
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
                  onPressed: _locked ? null : _load,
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
                      onPressed: _locked ? null : () => _open('install'),
                      child: const Text('Install'),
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
            ],
          ),
        );
      },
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
    required this.signed,
  });

  final String id;
  final String version;
  final String entry;
  final String assembly;
  final String directory;
  final List<String> permissions;
  final bool signed;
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
              ],
            ),
          ),
          const SizedBox(width: 10),
          StatusPill(
            label: module.signed ? 'SIGNED' : 'UNSIGNED',
            color: module.signed ? scheme.primary : scheme.tertiary,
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
