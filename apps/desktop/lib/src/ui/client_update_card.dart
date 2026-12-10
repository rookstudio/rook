import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// One game's client install: is it current, which versions exist, and what the game's own
/// verification says. Everything is read from `rl game ...` payloads; the card names no game and
/// works for any module that declares the capabilities. Nothing runs on page load — a check reaches
/// the game's update source, so the user asks for it.
class ClientUpdateCard extends StatefulWidget {
  const ClientUpdateCard({
    super.key,
    required this.controller,
    required this.gameId,
    this.instanceId,
  });

  final LauncherController controller;
  final String gameId;
  final String? instanceId;

  @override
  State<ClientUpdateCard> createState() => _ClientUpdateCardState();
}

class _ClientUpdateCardState extends State<ClientUpdateCard> {
  GameUpdateCheck? _update;
  List<GameVersionInfo> _available = const [];
  GameVerifyResult? _integrity;
  var _busy = false;
  String? _error;
  String? _notice;

  List<String> get _scope => [
    if (widget.instanceId case final instance? when instance.isNotEmpty) ...[
      '--instance',
      instance,
    ],
    '--game',
    widget.gameId,
  ];

  Future<void> _run(
    Future<CommandResult> Function() action, {
    void Function(CommandResult result)? apply,
  }) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    final result = await action();
    if (!mounted) return;
    setState(() => _busy = false);
    if (!result.succeeded) {
      setState(() => _error = result.error);
      return;
    }
    apply?.call(result);
  }

  Future<void> _check() => _run(
    () => widget.controller.runCommand(['game', 'update', 'check', ..._scope]),
    apply: (result) {
      final payload = commandPayload(result);
      if (payload == null) return;
      final check = GameUpdateCheck.fromJson(payload);
      setState(() {
        _update = check;
        _notice = null;
      });
    },
  );

  Future<void> _versions() => _run(
    () => widget.controller.runCommand(['game', 'versions', 'list', ..._scope]),
    apply: (result) {
      final payload = commandPayload(result);
      if (payload == null) return;
      setState(() {
        _available = LauncherGameVersionList.fromJson(payload).versions;
      });
    },
  );

  Future<void> _verify() => _run(
    () => widget.controller.runCommand(['game', 'verify', ..._scope]),
    apply: (result) {
      final payload = commandPayload(result);
      if (payload == null) return;
      setState(() => _integrity = GameVerifyResult.fromJson(payload));
    },
  );

  Future<void> _apply() async {
    if (_busy) return;
    final argv = [
      'game',
      'update',
      'apply',
      ..._scope,
      '--yes',
      '--allow-download',
    ];
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
    if (!mounted) return;
    setState(() {
      _busy = false;
      _notice = 'Update started. Check again when the operation finishes.';
    });
  }

  Future<void> _handOff(String externalCommand) async {
    final argv = splitCommandLine(externalCommand);
    if (argv.isNotEmpty && argv.first == 'rl') argv.removeAt(0);
    if (argv.isEmpty) return;
    if (widget.controller.commandForArgv(argv) == null) {
      setState(() => _error = 'The game named a command this shell does not declare: '
          '$externalCommand');
      return;
    }
    await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
    if (!mounted) return;
    setState(() => _notice = 'The game launcher was handed off.');
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final check = _update;
    final busy = _busy;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GlyphIcon(LauncherGlyphs.download, size: 16, color: scheme.primary),
              const SizedBox(width: 8),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Client install',
                      style: AppTextStyle.subheadline.of(context, emphasized: true),
                    ),
                    Text(
                      check == null
                          ? 'Not checked. A check reads the game\'s own update source.'
                          : '${check.installedVersion ?? "unknown"}'
                                '${check.availableVersion == null ? '' : ' → ${check.availableVersion}'}'
                                '${check.source == null ? '' : ' · ${check.source}'}',
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              Wrap(
                spacing: 6,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  if (check != null && check.mandatory)
                    StatusPill(label: 'MANDATORY', color: scheme.error),
                  TextButton(
                    onPressed: busy ? null : _check,
                    child: const Text('Check update'),
                  ),
                  TextButton(
                    onPressed: busy ? null : _versions,
                    child: const Text('Versions'),
                  ),
                  TextButton(
                    onPressed: busy ? null : _verify,
                    child: const Text('Verify'),
                  ),
                ],
              ),
            ],
          ),
          if (check != null) ...[
            const SizedBox(height: 8),
            Text(
              check.summary,
              style: AppTextStyle.footnote.of(context),
            ),
            if (check.detail case final detail? when detail.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Text(
                  detail,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ),
            for (final change in check.changes.take(5))
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Text(
                  change,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ),
            const SizedBox(height: 8),
            Row(
              children: [
                if (check.available)
                  TextButton(
                    onPressed: busy ? null : _apply,
                    child: const Text('Update install'),
                  ),
                if (check.externalCommand case final external?
                    when external.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(left: 6),
                    child: TextButton(
                      onPressed: busy ? null : () => _handOff(external),
                      child: const Text('Open the game launcher'),
                    ),
                  ),
              ],
            ),
          ],
          if (_available.isNotEmpty) ...[
            const SizedBox(height: 10),
            MonoLabel('VERSIONS · ${_available.length}'),
            const SizedBox(height: 4),
            for (final version in _available.take(24))
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Row(
                  children: [
                    Expanded(
                      child: Text(
                        [
                          version.version,
                          if (version.label != null) version.label!,
                          if (version.channel != null) version.channel!,
                          if (version.source != null) version.source!,
                        ].join(' · '),
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.caption1.of(context),
                      ),
                    ),
                    if (version.installed)
                      StatusPill(label: 'INSTALLED', color: scheme.primary),
                  ],
                ),
              ),
          ],
          if (_integrity case final verify?) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                StatusPill(
                  label: verify.complete ? 'CLEAN' : 'ISSUES',
                  color: verify.complete ? scheme.primary : scheme.error,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    '${verify.summary} (${verify.checked} ${verify.checksKind})',
                    style: AppTextStyle.caption1.of(context),
                  ),
                ),
              ],
            ),
            for (final finding in verify.findings.take(8))
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Text(
                  '${finding.kind}: ${finding.message}'
                  '${finding.path == null ? '' : ' — ${finding.path}'}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.error),
                ),
              ),
            for (final warning in verify.warnings.take(4))
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Text(
                  warning,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.tertiary),
                ),
              ),
          ],
          if (_error case final error?) ...[
            const SizedBox(height: 10),
            ErrorBanner(
              message: error,
              onDismiss: () => setState(() => _error = null),
            ),
          ],
          if (_notice case final notice?) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: Text(notice, style: AppTextStyle.caption1.of(context)),
                ),
                TextButton(
                  onPressed: () => setState(() => _notice = null),
                  child: const Text('Dismiss'),
                ),
              ],
            ),
          ],
        ],
      ),
    );
  }
}
