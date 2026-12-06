import 'dart:io';

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/path_picker.dart';

/// The local play-time dashboard. It reads the same `rl stats summary` payload the
/// terminal returns; no game module is named or queried directly.
class StatsPage extends StatefulWidget {
  const StatsPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<StatsPage> createState() => _StatsPageState();
}

class _StatsPageState extends State<StatsPage> {
  PlayStatsSummary? _summary;
  String? _error;
  String? _notice;
  var _loading = true;
  var _exporting = false;

  LauncherController get _controller => widget.controller;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  Future<void> _export() async {
    if (_exporting) return;
    final directory = await showPathPicker(context, directory: true);
    if (!mounted || directory == null) return;
    final separator = Platform.pathSeparator;
    final path = directory.endsWith(separator)
        ? '${directory}rook-playtime.json'
        : '$directory${separator}rook-playtime.json';
    setState(() {
      _exporting = true;
      _error = null;
      _notice = null;
    });
    try {
      final result = await _controller.runCommand([
        'stats',
        'export',
        '--out',
        path,
      ], reportFailure: true);
      if (!mounted) return;
      setState(() {
        if (result.succeeded) {
          _notice = 'Exported to $path';
        } else {
          _error = result.error;
        }
      });
    } finally {
      if (mounted) setState(() => _exporting = false);
    }
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final result = await _controller.runCommand(['stats', 'summary']);
      if (!result.succeeded) {
        _error = result.error;
      } else {
        final payload = typedCommandPayload(result);
        if (payload is PlayStatsSummary) _summary = payload;
      }
    } catch (exception) {
      _error = exception.toString();
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final summary = _summary;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'ROOK // STATS',
                title: 'Play time',
                subtitle:
                    'Local sessions recorded by the launcher. Every game module '
                    'is counted at its own launch boundary; Discord is optional.',
                trailing: wide
                    ? StatusPill(
                        label: summary == null
                            ? 'LOCAL'
                            : '${summary.gameCount} GAMES',
                        color: scheme.primary,
                        icon: LauncherGlyphs.activity,
                      )
                    : null,
              ),
              if (_error != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: _error!,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              if (_notice != null) ...[
                const SizedBox(height: 16),
                Card(
                  fill: scheme.primary.withValues(alpha: 0.10),
                  radius: 16,
                  padding: const EdgeInsets.symmetric(
                    horizontal: 14,
                    vertical: 11,
                  ),
                  child: Row(
                    children: [
                      GlyphIcon(
                        LauncherGlyphs.checkCircle,
                        size: 16,
                        color: scheme.primary,
                      ),
                      const SizedBox(width: 8),
                      Expanded(child: Text(_notice!)),
                      TextButton(
                        onPressed: () => setState(() => _notice = null),
                        child: const Text('Dismiss'),
                      ),
                    ],
                  ),
                ),
              ],
              const SizedBox(height: 18),
              Row(
                children: [
                  Text(
                    _loading ? 'Reading local sessions…' : 'Summary',
                    style: AppTextStyle.title3.of(context, emphasized: true),
                  ),
                  const Spacer(),
                  TextButton(
                    onPressed: _loading || _exporting ? null : _export,
                    child: Text(_exporting ? 'Exporting…' : 'Export JSON'),
                  ),
                  TextButton(
                    onPressed: _loading ? null : _load,
                    child: const Text('Refresh'),
                  ),
                ],
              ),
              const SizedBox(height: 10),
              if (summary == null)
                EmptyState(
                  title: _loading ? 'Reading play time' : 'No play time yet',
                  body:
                      'Launch a game through Rook and its session is recorded '
                      'here. The ledger stays local.',
                  icon: LauncherGlyphs.activity,
                  action: FilledButton(
                    onPressed: _loading ? null : _load,
                    child: const Text('Refresh'),
                  ),
                )
              else ...[
                Wrap(
                  spacing: 12,
                  runSpacing: 12,
                  children: [
                    _Metric(
                      label: 'Total',
                      value: formatPlaySeconds(summary.totalSeconds),
                      emphasis: true,
                    ),
                    _Metric(
                      label: 'Today',
                      value: formatPlaySeconds(summary.todaySeconds),
                    ),
                    _Metric(
                      label: 'This week',
                      value: formatPlaySeconds(summary.weekSeconds),
                    ),
                    _Metric(
                      label: 'This month',
                      value: formatPlaySeconds(summary.monthSeconds),
                    ),
                    _Metric(
                      label: 'Sessions',
                      value: summary.sessionCount.toString(),
                    ),
                  ],
                ),
                if (summary.running.isNotEmpty) ...[
                  const SizedBox(height: 24),
                  SectionHeader(
                    title: 'Running now',
                    caption: 'Sessions the ledger still sees as live.',
                  ),
                  const SizedBox(height: 10),
                  for (final session in summary.running) ...[
                    _RunningRow(session: session),
                    const SizedBox(height: 8),
                  ],
                ],
                const SizedBox(height: 24),
                SectionHeader(
                  title: 'By game',
                  caption: 'Total time, sessions and the last time each game was played.',
                ),
                const SizedBox(height: 10),
                if (summary.games.isEmpty)
                  EmptyState(
                    title: 'No completed sessions',
                    body:
                        'A running session appears above; totals move here when '
                        'the game exits.',
                    icon: LauncherGlyphs.folder,
                  )
                else
                  for (final game in summary.games) ...[
                    _GameRow(
                      game: game,
                      maxSeconds: summary.games
                          .map((item) => item.totalSeconds)
                          .fold<int>(
                            0,
                            (left, right) => left > right ? left : right,
                          ),
                    ),
                    const SizedBox(height: 8),
                  ],
              ],
            ],
          ),
        );
      },
    );
  }
}

