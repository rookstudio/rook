import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';
import 'package:relauncher_desktop/src/ui/path_picker.dart';

import 'dart:io';

/// A generated form for one declared command. It is the module-neutral surface:
/// a game contributes a declaration and the shell draws the same form any other
/// game gets, so a new module needs no Dart code.
Future<List<String>?> showCommandForm(
  BuildContext context,
  LauncherController controller,
  CatalogCommand command, {
  bool returnArgv = false,
  Map<String, String> initialValues = const {},
}) {
  return showSheet<List<String>>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _CommandForm(
      controller: controller,
      command: command,
      returnArgv: returnArgv,
      initialValues: initialValues,
    ),
  );
}

class _CommandForm extends StatefulWidget {
  const _CommandForm({
    required this.controller,
    required this.command,
    this.returnArgv = false,
    this.initialValues = const {},
  });

  final LauncherController controller;
  final CatalogCommand command;
  final bool returnArgv;
  final Map<String, String> initialValues;

  @override
  State<_CommandForm> createState() => _CommandFormState();
}

class _CommandFormState extends State<_CommandForm> {
  final Map<String, TextEditingController> _values = {};
  final Map<String, bool> _flags = {};
  CommandResult? _result;
  CommandResult? _preflightResult;
  String? _error;
  var _busy = false;
  var _previewing = false;
  var _consent = false;

  @override
  void initState() {
    super.initState();
    for (final param in widget.command.params) {
      if (param.isFlag) {
        _flags[param.name] = false;
      } else {
        _values[param.name] = TextEditingController(
          text: widget.initialValues[param.name] ?? '',
        );
      }
    }
  }

  @override
  void dispose() {
    for (final controller in _values.values) {
      controller.dispose();
    }
    super.dispose();
  }

  List<String> _argv() => buildCommandArgv(
    widget.command,
    values: {for (final entry in _values.entries) entry.key: entry.value.text},
    flags: _flags,
  );

  bool get _requiresPreview =>
      widget.command.preflight.isNotEmpty && _selectedEffects.isNotEmpty;

  bool get _previewReady =>
      !_requiresPreview || (_preflightResult?.succeeded ?? false);

  bool get _lockedPreview => _busy || _previewing;

  String? get _invalidPath {
    for (final param in widget.command.params) {
      if (!param.isFile && !param.isDirectory) continue;
      final value = _values[param.name]?.text.trim() ?? '';
      if (value.isEmpty) continue;
      final exists = param.isFile
          ? File(value).existsSync()
          : Directory(value).existsSync();
      if (!exists) return '${param.flag} path does not exist: $value';
    }
    return null;
  }

  Future<void> _browse(CatalogParam param) async {
    final picked = await showPathPicker(
      context,
      directory: param.isDirectory,
      initial: _values[param.name]?.text,
    );
    if (!mounted || picked == null) return;
    setState(() {
      _values[param.name]?.text = picked;
      _preflightResult = null;
    });
  }

  /// A selected flag may declare another flag/option it needs. This is the
  /// same precondition the command checks server-side; the form states it
  /// before submit instead of surfacing a late refusal.
  String? get _missingRequirement {
    for (final param in widget.command.params) {
      final selected = param.isFlag
          ? _flags[param.name] == true
          : (_values[param.name]?.text.trim().isNotEmpty ?? false);
      if (!selected) continue;
      for (final required in param.requires) {
        final other = widget.command.params
            .where((candidate) => candidate.name == required)
            .firstOrNull;
        if (other == null) continue;
        final present = other.isFlag
            ? _flags[other.name] == true
            : (_values[other.name]?.text.trim().isNotEmpty ?? false);
        if (!present) return '${param.flag} requires ${other.flag}';
      }
    }
    return null;
  }

  void _onValueChanged() {
    setState(() {
      _preflightResult = null;
      _consent = false;
    });
  }

  Set<String> get _selectedEffects {
    final effects = <String>{};
    for (final param in widget.command.params) {
      final selected = param.isFlag
          ? _flags[param.name] == true
          : (_values[param.name]?.text.trim().isNotEmpty ?? false);
      if (selected) effects.addAll(param.effects);
    }
    return effects;
  }

  static String _effectSentence(Iterable<String> effects) {
    final values = effects.toSet();
    final parts = <String>[
      if (values.contains('network')) 'use the network',
      if (values.contains('process')) 'start an external process',
      if (values.contains('write')) 'write or replace content',
      if (values.contains('delete')) 'delete content',
    ];
    if (parts.isEmpty) return '';
    if (parts.length == 1) return 'This action will ${parts.single}.';
    return 'This action will ${parts.take(parts.length - 1).join(', ')} '
        'and ${parts.last}.';
  }

