import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// The neutral file-deployment surface for one game instance.
///
/// It is the desktop counterpart of `rl content status/diff/deploy/verify/purge`:
/// a review produces a plan hash, and only that exact plan can be applied. The
/// card names no game; a game that does not expose [IContentDeployment] answers
/// `content.deployment.no-capability` and the card says so instead of inventing
/// files.
class ContentDeploymentCard extends StatefulWidget {
  const ContentDeploymentCard({
    super.key,
    required this.controller,
    required this.gameId,
    required this.instanceId,
  });

  final LauncherController controller;
  final String gameId;
  final String instanceId;

  @override
  State<ContentDeploymentCard> createState() => _ContentDeploymentCardState();
}

class _ContentDeploymentCardState extends State<ContentDeploymentCard> {
  ContentDeploymentState? _state;
  ContentDeploymentPlan? _plan;
  LauncherContentDeploymentVerification? _verification;
  CommandResult? _failure;
  String? _error;
  String? _notice;
  bool _checking = false;
  bool _reviewing = false;
  bool _verifying = false;
  bool _unsupported = false;
  bool _startedOperation = false;
  bool _sawRunning = false;
  bool _refreshScheduled = false;
  int? _seenCommand;

  @override
  void initState() {
    super.initState();
    _seenCommand = widget.controller.lastCommand?.hashCode;
    widget.controller.addListener(_onControllerChanged);
  }

  @override
  void dispose() {
    widget.controller.removeListener(_onControllerChanged);
    super.dispose();
  }

