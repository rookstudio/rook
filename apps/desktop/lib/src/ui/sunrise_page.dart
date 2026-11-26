import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';
import 'package:relauncher_desktop/src/ui/theme.dart';

class SunrisePage extends StatefulWidget {
  const SunrisePage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<SunrisePage> createState() => _SunrisePageState();
}

class _SunrisePageState extends State<SunrisePage> {
  final _name = TextEditingController(text: 'Survival');
  Map<String, dynamic> _status = const {};
  List<Map<String, dynamic>> _instances = const [];
  List<Map<String, dynamic>> _versions = const [];
  List<Map<String, dynamic>> _mods = const [];
  bool _loading = true;
  bool _busy = false;
  bool _showAvailable = false;
  bool _offlinePlay = false;
  String? _error;
  int? _seenCommand;

  bool get _locked => _busy || widget.controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final status = await widget.controller.runCommand(['sunrise', 'status']);
    final instances = await widget.controller.runCommand([
      'sunrise',
      'instances',
    ]);
    final versions = await widget.controller.runCommand([
      'sunrise',
      'versions',
      if (_showAvailable) '--available',
    ]);
    if (!mounted) return;
    var statusPayload = commandPayload(status) ?? const <String, dynamic>{};
    var instancePayload = commandPayload(instances);
    var versionPayload = commandPayload(versions);
    if (statusPayload.isEmpty) {
      final fields = fieldMap(status.fields);
      final selectedLabel = fields['Selected instance'] ?? 'none';
      statusPayload = {
        'installation': fields['Installation'] ?? '',
        'build': fields['Build'] == 'none' ? null : fields['Build'],
        'prepared': fields['Prepared'] == 'yes',
        'selectedInstanceId': selectedLabel == 'none'
            ? null
            : selectedLabel.split(' (').last.replaceAll(')', '').trim(),
        'playSession': fields['Play session'] ?? '',
        'next': fields['Next'],
      };
    }
    if (instancePayload == null) {
      final rows = <Map<String, dynamic>>[];
      for (final field in instances.fields) {
        final match = RegExp(r'^(.*) \((.*)\)$').firstMatch(field.label);
        final parts = field.value
            .split(';')
            .map((part) => part.trim())
            .toList();
        rows.add({
          'id': match?.group(2) ?? field.label,
          'name': match?.group(1) ?? field.label,
          'kind': parts.isNotEmpty ? parts[0] : '',
          'version': parts.length > 1 ? parts[1] : '',
          'selected': false,
        });
      }
      instancePayload = {'instances': rows};
    }
    if (versionPayload == null) {
      final rows = <Map<String, dynamic>>[];
      for (final field in versions.fields) {
        final state = field.value.toLowerCase();
        rows.add({
          'tag': field.label,
          'installed': state.contains('installed'),
          'availableHere':
              state.contains('available') || state.contains('installed'),
        });
      }
      versionPayload = {'versions': rows};
    }
    final selected = text(statusPayload['selectedInstanceId']);
    final mods = selected.isEmpty
        ? null
        : await widget.controller.runCommand(['sunrise', 'mods', selected]);
    if (!mounted) return;
    var modRows = objectList(commandPayload(mods ?? versions)?['mods']);
    if (modRows.isEmpty && mods != null) {
      modRows = [
        for (final field in mods.fields)
          {
            'title': field.label.split(' (').first,
            'slug': field.label.contains(' (')
                ? field.label.split(' (').last.replaceAll(')', '')
                : '',
            'version': field.value.split(',').first.trim(),
            'source': field.value.contains(',')
                ? field.value.split(',').skip(1).join(',').trim()
                : '',
          },
      ];
    }
    setState(() {
      _status = statusPayload;
      _instances = objectList(
        instancePayload?['instances'] ?? statusPayload['instances'],
      );
      _versions = objectList(versionPayload?['versions']);
      _mods = modRows;
      _loading = false;
      if (!status.succeeded) _error = status.error;
      if (!instances.succeeded) _error = instances.error;
    });
  }

  Future<bool> _run(List<String> argv, {bool start = false}) async {
    setState(() {
      _busy = true;
      _error = null;
    });
    if (start) {
      await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
      if (mounted) setState(() => _busy = false);
      return true;
    }
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return result.succeeded;
    setState(() {
      _busy = false;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) {
      await _load();
      await widget.controller.refresh();
    }
    return result.succeeded;
  }

  Future<void> _remove(Map<String, dynamic> instance) async {
    final id = text(instance['id']);
    if (id.isEmpty) return;
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _RemoveReview(instance: instance),
    );
    if (approved == true) await _run(['sunrise', 'remove', id]);
  }

  Future<void> _play(Map<String, dynamic> instance) async {
    final id = text(instance['id']);
    if (id.isEmpty) return;
    final account = selectedAccount(widget.controller.overview);
    final online = !_offlinePlay && account != null && !account.offline;
    final argv = <String>['sunrise', 'play', id];
    if (!online) {
      argv.addAll([
        '--offline',
        '--username',
        account?.username.isNotEmpty == true ? account!.username : 'Player',
      ]);
    }
    argv.add('--allow-launch');
    await _run(argv, start: true);
  }

  @override
  Widget build(BuildContext context) {
    final marker = widget.controller.lastCommand?.hashCode;
    if (marker != null &&
        marker != _seenCommand &&
        !widget.controller.operationRunning) {
      _seenCommand = marker;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _load();
      });
    }
    final scheme = context.colorScheme;
    final build = text(_status['build']);
    final prepared = boolean(_status['prepared']);
    final selectedId = text(_status['selectedInstanceId']);
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // SUNRISE',
                title: 'Sunrise',
                subtitle:
                    'A second game module with the same install, consent, account and '
                    'supervised launch contracts as Minecraft.',
                trailing: wide
                    ? StatusPill(
                        label: prepared ? 'READY' : 'SETUP NEEDED',
                        color: prepared ? scheme.primary : scheme.tertiary,
                        icon: LauncherGlyphs.sun,
                      )
                    : null,
              ),
              if (widget.controller.error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: widget.controller.error!,
                  onDismiss: widget.controller.dismissError,
                ),
              ],
              if (_error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: _error!,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              const SizedBox(height: 22),
              if (_loading)
                const LinearProgressIndicator(minHeight: 3)
              else ...[
                _statusCard(context, build, prepared, selectedId),
                const SizedBox(height: 18),
                SectionHeader(
                  title: 'Instances',
                  caption: _instances.isEmpty
                      ? 'No Sunrise instance exists yet.'
                      : 'Play, select or remove a local instance.',
                  trailing: SizedBox(
                    width: 210,
                    child: Row(
                      children: [
                        Expanded(
                          child: TextField(
                            controller: _name,
                            decoration: const InputDecoration(
                              hintText: 'New instance',
                              isDense: true,
                            ),
                          ),
                        ),
                        const SizedBox(width: 6),
                        FilledButton(
                          onPressed: _locked
                              ? null
                              : () => _run([
                                  'sunrise',
                                  'create',
                                  _name.text.trim(),
                                ]),
                          child: const Text('Create'),
                        ),
                      ],
                    ),
                  ),
                ),
                const SizedBox(height: 10),
                if (_instances.isEmpty)
                  const EmptyState(
                    title: 'No Sunrise instances',
                    body: 'Create one above. The game folder stays when a record is removed.',
                    icon: LauncherGlyphs.sun,
                  )
                else
                  for (final instance in _instances) ...[
                    _SunriseInstanceRow(
                      instance: instance,
                      busy: _busy,
                      onPlay: () => _play(instance),
                      onSelect: () =>
                          _run(['sunrise', 'select', text(instance['id'])]),
                      onRemove: () => _remove(instance),
                    ),
                    const SizedBox(height: 9),
                  ],
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Builds',
                  caption: _showAvailable
                      ? 'Every published build and whether it runs here.'
                      : 'Installed builds. Toggle to ask the release source.',
                  trailing: TextButton(
                    onPressed: _locked
                        ? null
                        : () async {
                            setState(() => _showAvailable = !_showAvailable);
                            await _load();
                          },
                    child: Text(
                      _showAvailable ? 'Installed only' : 'Show available',
                    ),
                  ),
                ),
                const SizedBox(height: 10),
                if (_versions.isEmpty)
                  Text(
                    'No build information returned.',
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
                      vertical: 8,
                    ),
                    child: Column(
                      children: [
                        for (final version in _versions)
                          _VersionRow(
                            version: version,
                            onInstall: () => _run([
                              'sunrise',
                              'install',
                              '--build',
                              text(version['tag']),
                            ], start: true),
                            onPrepare: () => _run([
                              'sunrise',
                              'prepare',
                              '--build',
                              text(version['tag']),
                            ], start: true),
                          ),
                      ],
                    ),
                  ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Mods',
                  caption: selectedId.isEmpty
                      ? 'Select an instance to list its local .smod content.'
                      : 'Local mods in $selectedId.',
                ),
                const SizedBox(height: 10),
                if (_mods.isEmpty)
                  Text(
                    selectedId.isEmpty
                        ? 'No selected Sunrise instance.'
                        : 'No Sunrise mods installed in $selectedId.',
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
                      vertical: 8,
                    ),
                    child: Column(
                      children: [
                        for (final mod in _mods)
                          Padding(
                            padding: const EdgeInsets.symmetric(vertical: 5),
                            child: Row(
                              children: [
                                Expanded(
                                  child: Column(
                                    crossAxisAlignment:
                                        CrossAxisAlignment.start,
                                    children: [
                                      Text(
                                        text(mod['title']),
                                        style: AppTextStyle.footnote.of(
                                          context,
                                          emphasized: true,
                                        ),
                                      ),
                                      Text(
                                        '${text(mod['slug'])} · ${text(mod['source'])}',
                                        style: AppTextStyle.caption1
                                            .of(context)
                                            .copyWith(
                                              color: scheme.onSurfaceVariant,
                                            ),
                                      ),
                                    ],
                                  ),
                                ),
                                MonoLabel(text(mod['version'])),
                              ],
                            ),
                          ),
                      ],
                    ),
                  ),
                const SizedBox(height: 22),
                CommandFeed(
                  controller: widget.controller,
                  empty: 'Sunrise setup and sign-in output appears here while it runs.',
                ),
              ],
            ],
          ),
        );
      },
    );
  }

  Widget _statusCard(
    BuildContext context,
    String build,
    bool prepared,
    String selectedId,
  ) {
    final scheme = context.colorScheme;
    final session = text(_status['playSession']);
    return Card(
      fill: const Color(0xFF24160F),
      radius: 28,
      padding: const EdgeInsets.all(22),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const GameMark(gameId: 'eco:sunrise', size: 46),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      build.isEmpty ? 'No build installed' : 'Sunrise $build',
                      style: AppTextStyle.title2
                          .of(context, emphasized: true)
                          .copyWith(color: const Color(0xFFFFF3E8)),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      prepared ? 'Resources prepared · $session' : 'Install a build and prepare its resources from Mojang files.',
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: const Color(0xFFE3C8B4)),
                    ),
                  ],
                ),
              ),
              StatusPill(
                label: prepared ? 'READY' : 'SETUP',
                color: prepared ? scheme.primary : launcherWarm,
              ),
            ],
          ),
          const SizedBox(height: 16),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              FilledButton.icon(
                onPressed: _locked
                    ? null
                    : () => _run(['sunrise', 'setup'], start: true),
                icon: GlyphIcon(LauncherGlyphs.download, size: 15),
                label: const Text('Install & prepare'),
              ),
              OutlinedButton(
                onPressed: _locked
                    ? null
                    : () => _run(['sunrise', 'install'], start: true),
                child: const Text('Install newest'),
              ),
              OutlinedButton(
                onPressed: _locked
                    ? null
                    : () => _run(['sunrise', 'prepare'], start: true),
                child: const Text('Prepare'),
              ),
              OutlinedButton(
                onPressed: _locked ? null : _load,
                child: const Text('Refresh'),
              ),
            ],
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Switch(
                value: _offlinePlay,
                onChanged: _busy
                    ? null
                    : (value) => setState(() => _offlinePlay = value),
              ),
              const SizedBox(width: 8),
              Text(
                _offlinePlay
                    ? 'Play offline with a local name'
                    : 'Use the selected account if it has a Mojang session',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: const Color(0xFFE3C8B4)),
              ),
            ],
          ),
          if (selectedId.isNotEmpty) ...[
            const SizedBox(height: 8),
            Text(
              'Selected instance: $selectedId',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(
                    color: const Color(0xFFE3C8B4),
                    fontFamily: 'monospace',
                  ),
            ),
          ],
        ],
      ),
    );
  }
}

