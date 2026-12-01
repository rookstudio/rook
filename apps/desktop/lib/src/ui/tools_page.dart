import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';
import 'package:relauncher_desktop/src/state/command_data.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_form.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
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
  CommandResult? _result;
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
    final daemonPayload = commandPayload(daemon);
    final ops = await widget.controller.runCommand(['ops', 'list']);
    await widget.controller.loadOperations();
    if (!mounted) return;
    setState(() {
      _doctor =
          commandPayload(doctor) ??
          commandData(doctor) ??
          const <String, dynamic>{};
      _daemon = [
        if (daemonPayload != null) ...[
          CommandField(
            label: 'Daemon',
            value: boolean(daemonPayload['listening'])
                ? 'running'
                : 'not running',
          ),
          CommandField(
            label: 'Socket',
            value: text(daemonPayload['socketPath']),
          ),
          if (daemonPayload['pid'] != null)
            CommandField(
              label: 'Pid',
              value: boolean(daemonPayload['pidAlive'])
                  ? '${daemonPayload['pid']}'
                  : '${daemonPayload['pid']} (stale)',
            ),
        ],
      ];
      _operations = objectList(commandPayload(ops)?['operations']);
      _loading = false;
      if (!doctor.succeeded && commandPayload(doctor) == null) {
        _error = doctor.error;
      }
    });
  }

  Future<void> _attachCore(Map<String, dynamic> operation) async {
    final id = text(operation['operationId']);
    if (id.isEmpty || _locked) return;
    setState(() => _busy = true);
    await widget.controller.startCommand([
      'attach',
      id,
      '--follow',
    ], label: 'rl attach $id');
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _attach(OperationSummary operation) async {
    if (_busy || widget.controller.operationRunning) return;
    setState(() => _busy = true);
    await widget.controller.attachOperation(operation.operationId);
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _runCommand({bool stream = false}) async {
    final raw = _command.text.trim();
    if (raw.isEmpty || _busy) return;
    var argv = splitCommandLine(raw);
    if (argv.isEmpty) return;
    if (widget.controller.catalog.isEmpty) {
      await widget.controller.loadCommandCatalog();
    }
    final command = widget.controller.commandForArgv(argv);
    if (command != null && command.hasConsentEffects) {
      if (!mounted) return;
      final consented = await showCommandForm(
        context,
        widget.controller,
        command,
        returnArgv: true,
      );
      if (!mounted || consented == null) return;
      argv = consented;
      stream = stream || command.isLongRunning || command.isExternalHandoff;
    } else if (!stream &&
        command != null &&
        (command.isLongRunning || command.isExternalHandoff)) {
      stream = true;
    }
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
                if (boolean(_doctor['truncated'])) ...[
                  const SizedBox(height: 6),
                  Text(
                    'The report was truncated; additional findings are not shown.',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.tertiary),
                  ),
                ],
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
                  title: 'Core daemon operations',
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
                        const MonoLabel('CORE DAEMON OPERATIONS'),
                        const SizedBox(height: 6),
                        for (final operation in _operations)
                          _CoreOperationRow(
                            label: text(operation['operationId']),
                            value:
                                '${text(operation['status'])} · '
                                '${(double.tryParse(text(operation['fraction'])) ?? 0) * 100 ~/ 1}%'
                                '${text(operation['stage']).isEmpty ? '' : ' · ${text(operation['stage'])}'}',
                            enabled: !_locked,
                            onAttach: () => _attachCore(operation),
                          ),
                      ],
                    ],
                  ),
                ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Transport operations',
                  caption:
                      'Retained by the daemon across GUI restarts. Attach to '
                      'replay one operation without starting it again.',
                  trailing: TextButton(
                    onPressed: _busy
                        ? null
                        : () => widget.controller.loadOperations(),
                    child: const Text('Refresh'),
                  ),
                ),
                const SizedBox(height: 10),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.all(16),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      if (widget.controller.operations.isEmpty)
                        Text(
                          'The daemon retains no operations yet.',
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        )
                      else
                        for (final operation in widget.controller.operations)
                          _OperationRow(
                            operation: operation,
                            enabled: !widget.controller.operationRunning,
                            onAttach: () => _attach(operation),
                          ),
                    ],
                  ),
                ),
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Command runner',
                  caption:
                      'Every product command in the CLI is available here. A command that '
                      'declares network, process, write or delete consent opens its form '
                      'first; undeclared argv is a low-level escape hatch with no consent '
                      'guarantees.',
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
                        decoration: const InputDecoration(hintText: 'commands'),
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
                            ['commands'],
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
                          onRunNext: widget.controller.runCommand,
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
    final repair = text(diagnostic['repairDisposition']);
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
                  '${remediation.isEmpty ? '' : ' · $remediation'}'
                  '${repair.isEmpty || repair == 'none' ? '' : ' · repair $repair'}',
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

class _OperationRow extends StatelessWidget {
  const _OperationRow({
    required this.operation,
    required this.enabled,
    required this.onAttach,
  });

  final OperationSummary operation;
  final bool enabled;
  final VoidCallback onAttach;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final status = operation.status.isEmpty ? 'unknown' : operation.status;
    final color = switch (status) {
      'running' => scheme.primary,
      'succeeded' => scheme.primary,
      'failed' => scheme.error,
      'cancelled' => scheme.tertiary,
      _ => scheme.onSurfaceVariant,
    };
    final label = operation.label.isEmpty
        ? operation.operationId
        : operation.label;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(
        children: [
          StatusDot(color: color, size: 6),
          const SizedBox(width: 9),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  label,
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                Text(
                  '$status · seq ${operation.lastSequence} · '
                  '${operation.operationId}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          const SizedBox(width: 8),
          TextButton(
            onPressed: enabled ? onAttach : null,
            child: const Text('Attach'),
          ),
        ],
      ),
    );
  }
}

class _CoreOperationRow extends StatelessWidget {
  const _CoreOperationRow({
    required this.label,
    required this.value,
    required this.enabled,
    required this.onAttach,
  });

  final String label;
  final String value;
  final bool enabled;
  final VoidCallback onAttach;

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
          const SizedBox(width: 8),
          TextButton(
            onPressed: enabled ? onAttach : null,
            child: const Text('Attach'),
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