  /// Refreshes only after a streamed operation that this card started has run
  /// and finished. The callback is deferred to a frame: a controller
  /// notification can arrive while the button that started it is still being
  /// updated, and repainting mid-frame corrupts the element tree.
  void _onControllerChanged() {
    final running = widget.controller.operationRunning;
    if (running) {
      _sawRunning = true;
      return;
    }
    if (!_startedOperation || !_sawRunning || _refreshScheduled) return;
    _sawRunning = false;
    _refreshScheduled = true;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      _refreshScheduled = false;
      if (!mounted) return;
      setState(() => _notice = 'The operation finished. Rechecking files.');
      Future<void>.microtask(_reloadAfterOperation);
    });
  }

  @override
  void didUpdateWidget(ContentDeploymentCard oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.instanceId != widget.instanceId ||
        oldWidget.gameId != widget.gameId) {
      _state = null;
      _plan = null;
      _verification = null;
      _failure = null;
      _error = null;
      _notice = null;
      _unsupported = false;
    }
  }

  Future<void> _reloadAfterOperation() async {
    await _check();
    if (!mounted || _unsupported) return;
    await _review();
  }

  List<String> get _scope => [
    '--game',
    widget.gameId,
    '--instance',
    widget.instanceId,
  ];

  Future<CommandResult> _run(List<String> argv) async {
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return result;
    if (!result.succeeded) {
      setState(() {
        _failure = result;
        _error = result.error.isEmpty
            ? 'The launcher core refused ${argv.join(' ')}.'
            : result.error;
        _unsupported = _code(result) == 'content.deployment.no-capability';
      });
    } else {
      _failure = null;
      _error = null;
    }
    return result;
  }

  static String _code(CommandResult result) {
    final data = commandData(result);
    final error = data?['error'];
    if (error is Map<String, dynamic>) return text(error['code']);
    return text(data?['code']);
  }

  Future<void> _check() async {
    if (_checking) return;
    setState(() {
      _checking = true;
      _error = null;
      _notice = null;
    });
    final result = await _run(['content', 'status', ..._scope]);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    setState(() {
      _checking = false;
      if (payload != null) _state = ContentDeploymentState.fromJson(payload);
    });
  }

  Future<void> _review() async {
    if (_reviewing) return;
    setState(() {
      _reviewing = true;
      _error = null;
      _notice = null;
      _verification = null;
    });
    final result = await _run(['content', 'diff', ..._scope, '--method', 'auto']);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    setState(() {
      _reviewing = false;
      _plan = payload == null ? null : ContentDeploymentPlan.fromJson(payload);
    });
  }

  Future<void> _verify() async {
    if (_verifying) return;
    setState(() {
      _verifying = true;
      _error = null;
      _notice = null;
    });
    final result = await _run(['content', 'verify', ..._scope]);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    setState(() {
      _verifying = false;
      _verification = payload == null
          ? null
          : LauncherContentDeploymentVerification.fromJson(payload);
    });
  }

  Future<void> _apply() async {
    final plan = _plan;
    if (plan == null || !plan.canApply || plan.planHash.isEmpty) return;
    final argv = [
      'content',
      'deploy',
      ..._scope,
      '--method',
      plan.method.isEmpty ? 'auto' : plan.method,
      '--plan-hash',
      plan.planHash,
      '--yes',
    ];
    _error = null;
    _notice = 'Applying the reviewed plan…';
    _startedOperation = true;
    _sawRunning = false;
    await widget.controller.startCommand(argv, label: 'Apply content file plan');
  }

  Future<void> _ingest() async {
    final state = _state;
    if (state == null) return;
    final modified = state.files
        .where((file) => file.state == 'modified')
        .toList(growable: false);
    final untracked = state.files
        .where((file) => file.state == 'untracked' && (file.entryId ?? '').isEmpty)
        .toList(growable: false);
    if (modified.isEmpty && untracked.isEmpty) return;
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _IngestReview(
        instanceId: widget.instanceId,
        modified: modified.length,
        untracked: untracked.length,
      ),
    );
    if (!mounted || approved != true) return;
    _error = null;
    _notice = 'Adopting external changes into the ownership record…';
    _startedOperation = true;
    _sawRunning = false;
    await widget.controller.startCommand(
      [
        'content',
        'ingest',
        ..._scope,
        if (modified.isNotEmpty) '--all-modified',
        if (untracked.isNotEmpty) '--all-untracked',
        '--yes',
      ],
      label: 'Adopt external content changes',
    );
  }

  Future<void> _purge() async {
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _PurgeReview(
        instanceId: widget.instanceId,
        tracked: _state?.files.length ?? 0,
      ),
    );
    if (!mounted || approved != true) return;
    _error = null;
    _notice = 'Purging deployment-owned files…';
    _startedOperation = true;
    _sawRunning = false;
    await widget.controller.startCommand(
      ['content', 'purge', ..._scope, '--yes'],
      label: 'Purge content file deployment',
    );
  }

  @override
  Widget build(BuildContext context) {
    final marker = widget.controller.lastCommand?.hashCode;
    if (_startedOperation &&
        !widget.controller.operationRunning &&
        marker != null &&
        marker != _seenCommand) {
      _seenCommand = marker;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _reloadAfterOperation();
      });
    }
    final scheme = context.colorScheme;
    final locked = widget.controller.operationRunning ||
        _checking ||
        _reviewing ||
        _verifying;
    if (_unsupported) {
      return Card(
        fill: scheme.surfaceContainer,
        radius: 22,
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            GlyphIcon(LauncherGlyphs.info, size: 16, color: scheme.onSurfaceVariant),
            const SizedBox(width: 8),
            Expanded(
              child: Text(
                'This game does not expose file deployment on the platform engine.',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            ),
          ],
        ),
      );
    }
    final state = _state;
    final plan = _plan;
    final verification = _verification;
    final stateCounts = <String, int>{};
    for (final file in state?.files ?? const <ContentFileState>[]) {
      stateCounts[file.state] = (stateCounts[file.state] ?? 0) + 1;
    }
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GlyphIcon(LauncherGlyphs.library, size: 16, color: scheme.primary),
              const SizedBox(width: 8),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'File deployment',
                      style: AppTextStyle.subheadline.of(
                        context,
                        emphasized: true,
                      ),
                    ),
                    Text(
                      widget.instanceId,
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              Wrap(
                spacing: 6,
                children: [
                  TextButton(
                    onPressed: locked ? null : _check,
                    child: Text(_checking ? 'Checking…' : 'Check files'),
                  ),
                  TextButton(
                    onPressed: locked ? null : _review,
                    child: Text(_reviewing ? 'Reviewing…' : 'Review plan'),
                  ),
                  TextButton(
                    onPressed: locked ? null : _verify,
                    child: Text(_verifying ? 'Verifying…' : 'Verify'),
                  ),
                  TextButton(
                    onPressed: locked ||
                            state == null ||
                            !state.files.any((file) =>
                                file.state == 'modified' ||
                                (file.state == 'untracked' &&
                                    (file.entryId ?? '').isEmpty))
                        ? null
                        : _ingest,
                    child: const Text('Adopt changes…'),
                  ),
                  TextButton(
                    onPressed: locked ? null : _purge,
                    child: const Text('Purge…'),
                  ),
                ],
              ),
            ],
          ),
          if (_error != null) ...[
            const SizedBox(height: 10),
            ErrorBanner(
              message: _error!,
              onDismiss: () => setState(() => _error = null),
            ),
            if (_failure?.diagnostics.isNotEmpty ?? false) ...[
              const SizedBox(height: 6),
              for (final diagnostic in _failure!.diagnostics.take(3))
                Padding(
                  padding: const EdgeInsets.only(top: 2),
                  child: Text(
                    [
                      diagnostic.code,
                      diagnostic.message,
                      if (diagnostic.hint.isNotEmpty) diagnostic.hint,
                    ].where((part) => part.isNotEmpty).join(' · '),
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
            ],
          ],
          if (_notice != null) ...[
            const SizedBox(height: 8),
            Text(
              _notice!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
          if (state != null) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: Text(
                    '${state.files.length} tracked'
                    '${state.revision == null ? '' : ' · revision ${_short(state.revision!)}'}'
                    '${state.method == null ? '' : ' · ${state.method}'}'
                    '${stateCounts.isEmpty ? '' : ' · ${_counts(stateCounts)}'}',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
              ],
            ),
            if (state.conflicts.isNotEmpty) ...[
              const SizedBox(height: 8),
              _Conflicts(conflicts: state.conflicts),
            ],
            if (state.warnings.isNotEmpty) ...[
              const SizedBox(height: 6),
              for (final warning in state.warnings.take(4))
                Text(
                  warning,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.tertiary),
                ),
            ],
          ],
          if (verification != null) ...[
            const SizedBox(height: 10),
            _Verification(verification: verification),
          ],
          if (plan != null) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: Text(
                    plan.canApply
                        ? 'Plan ready · ${plan.operations.length} operation(s) · ${plan.method}'
                        : 'Plan blocked · resolve the conflicts below',
                    style: AppTextStyle.footnote.of(
                      context,
                      emphasized: true,
                    ),
                  ),
                ),
                StatusPill(
                  label: plan.canApply ? 'CAN APPLY' : 'BLOCKED',
                  color: plan.canApply ? scheme.primary : scheme.error,
                ),
              ],
            ),
            const SizedBox(height: 4),
            Text(
              'plan ${_short(plan.planHash)}',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            if (plan.conflicts.isNotEmpty) ...[
              const SizedBox(height: 8),
              _Conflicts(conflicts: plan.conflicts),
            ],
            for (final operation in plan.operations.take(10))
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Row(
                  children: [
                    SizedBox(
                      width: 64,
                      child: MonoLabel(
                        operation.kind.toUpperCase(),
                        color: scheme.secondary,
                      ),
                    ),
                    Expanded(
                      child: Text(
                        '${operation.target.rootId}/${operation.target.relativePath}',
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.caption1.of(context),
                      ),
                    ),
                    if (operation.reason.isNotEmpty)
                      MonoLabel(
                        operation.reason,
                        color: scheme.onSurfaceVariant,
                      ),
                  ],
                ),
              ),
            if (plan.operations.length > 10)
              Text(
                '… ${plan.operations.length - 10} more operation(s)',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            if (plan.warnings.isNotEmpty) ...[
              const SizedBox(height: 6),
              for (final warning in plan.warnings.take(4))
                Text(
                  warning,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.tertiary),
                ),
            ],
            const SizedBox(height: 10),
            Align(
              alignment: Alignment.centerRight,
              child: FilledButton(
                onPressed: plan.canApply && !locked ? _apply : null,
                child: const Text('Apply reviewed plan'),
              ),
            ),
          ],
        ],
      ),
    );
  }

  static String _short(String value) =>
      value.length <= 12 ? value : value.substring(0, 12);

  static String _counts(Map<String, int> counts) => counts.entries
      .where((entry) => entry.value > 0)
      .map((entry) => '${entry.key} ${entry.value}')
      .join(', ');
}

