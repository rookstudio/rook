import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

Future<bool?> showInstanceConfigure(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) {
  return showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) =>
        _ConfigureSheet(controller: controller, instance: instance),
  );
}

class _ConfigureSheet extends StatefulWidget {
  const _ConfigureSheet({required this.controller, required this.instance});

  final LauncherController controller;
  final Instance instance;

  @override
  State<_ConfigureSheet> createState() => _ConfigureSheetState();
}

class _ConfigureSheetState extends State<_ConfigureSheet> {
  late final _min = TextEditingController(
    text: widget.instance.launch.minimumMemoryMib.toString(),
  );
  late final _max = TextEditingController(
    text: widget.instance.launch.maximumMemoryMib.toString(),
  );
  late final _width = TextEditingController(
    text: widget.instance.launch.window.width.toString(),
  );
  late final _height = TextEditingController(
    text: widget.instance.launch.window.height.toString(),
  );
  late final _server = TextEditingController(
    text: widget.instance.launch.server.address,
  );
  late final _port = TextEditingController(
    text: widget.instance.launch.server.port == 0
        ? ''
        : widget.instance.launch.server.port.toString(),
  );
  late final _jvm = TextEditingController(
    text: widget.instance.launch.extraJvmArguments.join(' '),
  );
  late final _env = TextEditingController(
    text: widget.instance.launch.environmentVariables.entries
        .map((entry) => '${entry.key}=${entry.value}')
        .join(','),
  );
  late final _pre = TextEditingController(
    text: widget.instance.launch.preLaunchCommand,
  );
  late final _post = TextEditingController(
    text: widget.instance.launch.postExitCommand,
  );
  late bool _fullscreen = widget.instance.launch.window.fullscreen;
  var _busy = false;
  String? _error;

  @override
  void dispose() {
    for (final controller in [
      _min,
      _max,
      _width,
      _height,
      _server,
      _port,
      _jvm,
      _env,
      _pre,
      _post,
    ]) {
      controller.dispose();
    }
    super.dispose();
  }

  Future<void> _save() async {
    if (_busy) return;
    final argv = <String>[
      'minecraft',
      'instance',
      'configure',
      widget.instance.id,
    ];
    void number(String flag, TextEditingController field) {
      final value = int.tryParse(field.text.trim());
      if (value != null && value > 0) argv.addAll([flag, value.toString()]);
    }

    number('--min-memory', _min);
    number('--max-memory', _max);
    number('--width', _width);
    number('--height', _height);
    if (_server.text.trim().isNotEmpty) {
      argv.addAll(['--server', _server.text.trim()]);
      final port = int.tryParse(_port.text.trim());
      if (port != null && port > 0) argv.addAll(['--port', port.toString()]);
    }
    argv.add(_fullscreen ? '--fullscreen' : '--windowed');
    if (_jvm.text.trim().isNotEmpty) {
      argv.addAll(['--jvm-args', _jvm.text.trim()]);
    }
    if (_env.text.trim().isNotEmpty) {
      argv.addAll(['--env', _env.text.trim()]);
    }
    if (_pre.text.trim().isNotEmpty) {
      argv.addAll(['--pre-launch', _pre.text.trim()]);
    }
    if (_post.text.trim().isNotEmpty) {
      argv.addAll(['--post-exit', _post.text.trim()]);
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _error = result.error;
      });
      return;
    }
    await widget.controller.refresh();
    if (mounted) Navigator.of(context).pop(true);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: widget.instance.gameId, size: 46),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Launch settings',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      widget.instance.name,
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 20),
          _pair(
            context,
            _field('Minimum memory (MiB)', _min),
            _field('Maximum memory (MiB)', _max),
          ),
          const SizedBox(height: 12),
          _pair(
            context,
            _field('Window width', _width),
            _field('Window height', _height),
          ),
          const SizedBox(height: 12),
          _pair(
            context,
            _field('Server address', _server),
            _field('Server port', _port),
          ),
          const SizedBox(height: 12),
          Row(
            children: [
              Expanded(
                child: Text(
                  'Fullscreen',
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
              ),
              Switch(
                value: _fullscreen,
                onChanged: _busy
                    ? null
                    : (value) => setState(() => _fullscreen = value),
              ),
            ],
          ),
          const SizedBox(height: 12),
          _field('Extra JVM arguments', _jvm),
          const SizedBox(height: 12),
          _field('Environment (NAME=VALUE, comma-separated)', _env),
          const SizedBox(height: 12),
          _field('Pre-launch command', _pre),
          const SizedBox(height: 12),
          _field('Post-exit command', _post),
          if (_error != null) ...[
            const SizedBox(height: 12),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          const SizedBox(height: 20),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: _busy
                      ? null
                      : () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(
                  onPressed: _busy ? null : _save,
                  child: Text(_busy ? 'Saving' : 'Save settings'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }

  static Widget _pair(BuildContext context, Widget left, Widget right) => Row(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      Expanded(child: left),
      const SizedBox(width: 10),
      Expanded(child: right),
    ],
  );

  Widget _field(String label, TextEditingController controller) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: AppTextStyle.caption1
              .of(context)
              .copyWith(color: context.colorScheme.onSurfaceVariant),
        ),
        const SizedBox(height: 4),
        TextField(
          controller: controller,
          keyboardType: TextInputType.text,
          decoration: const InputDecoration(isDense: true),
        ),
      ],
    );
  }
}