class _Metric extends StatelessWidget {
  const _Metric({
    required this.label,
    required this.value,
    this.emphasis = false,
  });

  final String label;
  final String value;
  final bool emphasis;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SizedBox(
      width: 154,
      child: Card(
        fill: emphasis
            ? scheme.primary.withValues(alpha: 0.10)
            : scheme.surfaceContainer,
        radius: 20,
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              label,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const SizedBox(height: 6),
            Text(
              value,
              style: AppTextStyle.title2.of(context, emphasized: true),
            ),
          ],
        ),
      ),
    );
  }
}

class _RunningRow extends StatelessWidget {
  const _RunningRow({required this.session});

  final PlaySession session;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final started = DateTime.tryParse(session.startedAt);
    final elapsed = started == null
        ? session.durationSeconds
        : DateTime.now().difference(started.toLocal()).inSeconds;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 18,
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
      child: Row(
        children: [
          GlyphIcon(LauncherGlyphs.activity, size: 18, color: scheme.primary),
          const SizedBox(width: 10),
          Expanded(
            child: Text(
              '${session.gameName} · ${session.instanceName ?? 'default'}',
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
            ),
          ),
          Text(
            formatElapsedSeconds(elapsed),
            style: AppTextStyle.footnote
                .of(context)
                .copyWith(color: scheme.primary),
          ),
        ],
      ),
    );
  }
}

class _GameRow extends StatelessWidget {
  const _GameRow({required this.game, required this.maxSeconds});

  final GameStats game;
  final int maxSeconds;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final fraction = maxSeconds <= 0
        ? 0.0
        : (game.totalSeconds / maxSeconds).clamp(0.0, 1.0);
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  game.gameName,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.title3.of(context, emphasized: true),
                ),
              ),
              Text(
                formatPlaySeconds(game.totalSeconds),
                style: AppTextStyle.title3.of(context, emphasized: true),
              ),
            ],
          ),
          const SizedBox(height: 8),
          ClipRRect(
            borderRadius: BorderRadius.circular(99),
            child: SizedBox(
              height: 6,
              child: ColoredBox(
                color: scheme.surfaceContainerHighest,
                child: FractionallySizedBox(
                  alignment: Alignment.centerLeft,
                  widthFactor: fraction,
                  child: ColoredBox(color: scheme.primary),
                ),
              ),
            ),
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              Text(
                '${game.sessionCount} session${game.sessionCount == 1 ? '' : 's'}',
                style: AppTextStyle.footnote
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
              const Spacer(),
              Text(
                'Last played ${formatPlayWhen(game.lastPlayedAt)}',
                style: AppTextStyle.footnote
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