class _Conflicts extends StatelessWidget {
  const _Conflicts({required this.conflicts});

  final List<ContentFileConflict> conflicts;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Text(
          'File conflicts (${conflicts.length})',
          style: AppTextStyle.caption1
              .of(context)
              .copyWith(color: scheme.error, fontWeight: FontWeight.w600),
        ),
        for (final conflict in conflicts.take(20))
          Padding(
            padding: const EdgeInsets.only(top: 3),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                GlyphIcon(LauncherGlyphs.info, size: 13, color: scheme.error),
                const SizedBox(width: 6),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        '${conflict.target.rootId}/${conflict.target.relativePath}'
                        '${conflict.kind.isEmpty ? '' : ' · ${conflict.kind}'}'
                        '${conflict.message.isEmpty ? '' : ' — ${conflict.message}'}',
                        style: AppTextStyle.caption1.of(context),
                      ),
                      if (conflict.entryIds.isNotEmpty ||
                          (conflict.winnerEntryId?.isNotEmpty ?? false))
                        Text(
                          [
                            if (conflict.entryIds.isNotEmpty)
                              'entries ${conflict.entryIds.join(', ')}',
                            if (conflict.winnerEntryId?.isNotEmpty ?? false)
                              'winner ${conflict.winnerEntryId}',
                          ].join(' · '),
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                    ],
                  ),
                ),
              ],
            ),
          ),
        if (conflicts.length > 20)
          Text(
            '… ${conflicts.length - 20} more conflict(s)',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
      ],
    );
  }
}