Future<bool?> showInstanceRename(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) {
  return showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) =>
        _RenameSheet(controller: controller, instance: instance),
  );
}

class _RenameSheet extends StatefulWidget {
  const _RenameSheet({required this.controller, required this.instance});

  final LauncherController controller;
  final Instance instance;

  @override
  State<_RenameSheet> createState() => _RenameSheetState();
}

class _RenameSheetState extends State<_RenameSheet> {
  late final _name = TextEditingController(text: widget.instance.name);
  var _busy = false;
  String? _error;

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    final name = _name.text.trim();
    if (name.isEmpty || _busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'instance',
      'rename',
      widget.instance.id,
      name,
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _error = result.error;
      });
      return;
    }
    await widget.controller.refresh();
    if (mounted) Navigator.of(context).pop(true);
  }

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
            'Rename instance',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _name,
            textInputAction: TextInputAction.done,
            onSubmitted: (_) => _save(),
            decoration: const InputDecoration(hintText: 'New name'),
          ),
          if (_error != null) ...[
            const SizedBox(height: 8),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          ],
          const SizedBox(height: 18),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: _busy
                      ? null
                      : () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: FilledButton(
                  onPressed: _busy ? null : _save,
                  child: Text(_busy ? 'Renaming' : 'Rename'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

Future<void> showInstanceSnapshots(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) {
  return showSheet<void>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) =>
        _SnapshotsSheet(controller: controller, instance: instance),
  );
}

class _SnapshotsSheet extends StatefulWidget {
  const _SnapshotsSheet({required this.controller, required this.instance});

  final LauncherController controller;
  final Instance instance;

  @override
  State<_SnapshotsSheet> createState() => _SnapshotsSheetState();
}

class _SnapshotsSheetState extends State<_SnapshotsSheet> {
  final _label = TextEditingController();
  List<Map<String, dynamic>> _snapshots = const [];
  var _loading = true;
  var _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _label.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final result = await widget.controller.runCommand([
      'minecraft',
      'snapshot',
      'list',
      widget.instance.id,
    ]);
    if (!mounted) return;
    final payload = commandPayload(result);
    final snapshots = objectList(payload?['snapshots']);
    setState(() {
      _snapshots = snapshots;
      _loading = false;
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _create() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final argv = ['minecraft', 'snapshot', 'create', widget.instance.id];
    if (_label.text.trim().isNotEmpty) {
      argv.addAll(['--label', _label.text.trim()]);
    }
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) await _load();
  }

