import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

/// The signed registry's discover surface. It shows modules, not commands: a
/// game appears here because the registry offers it, not because Dart knows a
/// game name. Optional providers and tools are separate offers the user chooses.
class RegistryPage extends StatefulWidget {
  const RegistryPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<RegistryPage> createState() => _RegistryPageState();
}

class _RegistryPageState extends State<RegistryPage> {
  final _registry = TextEditingController();
  List<_RegistryEntry> _entries = const [];
  List<_RegistrySource> _sources = const [];
  String _name = '';
  String _source = '';
  String _warning = '';
  String? _error;
  String? _notice;
  var _stale = false;
  var _loading = true;
  var _busy = false;

  LauncherController get _controller => widget.controller;
  bool get _locked => _busy || _controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _registry.dispose();
    super.dispose();
  }

  List<String> _listArgv() {
    final source = _registry.text.trim();
    return [
      'module',
      'registry',
      'list',
      if (source.isNotEmpty) '--registry',
      if (source.isNotEmpty) source,
    ];
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    final result = await _controller.runCommand(_listArgv());
    if (!mounted) return;
    final payload = commandPayload(result);
    setState(() {
      _loading = false;
      if (!result.succeeded || payload == null) {
        _entries = const [];
        _sources = const [];
        _error = result.error.isEmpty
            ? 'The registry command returned no typed payload.'
            : result.error;
        return;
      }

      _name = text(payload['name']);
      _source = text(payload['source']);
      _warning = text(payload['warning']);
      _stale = boolean(payload['stale']);
      _sources = [
        for (final item in objectList(payload['sources']))
          _RegistrySource(
            name: text(item['name']),
            source: text(item['source']),
            stale: boolean(item['stale']),
            warning: text(item['warning']),
          ),
      ];
      _entries = [
        for (final item in objectList(payload['modules']))
          _RegistryEntry(
            id: text(item['id']),
            version: text(item['version']),
            kind: text(item['kind']),
            displayName: text(item['displayName']),
            summary: text(item['summary']),
            optional: boolean(item['optional']),
            isDefault: boolean(item['default']),
            group: text(item['group']),
            tags: [
              for (final tag in (item['tags'] as List? ?? const []))
                if (tag is String) tag,
            ],
            dependencies: [
              for (final dependency
                  in (item['dependencies'] as List? ?? const []))
                if (dependency is String) dependency,
            ],
            packageUrl: text(item['packageUrl']),
            sha256: text(item['sha256']),
            license: text(item['license']),
            installed: boolean(item['installed']),
            installedVersion: text(item['installedVersion']),
            updateAvailable: boolean(item['updateAvailable']),
          ),
      ];
      _error = null;
    });
  }

  Future<void> _install(_RegistryEntry entry) async {
    if (_locked) return;
    final argv = [
      'module',
      'registry',
      'install',
      entry.id,
      if (_registry.text.trim().isNotEmpty) '--registry',
      if (_registry.text.trim().isNotEmpty) _registry.text.trim(),
    ];
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    try {
      await _controller.startCommand(argv, label: 'Install ${entry.displayName}');
      final result = _controller.lastCommand;
      if (!mounted) return;
      setState(() {
        if (result?.succeeded ?? false) {
          _notice = '${entry.displayName} installed. It is available to the next command.';
        } else {
          _error = result?.error.isNotEmpty == true
              ? result!.error
              : 'The registry install failed.';
        }
      });
      await _load();
      await _controller.refresh();
    } catch (exception) {
      if (mounted) setState(() => _error = '$exception');
    } finally {
      if (mounted) setState(() => _busy = false);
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
                eyebrow: 'RELAUNCHER // DISCOVER',
                title: 'Discover',
                subtitle:
                    'Games and optional modules offered by the signed registry index. '
                    'Install only what you need; third-party modules can still be installed manually.',
                trailing: TextButton(
                  onPressed: _locked ? null : _load,
                  child: const Text('Refresh'),
                ),
              ),
              const SizedBox(height: 18),
              TextField(
                controller: _registry,
                decoration: const InputDecoration(
                  hintText: 'Registry index or child URL; leave empty for the official source',
                ),
                onSubmitted: (_) => _load(),
              ),
              if (_source.isNotEmpty) ...[
                const SizedBox(height: 8),
                SelectableText(
                  _source,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
              if (_sources.isNotEmpty) ...[
                const SizedBox(height: 10),
                Wrap(
                  spacing: 8,
                  runSpacing: 6,
                  children: [
                    for (final source in _sources)
                      _RegistrySourceChip(source: source),
                  ],
                ),
              ],
              if (_warning.isNotEmpty) ...[
                const SizedBox(height: 14),
                _Banner(message: _warning, error: false),
              ],
              if (_stale) ...[
                const SizedBox(height: 10),
                const _Banner(
                  message: 'The cached registry is past its expiry and is being used within the offline grace period.',
                  error: false,
                ),
              ],
              if (_error != null) ...[
                const SizedBox(height: 14),
                ErrorBanner(
                  message: _error!,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              if (_notice != null) ...[
                const SizedBox(height: 14),
                _Banner(message: _notice!, error: false),
              ],
              const SizedBox(height: 22),
              SectionHeader(
                title: _name.isEmpty ? 'Registry' : _name,
                caption: _loading
                    ? 'Fetching the signed registry...'
                    : '${_entries.length} offers · choose a game or an optional module',
              ),
              const SizedBox(height: 10),
              if (_loading)
                const LinearProgressIndicator(minHeight: 3)
              else if (_entries.isEmpty)
                const EmptyState(
                  title: 'Nothing offered',
                  body: 'The registry is empty or could not be read. Check the source above.',
                  icon: LauncherGlyphs.library,
                )
              else
                for (final entry in _entries) ...[
                  _RegistryCard(
                    entry: entry,
                    locked: _locked,
                    onInstall: () => _install(entry),
                  ),
                  const SizedBox(height: 10),
                ],
            ],
          ),
        );
      },
    );
  }
}