class _Verification extends StatelessWidget {
  const _Verification({required this.verification});

  final LauncherContentDeploymentVerification verification;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          children: [
            Expanded(
              child: Text(
                '${verification.tracked} tracked · '
                '${verification.deployed} exact · '
                '${verification.modified} modified · '
                '${verification.missing} missing · '
                '${verification.unverified} unverified',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            ),
            StatusPill(
              label: verification.ok ? 'EXACT' : 'DRIFT',
              color: verification.ok ? scheme.primary : scheme.tertiary,
            ),
          ],
        ),
        for (final finding in verification.findings.take(8))
          Padding(
            padding: const EdgeInsets.only(top: 3),
            child: Text(
              '${finding.state.toUpperCase()} · '
              '${finding.target.rootId}/${finding.target.relativePath}'
              '${finding.detail == null ? '' : ' — ${finding.detail}'}',
              style: AppTextStyle.caption1.of(context),
            ),
          ),
      ],
    );
  }
}

class _IngestReview extends StatelessWidget {
  const _IngestReview({
    required this.instanceId,
    required this.modified,
    required this.untracked,
  });

  final String instanceId;
  final int modified;
  final int untracked;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return ConstrainedBox(
      constraints: const BoxConstraints(maxWidth: 460),
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              'Adopt external changes?',
              style: AppTextStyle.headline.of(context, emphasized: true),
            ),
            const SizedBox(height: 8),
            Text(
              '$modified modified and $untracked untracked file(s) will be '
              'recorded as external for $instanceId. Their bytes stay exactly '
              'as they are; a later reviewed plan will not remove them. This '
              'writes the ownership record, not the files.',
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const SizedBox(height: 16),
            Row(
              mainAxisAlignment: MainAxisAlignment.end,
              children: [
                TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
                const SizedBox(width: 8),
                FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Adopt'),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class _PurgeReview extends StatelessWidget {
  const _PurgeReview({required this.instanceId, required this.tracked});

  final String instanceId;
  final int tracked;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return ConstrainedBox(
      constraints: const BoxConstraints(maxWidth: 460),
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              'Purge file deployment?',
              style: AppTextStyle.headline.of(context, emphasized: true),
            ),
            const SizedBox(height: 8),
            Text(
              'This removes the $tracked file(s) the deployment record owns for '
              '$instanceId. Edited files are moved to a backup, never deleted in '
              'place; local files are untouched. This cannot be undone from the '
              'desktop.',
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const SizedBox(height: 16),
            Row(
              mainAxisAlignment: MainAxisAlignment.end,
              children: [
                TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
                const SizedBox(width: 8),
                FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Purge'),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}