  Future<void> _restore(Map<String, dynamic> snapshot) async {
    final id = text(snapshot['snapshotId']);
    if (id.isEmpty || _busy) return;
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _SnapshotConfirm(
        title: 'Restore $id?',
        body:
            'This overwrites the current saves, config, screenshots and '
            'resource packs. A safety snapshot of the current state is taken '
            'first, so the restore is itself reversible.',
        action: 'Restore snapshot',
      ),
    );
    if (approved != true || !mounted) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'snapshot',
      'restore',
      id,
      widget.instance.id,
      '--yes',
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) await widget.controller.refresh();
  }

  Future<void> _delete(Map<String, dynamic> snapshot) async {
    final id = text(snapshot['snapshotId']);
    if (id.isEmpty || _busy) return;
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _SnapshotConfirm(
        title: 'Delete $id?',
        body:
            'This forgets the restore point. Its captured bytes stay in the '
            'content store until a collection reclaims them.',
        action: 'Delete snapshot',
      ),
    );
    if (approved != true || !mounted) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'snapshot',
      'delete',
      id,
      widget.instance.id,
      '--yes',
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) await _load();
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: widget.instance.gameId, size: 46),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Snapshots',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      '${widget.instance.name} · saves, config and resource packs',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 18),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _label,
                  decoration: const InputDecoration(
                    hintText: 'Optional label, for example pre-update',
                  ),
                ),
              ),
              const SizedBox(width: 10),
              FilledButton(
                onPressed: _busy ? null : _create,
                child: const Text('Create'),
              ),
            ],
          ),
          if (_error != null) ...[
            const SizedBox(height: 10),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          const SizedBox(height: 18),
          if (_loading)
            const LinearProgressIndicator(minHeight: 3)
          else if (_snapshots.isEmpty)
            Text(
              'No snapshots yet. A restore first captures the current state, '
              'so every restore is reversible.',
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            )
          else
            for (final snapshot in _snapshots) ...[
              _SnapshotRow(
                snapshot: snapshot,
                busy: _busy,
                onRestore: () => _restore(snapshot),
                onDelete: () => _delete(snapshot),
              ),
              const SizedBox(height: 8),
            ],
          const SizedBox(height: 14),
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('Close'),
          ),
        ],
      ),
    );
  }
}

class _SnapshotRow extends StatelessWidget {
  const _SnapshotRow({
    required this.snapshot,
    required this.busy,
    required this.onRestore,
    required this.onDelete,
  });

  final Map<String, dynamic> snapshot;
  final bool busy;
  final VoidCallback onRestore;
  final VoidCallback onDelete;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final automatic = boolean(snapshot['automatic']);
    final label = text(snapshot['label']);
    return Card(
      fill: scheme.surfaceContainer,
      radius: 18,
      padding: const EdgeInsets.fromLTRB(14, 10, 6, 10),
      child: Row(
        children: [
          GlyphIcon(
            automatic ? LauncherGlyphs.checkCircle : LauncherGlyphs.folder,
            size: 17,
            color: automatic ? scheme.secondary : scheme.primary,
          ),
          const SizedBox(width: 10),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  text(snapshot['snapshotId']),
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                const SizedBox(height: 2),
                Text(
                  '${text(snapshot['createdUtc'])} · '
                  '${integer(snapshot['files'])} files · '
                  '${formatBytes(integer(snapshot['bytes']))}'
                  '${label.isEmpty ? '' : ' · $label'}'
                  '${automatic ? ' · automatic' : ''}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          TextButton(
            onPressed: busy ? null : onRestore,
            child: const Text('Restore'),
          ),
          IconButton(
            onPressed: busy ? null : onDelete,
            icon: GlyphIcon(LauncherGlyphs.trash, size: 16),
            tooltip: 'Delete snapshot',
          ),
        ],
      ),
    );
  }
}