class _SunriseInstanceRow extends StatelessWidget {
  const _SunriseInstanceRow({
    required this.instance,
    required this.busy,
    required this.onPlay,
    required this.onSelect,
    required this.onRemove,
  });

  final Map<String, dynamic> instance;
  final bool busy;
  final VoidCallback onPlay;
  final VoidCallback onSelect;
  final VoidCallback onRemove;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final selected = boolean(instance['selected']);
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(16, 14, 10, 14),
      child: Row(
        children: [
          const GameMark(gameId: 'eco:sunrise', size: 40),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(
                      child: Text(
                        text(instance['name']),
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.headline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    if (selected) ...[
                      const SizedBox(width: 8),
                      StatusPill(label: 'DEFAULT', color: launcherWarm),
                    ],
                  ],
                ),
                const SizedBox(height: 3),
                Text(
                  '${text(instance['id'])} · ${text(instance['version'])} · '
                  '${text(instance['kind'])}',
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          if (!selected)
            TextButton(
              onPressed: busy ? null : onSelect,
              child: const Text('Select'),
            ),
          TextButton(
            onPressed: busy ? null : onRemove,
            child: const Text('Remove'),
          ),
          FilledButton.icon(
            onPressed: busy ? null : onPlay,
            icon: GlyphIcon(LauncherGlyphs.play, size: 15),
            label: const Text('Play'),
          ),
        ],
      ),
    );
  }
}