  Future<void> _preview() async {
    final id = widget.command.preflight;
    if (id.isEmpty || _busy || _previewing) return;
    setState(() {
      _previewing = true;
      _error = null;
    });
    if (widget.controller.catalog.isEmpty) {
      await widget.controller.loadCommandCatalog();
    }
    CatalogCommand? preflight;
    for (final candidate in widget.controller.catalog) {
      if (candidate.id == id) {
        preflight = candidate;
        break;
      }
    }
    if (preflight == null) {
      if (mounted) {
        setState(() {
          _previewing = false;
          _error = 'The catalog does not declare preflight "$id".';
        });
      }
      return;
    }
    List<String> argv;
    try {
      argv = _preflightArgv(preflight);
    } on FormatException catch (error) {
      if (mounted) {
        setState(() {
          _previewing = false;
          _error = error.message;
        });
      }
      return;
    }
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _previewing = false;
      _preflightResult = result;
      if (!result.succeeded) {
        _error = result.error.isEmpty
            ? 'The preflight command failed.'
            : result.error;
      }
    });
  }

  List<String> _preflightArgv(CatalogCommand preflight) {
    final values = <String, String>{};
    final sourceArguments = [
      for (final param in widget.command.params)
        if (param.isArgument) param,
    ];
    final targetArguments = [
      for (final param in preflight.params)
        if (param.isArgument) param,
    ];
    for (final param in preflight.params) {
      if (param.isFlag) continue;
      final direct = _values[param.name]?.text.trim() ?? '';
      if (direct.isNotEmpty) {
        values[param.name] = direct;
        continue;
      }
      if (!param.isArgument) continue;
      final index = targetArguments.indexWhere(
        (candidate) => candidate.name == param.name,
      );
      if (index < 0 || index >= sourceArguments.length) continue;
      final fallback = _values[sourceArguments[index].name]?.text.trim() ?? '';
      if (fallback.isNotEmpty) values[param.name] = fallback;
    }
    final flags = <String, bool>{
      for (final param in preflight.params)
        if (param.isFlag && _flags[param.name] == true) param.name: true,
    };
    return buildCommandArgv(preflight, values: values, flags: flags);
  }

  Future<void> _run({required bool stream}) async {
    if (_busy) return;
    if (_selectedEffects.isNotEmpty && !_consent) return;
    List<String> argv;
    try {
      argv = _argv();
    } on FormatException catch (error) {
      setState(() => _error = error.message);
      return;
    }
    if (widget.returnArgv) {
      Navigator.of(context).pop(argv);
      return;
    }
    if (stream) {
      // Close the sheet before marking it busy or letting the controller
      // rebuild the shell. Starting the stream while this route is mounted
      // makes Flutter update a widget the closing route is tearing down.
      final controller = widget.controller;
      final label = 'rl ${argv.join(' ')}';
      Navigator.of(context).pop();
      WidgetsBinding.instance.addPostFrameCallback((_) {
        unawaited(controller.startCommand(argv, label: label));
      });
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
      _result = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _result = result;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) await widget.controller.refresh();
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final command = widget.command;
    final submitBlocked =
        _busy ||
        _previewing ||
        (_requiresPreview && !_previewReady) ||
        _missingRequirement != null ||
        _invalidPath != null ||
        (_selectedEffects.isNotEmpty && !_consent);
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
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
                  LauncherGlyphs.gamepad,
                  size: 20,
                  color: scheme.primary,
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      command.label,
                      style: AppTextStyle.title3.of(context, emphasized: true),
                    ),
                    if (command.summary.isNotEmpty) ...[
                      const SizedBox(height: 3),
                      Text(
                        command.summary,
                        style: AppTextStyle.footnote
                            .of(context)
                            .copyWith(color: scheme.onSurfaceVariant),
                      ),
                    ],
                    const SizedBox(height: 5),
                    StatusPill(
                      label: command.execution.toUpperCase(),
                      color: command.isReadOnly
                          ? scheme.primary
                          : scheme.tertiary,
                    ),
                  ],
                ),
              ),
            ],
          ),
          if (command.description.isNotEmpty) ...[
            const SizedBox(height: 12),
            Text(
              command.description,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
            ),
          ],
          const SizedBox(height: 16),
          for (final param in command.params) ...[
            _field(context, param),
            const SizedBox(height: 10),
          ],
          if (_selectedEffects.isNotEmpty) ...[
            Container(
              padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
              decoration: BoxDecoration(
                color: scheme.tertiary.withValues(alpha: 0.10),
                borderRadius: BorderRadius.circular(12),
              ),
              child: Row(
                children: [
                  Switch(
                    value: _consent,
                    onChanged: _busy
                        ? null
                        : (value) => setState(() => _consent = value),
                  ),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          _effectSentence(_selectedEffects),
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.tertiary),
                        ),
                        Text(
                          'I authorize these effects for this run.',
                          style: AppTextStyle.caption2
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 10),
          ],
          if (command.preflight.isNotEmpty) ...[
            Row(
              children: [
                OutlinedButton(
                  onPressed: _lockedPreview ? null : _preview,
                  child: Text(
                    _previewing
                        ? 'Previewing'
                        : _preflightResult?.succeeded == true
                        ? 'Preview again'
                        : 'Preview plan',
                  ),
                ),
                if (_requiresPreview) ...[
                  const SizedBox(width: 9),
                  Expanded(
                    child: Text(
                      _previewReady
                          ? 'Plan evidence is shown below.'
                          : 'Preview the plan before granting this consent.',
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.tertiary),
                    ),
                  ),
                ],
              ],
            ),
            if (_preflightResult != null) ...[
              const SizedBox(height: 10),
              CommandResultCard(
                result: _preflightResult!,
                title: 'Plan preview',
                onRunNext: widget.controller.runCommand,
              ),
            ],
            const SizedBox(height: 10),
          ],
          if (_invalidPath != null) ...[
            const SizedBox(height: 4),
            Text(
              _invalidPath!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          ],
          if (_missingRequirement != null) ...[
            const SizedBox(height: 4),
            Text(
              _missingRequirement!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.tertiary),
            ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 4),
            Text(
              _error!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          if (_result != null) ...[
            const SizedBox(height: 12),
            CommandResultCard(
              result: _result!,
              title: 'Command result',
              onRunNext: widget.controller.runCommand,
            ),
          ],
          const SizedBox(height: 16),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: _busy ? null : () => Navigator.of(context).pop(),
                  child: Text(widget.returnArgv ? 'Cancel' : 'Close'),
                ),
              ),
              if (widget.returnArgv) ...[
                const SizedBox(width: 8),
                Expanded(
                  flex: 2,
                  child: FilledButton(
                    onPressed: submitBlocked ? null : () => _run(stream: false),
                    child: const Text('Continue'),
                  ),
                ),
              ] else if (command.isLongRunning ||
                  command.isExternalHandoff) ...[
                const SizedBox(width: 8),
                Expanded(
                  flex: 3,
                  child: FilledButton(
                    onPressed: submitBlocked ? null : () => _run(stream: true),
                    child: Text(
                      _busy
                          ? 'Running'
                          : command.isExternalHandoff
                          ? 'Run with live log'
                          : 'Run in background',
                    ),
                  ),
                ),
              ] else ...[
                const SizedBox(width: 8),
                Expanded(
                  flex: 2,
                  child: FilledButton(
                    onPressed: submitBlocked ? null : () => _run(stream: true),
                    child: Text(_busy ? 'Running' : 'Run with live log'),
                  ),
                ),
                const SizedBox(width: 8),
                Expanded(
                  flex: 2,
                  child: OutlinedButton(
                    onPressed: submitBlocked ? null : () => _run(stream: false),
                    child: const Text('Run'),
                  ),
                ),
              ],
            ],
          ),
          if (command.examples.isNotEmpty) ...[
            const SizedBox(height: 16),
            const MonoLabel('EXAMPLES'),
            const SizedBox(height: 6),
            for (final example in command.examples)
              SelectableText(
                example,
                style: const TextStyle(
                  fontFamily: 'monospace',
                  fontSize: 11.5,
                  height: 1.5,
                ),
              ),
          ],
        ],
      ),
    );
  }

  Widget _field(BuildContext context, CatalogParam param) {
    final scheme = context.colorScheme;
    if (param.isFlag) {
      return Row(
        children: [
          Switch(
            value: _flags[param.name] ?? false,
            onChanged: _busy
                ? null
                : (value) => setState(() {
                    _flags[param.name] = value;
                    _preflightResult = null;
                    _consent = false;
                  }),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  param.flag,
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                if (param.help != null)
                  Text(
                    param.help!,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                if (param.effects.isNotEmpty)
                  Text(
                    'EFFECT: ${param.effects.join(', ').toUpperCase()}',
                    style: AppTextStyle.caption2
                        .of(context)
                        .copyWith(color: scheme.tertiary),
                  ),
              ],
            ),
          ),
        ],
      );
    }
    final label = param.isArgument
        ? '${param.name}${param.required ? ' *' : ''}'
        : '${param.flag}${param.required ? ' *' : ''}';
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: AppTextStyle.caption1
              .of(context)
              .copyWith(color: scheme.onSurfaceVariant),
        ),
        if (param.help != null)
          Text(
            param.help!,
            style: AppTextStyle.caption2
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
        const SizedBox(height: 4),
        if (param.enumValues.isNotEmpty)
          Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [
              for (final value in param.enumValues)
                Chip(
                  label: value,
                  selected: _values[param.name]?.text == value,
                  onPressed: _busy
                      ? null
                      : () => setState(() {
                          _values[param.name]?.text = value;
                          _preflightResult = null;
                        }),
                ),
            ],
          )
        else if (param.isFile || param.isDirectory)
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _values[param.name],
                  onChanged: (_) => _onValueChanged(),
                  decoration: const InputDecoration(isDense: true),
                ),
              ),
              const SizedBox(width: 6),
              OutlinedButton(
                onPressed: _busy ? null : () => _browse(param),
                child: const Text('Browse'),
              ),
            ],
          )
        else
          TextField(
            controller: _values[param.name],
            keyboardType: param.wireType == 'Int32'
                ? TextInputType.number
                : TextInputType.text,
            onChanged: (_) => _onValueChanged(),
            decoration: const InputDecoration(isDense: true),
          ),
      ],
    );
  }
}