Future<void> showInstancePacks(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) {
  return showSheet<void>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) =>
        _PacksSheet(controller: controller, instance: instance),
  );
}

class _PacksSheet extends StatefulWidget {
  const _PacksSheet({required this.controller, required this.instance});

  final LauncherController controller;
  final Instance instance;

  @override
  State<_PacksSheet> createState() => _PacksSheetState();
}

class _PacksSheetState extends State<_PacksSheet> {
  final _import = TextEditingController();
  final _export = TextEditingController();
  var _format = 'mrpack';
  var _allowMetadata = false;
  var _busy = false;
  CommandResult? _result;
  String? _error;

  @override
  void dispose() {
    _import.dispose();
    _export.dispose();
    super.dispose();
  }

  Future<void> _inspect() async {
    final path = _import.text.trim();
    if (path.isEmpty || _busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'pack',
      'inspect',
      path,
      if (_allowMetadata) ...['--allow-sources', 'all'],
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _importPack() async {
    final path = _import.text.trim();
    if (path.isEmpty || _busy) return;
    await widget.controller.startCommand([
      'minecraft',
      'pack',
      'import',
      path,
      '--instance',
      widget.instance.id,
      '--allow-sources',
      'all',
    ], label: 'Import pack into ${widget.instance.name}');
    if (mounted) Navigator.of(context).pop();
  }

  Future<void> _exportPack() async {
    final path = _export.text.trim();
    if (path.isEmpty || _busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'pack',
      'export',
      widget.instance.id,
      path,
      '--format',
      _format,
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: widget.instance.gameId, size: 46),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Packs · ${widget.instance.name}',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      'Inspect, import or export mrpack, Prism and CurseForge archives.',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 18),
          const MonoLabel('IMPORT OR INSPECT'),
          const SizedBox(height: 6),
          TextField(
            controller: _import,
            decoration: const InputDecoration(
              hintText: '/path/to/modpack.mrpack',
            ),
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              Switch(
                value: _allowMetadata,
                onChanged: _busy
                    ? null
                    : (value) => setState(() => _allowMetadata = value),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  'Allow CurseForge metadata reads while inspecting',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ),
            ],
          ),
          const SizedBox(height: 8),
          Wrap(
            spacing: 8,
            children: [
              OutlinedButton(
                onPressed: _busy ? null : _inspect,
                child: const Text('Inspect'),
              ),
              FilledButton.icon(
                onPressed: _busy ? null : _importPack,
                icon: GlyphIcon(LauncherGlyphs.download, size: 15),
                label: const Text('Import with all sources'),
              ),
            ],
          ),
          const SizedBox(height: 18),
          const MonoLabel('EXPORT'),
          const SizedBox(height: 6),
          TextField(
            controller: _export,
            decoration: const InputDecoration(
              hintText: '/path/to/output.mrpack',
            ),
          ),
          const SizedBox(height: 8),
          Wrap(
            spacing: 6,
            children: [
              for (final format in const ['mrpack', 'prism', 'curseforge'])
                Chip(
                  label: format,
                  selected: _format == format,
                  onPressed: () => setState(() => _format = format),
                ),
            ],
          ),
          const SizedBox(height: 8),
          Align(
            alignment: Alignment.centerLeft,
            child: OutlinedButton(
              onPressed: _busy ? null : _exportPack,
              child: const Text('Export'),
            ),
          ),
          if (_error != null) ...[
            const SizedBox(height: 10),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          if (_result != null) ...[
            const SizedBox(height: 14),
            CommandResultCard(result: _result!, title: 'Pack result'),
          ],
          const SizedBox(height: 12),
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('Close'),
          ),
        ],
      ),
    );
  }
}

Future<void> showInstanceRepair(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) async {
  final approved = await showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _RepairReview(instance: instance),
  );
  if (approved == true) {
    await controller.startCommand([
      'minecraft',
      'instance',
      'repair',
      instance.id,
      '--allow-sources',
      'all',
    ], label: 'Repair ${instance.name}');
  }
}