class _RegistrySource {
  const _RegistrySource({
    required this.name,
    required this.source,
    required this.stale,
    required this.warning,
  });

  final String name;
  final String source;
  final bool stale;
  final String warning;
}

class _RegistrySourceChip extends StatelessWidget {
  const _RegistrySourceChip({required this.source});

  final _RegistrySource source;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final label = source.name.isEmpty ? source.source : source.name;
    return Tooltip(
      message: [
        source.source,
        if (source.warning.isNotEmpty) source.warning,
      ].where((part) => part.isNotEmpty).join(String.fromCharCode(10)),
      child: Container(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
        decoration: ShapeDecoration(
          color: scheme.surfaceContainerHighest,
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(999),
          ),
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            MonoLabel(
              source.stale ? 'CACHED' : 'FRESH',
              size: 8,
              color: source.stale ? scheme.tertiary : scheme.primary,
            ),
            const SizedBox(width: 7),
            Text(
              label,
              style: AppTextStyle.caption2
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
        ),
      ),
    );
  }
}

class _RegistryEntry {
  const _RegistryEntry({
    required this.id,
    required this.version,
    required this.kind,
    required this.displayName,
    required this.summary,
    required this.optional,
    required this.isDefault,
    required this.group,
    required this.tags,
    required this.dependencies,
    required this.packageUrl,
    required this.sha256,
    required this.license,
    required this.installed,
    required this.installedVersion,
    required this.updateAvailable,
  });

  final String id;
  final String version;
  final String kind;
  final String displayName;
  final String summary;
  final bool optional;
  final bool isDefault;
  final String group;
  final List<String> tags;
  final List<String> dependencies;
  final String packageUrl;
  final String sha256;
  final String license;
  final bool installed;
  final String installedVersion;
  final bool updateAvailable;

  String get actionLabel {
    if (updateAvailable) return 'Update';
    if (installed) return 'Installed';
    return optional ? 'Install optional' : 'Install';
  }
}

class _RegistryCard extends StatelessWidget {
  const _RegistryCard({
    required this.entry,
    required this.locked,
    required this.onInstall,
  });

  final _RegistryEntry entry;
  final bool locked;
  final VoidCallback onInstall;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.fromLTRB(16, 14, 12, 14),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 42,
            height: 42,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.12),
              shape: AppShape.full,
            ),
            child: GlyphIcon(
              entry.kind == 'game' ? LauncherGlyphs.gamepad : LauncherGlyphs.sparkle,
              size: 19,
              color: scheme.primary,
            ),
          ),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Wrap(
                  spacing: 8,
                  runSpacing: 4,
                  crossAxisAlignment: WrapCrossAlignment.center,
                  children: [
                    Text(
                      entry.displayName,
                      style: AppTextStyle.subheadline.of(context, emphasized: true),
                    ),
                    Text(
                      entry.version,
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                    if (entry.kind.isNotEmpty)
                      MonoLabel(entry.kind.toUpperCase(), size: 8.5, color: scheme.tertiary),
                    if (entry.optional)
                      MonoLabel('OPTIONAL', size: 8.5, color: scheme.secondary),
                    if (entry.isDefault)
                      MonoLabel('DEFAULT', size: 8.5, color: scheme.primary),
                    if (entry.installed)
                      MonoLabel('INSTALLED', size: 8.5, color: scheme.primary),
                  ],
                ),
                const SizedBox(height: 4),
                Text(
                  entry.summary,
                  style: AppTextStyle.body.of(context).copyWith(
                    color: scheme.onSurfaceVariant,
                  ),
                ),
                if (entry.dependencies.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Text(
                    'Requires ${entry.dependencies.join(', ')}',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
                if (entry.tags.isNotEmpty || entry.group.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Text(
                    [
                      if (entry.group.isNotEmpty) entry.group,
                      ...entry.tags,
                    ].join(' · '),
                    style: AppTextStyle.caption2
                        .of(context)
                        .copyWith(color: scheme.tertiary),
                  ),
                ],
              ],
            ),
          ),
          const SizedBox(width: 10),
          TextButton(
            onPressed: locked || (entry.installed && !entry.updateAvailable)
                ? null
                : onInstall,
            child: Text(entry.actionLabel),
          ),
        ],
      ),
    );
  }
}

class _Banner extends StatelessWidget {
  const _Banner({required this.message, required this.error});

  final String message;
  final bool error;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: (error ? scheme.errorContainer : scheme.tertiaryContainer),
      radius: 16,
      padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          GlyphIcon(
            LauncherGlyphs.info,
            size: 16,
            color: error ? scheme.error : scheme.tertiary,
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