class _VersionRow extends StatelessWidget {
  const _VersionRow({
    required this.version,
    required this.onInstall,
    required this.onPrepare,
  });

  final Map<String, dynamic> version;
  final VoidCallback onInstall;
  final VoidCallback onPrepare;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final installed = boolean(version['installed']);
    final selected = boolean(version['selected']);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 5),
      child: Row(
        children: [
          StatusDot(
            color: selected
                ? launcherWarm
                : installed
                ? scheme.primary
                : scheme.outline,
            size: 6,
          ),
          const SizedBox(width: 9),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  text(version['tag']),
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                Text(
                  '${text(version['date'])}'
                  '${installed ? ' · installed' : ''}'
                  '${boolean(version['prerelease']) ? ' · prerelease' : ''}'
                  '${boolean(version['availableHere']) ? '' : ' · unsupported platform'}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          if (!installed)
            TextButton(onPressed: onInstall, child: const Text('Install')),
          if (installed)
            TextButton(onPressed: onPrepare, child: const Text('Prepare')),
        ],
      ),
    );
  }
}

class _RemoveReview extends StatelessWidget {
  const _RemoveReview({required this.instance});

  final Map<String, dynamic> instance;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Remove ${text(instance['name'])}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'The launcher removes its instance record. The game folder on disk stays '
            'where it is, so saves are not deleted.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
          ),
          const SizedBox(height: 20),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Remove record'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