class _RepairReview extends StatelessWidget {
  const _RepairReview({required this.instance});

  final Instance instance;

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
            'Repair ${instance.name}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'The launcher re-verifies the instance and restores anything missing or '
            'corrupt. Downloads may reach Mojang and the loader publisher; user-owned '
            'files stay protected.',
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
                  child: const Text('Repair with all sources'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

Future<bool?> showStoreCollect(
  BuildContext context,
  LauncherController controller,
) async {
  final dry = await controller.runCommand(['minecraft', 'store', 'collect']);
  if (!context.mounted) return false;
  final approved = await showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _StoreReview(result: dry),
  );
  if (approved != true) return false;
  final swept = await controller.runCommand([
    'minecraft',
    'store',
    'collect',
    '--yes',
  ], reportFailure: true);
  return swept.succeeded;
}

class _StoreReview extends StatelessWidget {
  const _StoreReview({required this.result});

  final CommandResult result;

  @override
  Widget build(BuildContext context) {
    final payload = result.payloadJson;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Collect the content store',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'Only blobs no instance, pack, mod set, runtime or snapshot still names '
            'are deleted. Reachable blobs are never touched; if the reachable set '
            'cannot be derived, nothing is deleted.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(
                  color: context.colorScheme.onSurfaceVariant,
                  height: 1.45,
                ),
          ),
          if (result.fields.isNotEmpty) ...[
            const SizedBox(height: 14),
            CommandResultCard(result: result, title: 'Dry run'),
          ] else if (payload.isNotEmpty) ...[
            const SizedBox(height: 14),
            CommandResultCard(result: result, title: 'Dry run'),
          ],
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
                  onPressed: result.succeeded
                      ? () => Navigator.of(context).pop(true)
                      : null,
                  child: const Text('Collect unreachable blobs'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

Future<void> showInstanceJava(
  BuildContext context,
  LauncherController controller,
  Instance instance,
) {
  return showSheet<void>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) =>
        _JavaSheet(controller: controller, instance: instance),
  );
}

class _JavaSheet extends StatefulWidget {
  const _JavaSheet({required this.controller, required this.instance});

  final LauncherController controller;
  final Instance instance;

  @override
  State<_JavaSheet> createState() => _JavaSheetState();
}

class _JavaSheetState extends State<_JavaSheet> {
  final _path = TextEditingController();
  final _major = TextEditingController(text: '21');
  List<Map<String, dynamic>> _runtimes = const [];
  CommandResult? _result;
  var _loading = true;
  var _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _path.dispose();
    _major.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final result = await widget.controller.runCommand([
      'minecraft',
      'java',
      'list',
    ]);
    if (!mounted) return;
    final payload = commandPayload(result);
    final runtimes = objectList(payload?['runtimes']);
    setState(() {
      _runtimes = runtimes;
      _loading = false;
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _select(String runtime) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'java',
      'select',
      widget.instance.id,
      runtime,
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) {
      await widget.controller.refresh();
      await _load();
    }
  }

  Future<void> _install() async {
    final major = int.tryParse(_major.text.trim());
    if (major == null || major <= 0 || _busy) return;
    await widget.controller.startCommand([
      'minecraft',
      'java',
      'install',
      major.toString(),
      '--allow-sources',
      'all',
    ], label: 'Install Java $major for ${widget.instance.name}');
    if (mounted) Navigator.of(context).pop();
  }

