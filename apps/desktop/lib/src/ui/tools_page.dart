import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/instance_tools.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

class ToolsPage extends StatefulWidget {
  const ToolsPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<ToolsPage> createState() => _ToolsPageState();
}

class _ToolsPageState extends State<ToolsPage> {
  final _command = TextEditingController(text: 'plugin list');
  Map<String, dynamic> _doctor = const {};
  List<CommandField> _daemon = const [];
  List<Map<String, dynamic>> _operations = const [];
  List<Map<String, dynamic>> _versions = const [];
  bool _versionsLoaded = false;
  CommandResult? _result;
  CommandResult? _versionsResult;
  bool _loading = true;
  bool _busy = false;
  String? _error;

  bool get _locked => _busy || widget.controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _command.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final doctor = await widget.controller.runCommand(['doctor']);
    final daemon = await widget.controller.runCommand(['daemon', 'status']);
    final ops = await widget.controller.runCommand(['ops', 'list']);
    if (!mounted) return;
    setState(() {
      _doctor = commandData(doctor) ?? const {};
      _daemon = daemon.fields;
      _operations = objectList(commandPayload(ops)?['operations']);
      _loading = false;
      if (!doctor.succeeded) _error = doctor.error;
    });
  }

  Future<void> _runCommand({bool stream = false}) async {
    final raw = _command.text.trim();
    if (raw.isEmpty || _busy) return;
    final argv = _splitCommand(raw);
    if (argv.isEmpty) return;
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    if (stream) {
      await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
      if (mounted) setState(() => _busy = false);
      return;
    }
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
  }

  static List<String> _splitCommand(String raw) {
    final tokens = <String>[];
    final current = StringBuffer();
    var quote = '';
    for (final character in raw.split('')) {
      if (quote.isNotEmpty) {
        if (character == quote) {
          quote = '';
        } else {
          current.write(character);
        }
        continue;
      }
      if (character == '"' || character == "'") {
        quote = character;
      } else if (character.trim().isEmpty) {
        if (current.isNotEmpty) {
          tokens.add(current.toString());
          current.clear();
        }
      } else {
        current.write(character);
      }
    }
    if (current.isNotEmpty) tokens.add(current.toString());
    return tokens;
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final healthy = boolean(_doctor['healthy']);
    final diagnostics = objectList(_doctor['diagnostics']);
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // TOOLS',
                title: 'Diagnostics',
                subtitle:
                    'Doctor, the operation daemon and the raw product command surface. '
                    'This is the escape hatch that keeps GUI parity with rl.',
                trailing: wide
                    ? StatusPill(
                        label: healthy ? 'HEALTHY' : 'CHECK',
                        color: healthy ? scheme.primary : scheme.tertiary,
                        icon: LauncherGlyphs.activity,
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
                SectionHeader(
                  title: 'Health',
                  caption: healthy
                      ? 'Every doctor probe passed.'
                      : 'A probe reported a condition that needs attention.',
                  trailing: TextButton(
                    onPressed: _locked ? null : _load,
                    child: const Text('Run again'),
                  ),
                ),
                const SizedBox(height: 10),
                if (diagnostics.isEmpty)
                  Text(
                    'No diagnostics were returned.',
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
                        for (final diagnostic in diagnostics)
                          _DiagnosticRow(diagnostic: diagnostic),
                      ],
                    ),
                  ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Operation daemon',
                  caption: 'Background installs, repairs and mod applies survive this window.',
                  trailing: Wrap(
                    spacing: 6,
                    children: [
                      TextButton(
                        onPressed: _locked
                            ? null
                            : () => _runSimple(['daemon', 'start']),
                        child: const Text('Start'),
                      ),
                      TextButton(
                        onPressed: _locked
                            ? null
                            : () => _runSimple(['daemon', 'stop']),
                        child: const Text('Stop'),
                      ),
                      TextButton(
                        onPressed: _locked ? null : _load,
                        child: const Text('Refresh'),
                      ),
                    ],
                  ),
                ),
                const SizedBox(height: 10),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.all(16),
                  child: Column(
                    children: [
                      for (final field in _daemon)
                        _FactRow(label: field.label, value: field.value),
                      if (_daemon.isEmpty)
                        Text(
                          'The daemon did not report a status.',
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      if (_operations.isNotEmpty) ...[
                        const SizedBox(height: 12),
                        const MonoLabel('OPERATIONS'),
                        const SizedBox(height: 6),
                        for (final operation in _operations)
                          _FactRow(
                            label: text(operation['operationId']),
                            value:
                                '${text(operation['status'])} · '
                                '${(double.tryParse(text(operation['fraction'])) ?? 0) * 100 ~/ 1}%'
                                '${text(operation['stage']).isEmpty ? '' : ' · ${text(operation['stage'])}'}',
                          ),
                      ],
                    ],
                  ),
                ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Content store',
                  caption: 'Reclaim blobs no instance, pack, mod set, runtime or snapshot names.',
                  trailing: TextButton(
                    onPressed: _locked
                        ? null
                        : () async {
                            final swept = await showStoreCollect(
                              context,
                              widget.controller,
                            );
                            if (swept == true && mounted) await _load();
                          },
                    child: const Text('Collect'),
                  ),
                ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Minecraft versions',
                  caption: _versionsLoaded
                      ? 'The governed catalog the create form and loaders read.'
                      : 'Load the catalog to inspect supported releases.',
                  trailing: Wrap(
                    spacing: 6,
                    children: [
                      TextButton(
                        onPressed: _locked ? null : _loadVersions,
                        child: Text(_versionsLoaded ? 'Reload' : 'Load'),
                      ),
                      TextButton(
                        onPressed: _locked
                            ? null
                            : () => widget.controller.startCommand([
                                'minecraft',
                                'version',
                                'refresh',
                                '--allow-sources',
                                'all',
                              ], label: 'Refresh version catalog'),
                        child: const Text('Refresh from network'),
                      ),
                    ],
                  ),
                ),
                const SizedBox(height: 10),
                if (_versionsLoaded)
                  Card(
                    fill: scheme.surfaceContainer,
                    radius: 22,
                    padding: const EdgeInsets.all(16),
                    child: Wrap(
                      spacing: 8,
                      runSpacing: 8,
                      children: [
                        for (final version in _versions.take(48))
                          Chip(
                            label:
                                '${text(version['version'])}'
                                '${boolean(version['recommended']) ? ' ★' : ''}',
                            selected: boolean(version['recommended']),
                            onPressed: () => _showVersion(version),
                          ),
                        if (_versions.length > 48)
                          Text(
                            '+${_versions.length - 48} more; use the command runner '
                            'with minecraft version show VERSION for details.',
                            style: AppTextStyle.caption1
                                .of(context)
                                .copyWith(color: scheme.onSurfaceVariant),
                          ),
                      ],
                    ),
                  )
                else
                  Text(
                    'The catalog is not loaded yet.',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                if (_versionsResult != null) ...[
                  const SizedBox(height: 12),
                  CommandResultCard(
                    result: _versionsResult!,
                    title: 'Version detail',
                  ),
                ],
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Command runner',
                  caption:
                      'Every product command in the CLI is available here, including '
                      'low-level diagnostics that have no dedicated page.',
                ),
                const SizedBox(height: 10),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.all(16),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      TextField(
                        controller: _command,
                        textInputAction: TextInputAction.done,
                        onSubmitted: (_) => _runCommand(),
                        decoration: const InputDecoration(
                          hintText: 'minecraft instance list',
                        ),
                      ),
                      const SizedBox(height: 8),
                      Wrap(
                        spacing: 8,
                        runSpacing: 8,
                        children: [
                          FilledButton(
                            onPressed: _locked ? null : _runCommand,
                            child: const Text('Run'),
                          ),
                          OutlinedButton(
                            onPressed: _locked
                                ? null
                                : () => _runCommand(stream: true),
                            child: const Text('Run with live log'),
                          ),
                          for (final example in const [
                            ['doctor'],
                            ['plugin', 'list'],
                            ['journal', 'show', '--tail', '20'],
                            ['kinds'],
                            ['game'],
                            ['present', 'eco:minecraft'],
                          ])
                            TextButton(
                              onPressed: _locked
                                  ? null
                                  : () {
                                      _command.text = example.join(' ');
                                      _runCommand();
                                    },
                              child: Text(example.join(' ')),
                            ),
                        ],
                      ),
                      if (_result != null) ...[
                        const SizedBox(height: 12),
                        CommandResultCard(
                          result: _result!,
                          title: 'Command result',
                        ),
                      ],
                    ],
                  ),
                ),
                const SizedBox(height: 18),
                CommandFeed(
                  controller: widget.controller,
                  empty: 'Streamed command logs appear here.',
                ),
              ],
            ],
          ),
        );
      },
    );
  }

  Future<void> _loadVersions() async {
    setState(() => _busy = true);
    final result = await widget.controller.runCommand([
      'minecraft',
      'version',
      'list',
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _versionsLoaded = true;
      _versions = objectList(commandPayload(result)?['versions']);
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _showVersion(Map<String, dynamic> version) async {
    final id = text(version['version']);
    if (id.isEmpty) return;
    setState(() => _busy = true);
    final result = await widget.controller.runCommand([
      'minecraft',
      'version',
      'show',
      id,
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _versionsResult = result;
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _runSimple(List<String> argv) async {
    setState(() => _busy = true);
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
    await _load();
  }
}

class _DiagnosticRow extends StatelessWidget {
  const _DiagnosticRow({required this.diagnostic});

  final Map<String, dynamic> diagnostic;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final severity = text(diagnostic['severity']).toLowerCase();
    final error = severity == 'error';
    final warning = severity == 'warning';
    final color = error
        ? scheme.error
        : warning
        ? scheme.tertiary
        : scheme.primary;
    final remediation = text(diagnostic['remediation']);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 6),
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
                  '${text(diagnostic['area'])} / ${text(diagnostic['probe'])}',
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                Text(
                  '${text(diagnostic['code'])} · $severity'
                  '${remediation.isEmpty ? '' : ' · $remediation'}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _FactRow extends StatelessWidget {
  const _FactRow({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(
            width: 180,
            child: Text(
              label,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ),
          Expanded(
            child: SelectableText(
              value,
              style: AppTextStyle.caption1.of(context),
            ),
          ),
        ],
      ),
    );
  }
}