  Future<void> _doctor() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    final result = await widget.controller.runCommand([
      'minecraft',
      'java',
      'doctor',
      '--instance',
      widget.instance.id,
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: widget.instance.gameId, size: 46),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Java runtime',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      '${widget.instance.name} · '
                      '${widget.instance.java.mode.isEmpty ? 'Automatic' : widget.instance.java.mode}'
                      '${widget.instance.java.requiredMajor > 0 ? ' (requires ${widget.instance.java.requiredMajor})' : ''}',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 16),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              FilledButton(
                onPressed: _busy ? null : () => _select('automatic'),
                child: const Text('Automatic'),
              ),
              OutlinedButton(
                onPressed: _busy ? null : () => _select('managed'),
                child: const Text('Managed runtime'),
              ),
              OutlinedButton(
                onPressed: _busy ? null : _doctor,
                child: const Text('Doctor'),
              ),
            ],
          ),
          const SizedBox(height: 14),
          const MonoLabel('EXPLICIT PATH'),
          const SizedBox(height: 6),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _path,
                  decoration: const InputDecoration(
                    hintText: '/absolute/path/to/java',
                  ),
                ),
              ),
              const SizedBox(width: 8),
              TextButton(
                onPressed: _busy
                    ? null
                    : () {
                        final path = _path.text.trim();
                        if (path.isNotEmpty) _select(path);
                      },
                child: const Text('Use path'),
              ),
            ],
          ),
          const SizedBox(height: 14),
          const MonoLabel('INSTALL A MANAGED RUNTIME'),
          const SizedBox(height: 6),
          Row(
            children: [
              SizedBox(
                width: 100,
                child: TextField(
                  controller: _major,
                  decoration: const InputDecoration(hintText: '21'),
                ),
              ),
              const SizedBox(width: 8),
              FilledButton.icon(
                onPressed: _busy ? null : _install,
                icon: GlyphIcon(LauncherGlyphs.download, size: 15),
                label: const Text('Install with all sources'),
              ),
            ],
          ),
          if (_error != null) ...[
            const SizedBox(height: 10),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          if (_result != null) ...[
            const SizedBox(height: 14),
            CommandResultCard(result: _result!, title: 'Java result'),
          ],
          const SizedBox(height: 18),
          const MonoLabel('ALL INSTANCES'),
          const SizedBox(height: 6),
          if (_loading)
            const LinearProgressIndicator(minHeight: 3)
          else if (_runtimes.isEmpty)
            Text(
              'The java list returned no typed rows. Use Doctor for this instance.',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            )
          else
            for (final runtime in _runtimes)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 4),
                child: Row(
                  children: [
                    Expanded(
                      child: Text(
                        text(runtime['instanceId']),
                        style: AppTextStyle.caption1
                            .of(context)
                            .copyWith(fontFamily: 'monospace'),
                      ),
                    ),
                    Expanded(
                      flex: 2,
                      child: Text(
                        '${text(runtime['mode'])} → '
                        '${text(runtime['executable'], 'unavailable')}'
                        '${integer(runtime['requiredMajor']) > 0 ? ' (Java ${integer(runtime['requiredMajor'])})' : ''}'
                        '${text(runtime['error']).isEmpty ? '' : ' · ${text(runtime['error'])}'}',
                        style: AppTextStyle.caption1
                            .of(context)
                            .copyWith(
                              color: text(runtime['error']).isEmpty
                                  ? scheme.onSurfaceVariant
                                  : scheme.error,
                            ),
                      ),
                    ),
                  ],
                ),
              ),
          const SizedBox(height: 12),
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('Close'),
          ),
        ],
      ),
    );
  }
}

Future<bool?> showCreateInstance(
  BuildContext context,
  LauncherController controller,
) {
  return showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _CreateInstanceSheet(controller: controller),
  );
}

class _CreateInstanceSheet extends StatefulWidget {
  const _CreateInstanceSheet({required this.controller});

  final LauncherController controller;

  @override
  State<_CreateInstanceSheet> createState() => _CreateInstanceSheetState();
}

class _CreateInstanceSheetState extends State<_CreateInstanceSheet> {
  final _name = TextEditingController(text: 'Minecraft');
  final _version = TextEditingController(text: '1.21.1');
  final _loaderVersion = TextEditingController();
  var _loader = '';
  var _accountId = '';
  var _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    final accounts = widget.controller.overview?.accounts ?? const [];
    for (final account in accounts) {
      if (account.selected) {
        _accountId = account.id;
        break;
      }
    }
    if (_accountId.isEmpty && accounts.isNotEmpty) {
      _accountId = accounts.first.id;
    }
  }

  @override
  void dispose() {
    _name.dispose();
    _version.dispose();
    _loaderVersion.dispose();
    super.dispose();
  }

  Future<void> _create() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    var loaderVersion = _loaderVersion.text.trim();
    if (_loader.isNotEmpty && loaderVersion.isEmpty) {
      final list = await widget.controller.loadLoaderVersions(
        loader: _loader,
        minecraft: _version.text.trim(),
      );
      if (!mounted) return;
      final supported =
          list?.versions.where((version) => version.supported) ?? [];
      final chosen =
          supported.where((version) => version.recommended).firstOrNull ??
          supported.firstOrNull;
      if (chosen == null) {
        setState(() {
          _busy = false;
          _error =
              'No $_loader build is published for Minecraft ${_version.text.trim()}.';
        });
        return;
      }
      loaderVersion = chosen.version;
    }
    final created = await widget.controller.createInstance(
      name: _name.text.trim(),
      version: _version.text.trim(),
      loader: _loader,
      loaderVersion: loaderVersion,
      accountId: _accountId.isEmpty ? null : _accountId,
    );
    if (!mounted) return;
    if (!created) {
      setState(() {
        _busy = false;
        _error =
            widget.controller.error ?? 'The instance could not be created.';
      });
      return;
    }
    if (mounted) Navigator.of(context).pop(true);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'New Minecraft instance',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 6),
          Text(
            'Version and loader are immutable after creation. Creating an instance '
            'records desired state only; downloads still ask for consent.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
          ),
          const SizedBox(height: 16),
          TextField(
            controller: _name,
            decoration: const InputDecoration(hintText: 'Instance name'),
          ),
          const SizedBox(height: 10),
          TextField(
            controller: _version,
            decoration: const InputDecoration(
              hintText: 'Minecraft version, for example 1.21.1',
            ),
          ),
          const SizedBox(height: 12),
          const MonoLabel('LOADER'),
          const SizedBox(height: 6),
          Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [
              for (final (value, label) in const [
                ('', 'Vanilla'),
                ('fabric', 'Fabric'),
                ('quilt', 'Quilt'),
                ('forge', 'Forge'),
                ('neoforge', 'NeoForge'),
                ('liteloader', 'LiteLoader'),
              ])
                Chip(
                  label: label,
                  selected: _loader == value,
                  onPressed: () => setState(() => _loader = value),
                ),
            ],
          ),
          if (_loader.isNotEmpty) ...[
            const SizedBox(height: 10),
            TextField(
              controller: _loaderVersion,
              decoration: const InputDecoration(
                hintText: 'Loader version; empty picks the recommended build',
              ),
            ),
          ],
          if ((widget.controller.overview?.accounts ?? const [])
              .isNotEmpty) ...[
            const SizedBox(height: 12),
            const MonoLabel('ACCOUNT'),
            const SizedBox(height: 6),
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final account in widget.controller.overview!.accounts)
                  Chip(
                    label: account.username,
                    selected: _accountId == account.id,
                    onPressed: () => setState(() => _accountId = account.id),
                  ),
              ],
            ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 10),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          const SizedBox(height: 18),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: _busy
                      ? null
                      : () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(
                  onPressed: _busy ? null : _create,
                  child: Text(_busy ? 'Creating' : 'Create instance'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _SnapshotConfirm extends StatelessWidget {
  const _SnapshotConfirm({
    required this.title,
    required this.body,
    required this.action,
  });

  final String title;
  final String body;
  final String action;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(title, style: AppTextStyle.title2.of(context, emphasized: true)),
          const SizedBox(height: 8),
          Text(
            body,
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
                  child: Text(action),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
