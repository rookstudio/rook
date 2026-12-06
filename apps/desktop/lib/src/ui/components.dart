import 'dart:io';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/theme.dart';

String formatBytes(int bytes) {
  if (bytes < 1024) return '$bytes B';
  const units = ['KiB', 'MiB', 'GiB', 'TiB'];
  var value = bytes / 1024;
  var unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return '${value.toStringAsFixed(value >= 100
      ? 0
      : value >= 10
      ? 1
      : 2)} ${units[unit]}';
}

String instanceLoader(Instance instance) {
  final loader = instance.loaderLabel;
  if (loader.isNotEmpty) return loader;
  // Minecraft always has a loader concept, where empty means vanilla. Other
  // games publish a loader fact only when they have one.
  return instance.gameId == 'eco:minecraft' ? 'Vanilla' : '';
}

String instanceMeta(Instance instance) {
  final loader = instanceLoader(instance);
  if (loader.isEmpty) return instance.gameVersion;
  if (instance.gameVersion.isEmpty) return loader;
  return '${instance.gameVersion} · $loader';
}

/// The display label for a game-owned fact token. Known tokens get their
/// product spelling; unknown tokens are humanized so a new game's facts still
/// read as a table.
String instanceFactLabel(String key) => switch (key) {
  'loader' => 'Loader',
  'java' => 'Java',
  'memory' => 'Memory',
  'window' => 'Window',
  'server' => 'Server',
  'branch' => 'Branch',
  'version' => 'Version',
  _ =>
    key
        .replaceAll('_', ' ')
        .replaceAll('-', ' ')
        .replaceAllMapped(
          RegExp(r'([a-z0-9])([A-Z])'),
          (match) => '${match[1]} ${match[2]}',
        )
        .split(' ')
        .where((word) => word.isNotEmpty)
        .map((word) => '${word[0].toUpperCase()}${word.substring(1)}')
        .join(' '),
};

/// A neutral facts table for whatever a game chose to publish. The surface
/// never guesses Minecraft-shaped fields; it renders every token it receives,
/// with the well-known ones first.
class InstanceFactsTable extends StatelessWidget {
  const InstanceFactsTable({
    super.key,
    required this.instance,
    this.exclude = const {},
  });

  final Instance instance;

  /// Facts the surrounding layout already rendered as their own field.
  final Set<String> exclude;

  static const _priority = ['loader', 'java', 'memory', 'window', 'server'];

  @override
  Widget build(BuildContext context) {
    final facts = instance.facts;
    if (facts.isEmpty) return const SizedBox.shrink();
    final scheme = context.colorScheme;
    final keys = facts.keys
        .where((key) => !exclude.contains(key) && facts[key]!.trim().isNotEmpty)
        .toList();
    if (keys.isEmpty) return const SizedBox.shrink();
    int rank(String key) {
      final index = _priority.indexOf(key);
      return index < 0 ? _priority.length : index;
    }

    keys.sort((left, right) {
      final byRank = rank(left).compareTo(rank(right));
      return byRank != 0 ? byRank : left.compareTo(right);
    });
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        for (final key in keys)
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 3),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                SizedBox(
                  width: 92,
                  child: Text(
                    instanceFactLabel(key),
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
                Expanded(
                  child: SelectableText(
                    facts[key]!,
                    style: AppTextStyle.caption1.of(context),
                  ),
                ),
              ],
            ),
          ),
      ],
    );
  }
}

Account? selectedAccount(Overview? overview) {
  if (overview == null) return null;
  for (final account in overview.accounts) {
    if (account.selected || account.id == overview.selectedAccountId) {
      return account;
    }
  }
  return overview.accounts.isEmpty ? null : overview.accounts.first;
}

Game? gameById(Overview? overview, String id) {
  for (final game in overview?.games ?? const <Game>[]) {
    if (game.id == id) return game;
  }
  return null;
}

Game? primaryGame(Overview? overview) {
  final games = overview?.games ?? const <Game>[];
  final running = games
      .where((game) => game.playStats?.running == true)
      .firstOrNull;
  if (running != null) return running;
  Game? recent;
  DateTime? recentAt;
  for (final game in games) {
    final parsed = DateTime.tryParse(game.playStats?.lastPlayedAt ?? '');
    if (parsed == null) continue;
    if (recentAt == null || parsed.isAfter(recentAt)) {
      recent = game;
      recentAt = parsed;
    }
  }
  if (recent != null) return recent;
  for (final game in games) {
    if (game.selectedInstanceId.isNotEmpty) return game;
  }
  return games.isEmpty ? null : games.first;
}

String operationLabel(String? kind) => switch (kind) {
  'install' => 'Installing',
  'launch' => 'Launching',
  'mod-add' => 'Adding mod',
  'mod-remove' => 'Removing mod',
  'mod-enable' => 'Enabling mod',
  'mod-disable' => 'Disabling mod',
  'command' => 'Running command',
  _ => 'Working',
};

String operationNoun(String? kind) => switch (kind) {
  'install' => 'Install',
  'launch' => 'Launch',
  'mod-add' || 'mod-remove' || 'mod-enable' || 'mod-disable' => 'Mod update',
  'command' => 'Command',
  _ => 'Operation',
};

/// A rounded, procedural game mark. No art is shipped, so each ecosystem gets
/// a recognisable block or sun drawn from its own accent color.
Color gameAccent(String gameId) {
  const palette = [
    Color(0xFF7CE7A0),
    Color(0xFFF3B36A),
    Color(0xFF7EC8F2),
    Color(0xFFD49AF0),
    Color(0xFFF08A8A),
  ];
  var hash = 0;
  for (final unit in gameId.codeUnits) {
    hash = (hash * 31 + unit) & 0x7fffffff;
  }
  return palette[hash % palette.length];
}

/// A rounded, procedural module mark. No art is shipped and no game is named:
/// the accent and pattern derive from the module id, so a new module looks
/// distinct without a Dart change.
class GameMark extends StatelessWidget {
  const GameMark({
    super.key,
    required this.gameId,
    this.size = 48,
    this.imagePath,
  });

  final String gameId;
  final double size;
  final String? imagePath;

  @override
  Widget build(BuildContext context) {
    final accent = gameAccent(gameId);
    final fallback = DecoratedBox(
      decoration: BoxDecoration(
        gradient: LinearGradient(
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
          colors: [
            accent.withValues(alpha: 0.95),
            accent.withValues(alpha: 0.45),
          ],
        ),
      ),
      child: CustomPaint(painter: _GameMarkPainter(accent)),
    );
    final path = imagePath;
    return Semantics(
      label: gameId,
      image: true,
      child: SizedBox.square(
        dimension: size,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(size * 0.28),
          child: path == null || path.isEmpty
              ? fallback
              : Image.file(
                  File(path),
                  fit: BoxFit.cover,
                  width: size,
                  height: size,
                  errorBuilder: (_, _, _) => fallback,
                ),
        ),
      ),
    );
  }
}

class _GameMarkPainter extends CustomPainter {
  const _GameMarkPainter(this.accent);

  final Color accent;

  @override
  void paint(Canvas canvas, Size size) {
    final w = size.width;
    final h = size.height;
    final glow = Paint()
      ..shader =
          RadialGradient(
            colors: [const Color(0x66FFFFFF), const Color(0x00FFFFFF)],
          ).createShader(
            Rect.fromCircle(
              center: Offset(w * 0.28, h * 0.18),
              radius: w * 0.75,
            ),
          );
    canvas.drawRect(Offset.zero & size, glow);

    final grid = Paint()
      ..color = const Color(0x2EFFFFFF)
      ..strokeWidth = math.max(0.5, w * 0.008);
    for (var i = 1; i < 5; i++) {
      final x = w * i / 5;
      final y = h * i / 5;
      canvas.drawLine(Offset(x, 0), Offset(x, h), grid);
      canvas.drawLine(Offset(0, y), Offset(w, y), grid);
    }

    final ink = Paint()..color = const Color(0xCC07110A);
    final diamond = Path()
      ..moveTo(w * 0.5, h * 0.2)
      ..lineTo(w * 0.8, h * 0.5)
      ..lineTo(w * 0.5, h * 0.8)
      ..lineTo(w * 0.2, h * 0.5)
      ..close();
    canvas.drawPath(diamond, ink);
    canvas.drawCircle(
      Offset(w * 0.5, h * 0.5),
      w * 0.11,
      Paint()..color = accent,
    );
  }

  @override
  bool shouldRepaint(_GameMarkPainter oldDelegate) =>
      oldDelegate.accent != accent;
}

class StatusDot extends StatelessWidget {
  const StatusDot({super.key, required this.color, this.size = 7});

  final Color color;
  final double size;

  @override
  Widget build(BuildContext context) => Container(
    width: size,
    height: size,
    decoration: BoxDecoration(
      shape: BoxShape.circle,
      color: color,
      boxShadow: [
        BoxShadow(color: color.withValues(alpha: 0.45), blurRadius: size * 1.8),
      ],
    ),
  );
}

class StatusPill extends StatelessWidget {
  const StatusPill({super.key, required this.label, this.color, this.icon});

  final String label;
  final Color? color;
  final Glyph? icon;

  @override
  Widget build(BuildContext context) {
    final tone = color ?? context.colorScheme.primary;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
      decoration: ShapeDecoration(
        color: tone.withValues(alpha: 0.11),
        shape: AppShape.full.copyWith(
          side: BorderSide(color: tone.withValues(alpha: 0.22)),
        ),
      ),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          if (icon != null) ...[
            GlyphIcon(icon!, size: 13, color: tone),
            const SizedBox(width: 6),
          ] else ...[
            StatusDot(color: tone, size: 5),
            const SizedBox(width: 7),
          ],
          Text(
            label,
            style: AppTextStyle.caption1
                .of(context, emphasized: true)
                .copyWith(color: tone, letterSpacing: 0.15),
          ),
        ],
      ),
    );
  }
}

class MonoLabel extends StatelessWidget {
  const MonoLabel(this.text, {super.key, this.color, this.size = 10.5});

  final String text;
  final Color? color;
  final double size;

  @override
  Widget build(BuildContext context) => Text(
    text,
    style: TextStyle(
      fontFamily: 'monospace',
      fontSize: size,
      letterSpacing: 1.2,
      fontWeight: FontWeight.w600,
      color: color ?? context.colorScheme.onSurfaceVariant,
    ),
  );
}

class AccountAvatar extends StatelessWidget {
  const AccountAvatar({super.key, this.name = 'Steve', this.size = 38});

  final String name;
  final double size;

  @override
  Widget build(BuildContext context) {
    final initial = name.trim().isEmpty ? '?' : name.trim()[0].toUpperCase();
    return Container(
      width: size,
      height: size,
      alignment: Alignment.center,
      decoration: BoxDecoration(
        shape: BoxShape.circle,
        gradient: const LinearGradient(
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
          colors: [Color(0xFF8AF0AA), Color(0xFF2E7B4D)],
        ),
        border: Border.all(color: const Color(0x66FFFFFF), width: 1),
      ),
      child: Text(
        initial,
        style: TextStyle(
          fontSize: size * 0.38,
          fontWeight: FontWeight.w700,
          color: const Color(0xFF07110A),
        ),
      ),
    );
  }
}

class PageIntro extends StatelessWidget {
  const PageIntro({
    super.key,
    required this.eyebrow,
    required this.title,
    required this.subtitle,
    this.trailing,
  });

  final String eyebrow;
  final String title;
  final String subtitle;
  final Widget? trailing;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Row(
      crossAxisAlignment: CrossAxisAlignment.end,
      children: [
        Expanded(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              MonoLabel(eyebrow, color: scheme.primary),
              const SizedBox(height: 8),
              Text(
                title,
                style: AppTextStyle.largeTitle.of(context, emphasized: true),
              ),
              const SizedBox(height: 4),
              Text(
                subtitle,
                style: AppTextStyle.body
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            ],
          ),
        ),
        if (trailing case final trailing?) ...[
          const SizedBox(width: 16),
          trailing,
        ],
      ],
    );
  }
}

class SectionHeader extends StatelessWidget {
  const SectionHeader({
    super.key,
    required this.title,
    this.caption,
    this.trailing,
  });

  final String title;
  final String? caption;
  final Widget? trailing;

  @override
  Widget build(BuildContext context) => Row(
    crossAxisAlignment: CrossAxisAlignment.end,
    children: [
      Expanded(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              title,
              style: AppTextStyle.title2.of(context, emphasized: true),
            ),
            if (caption != null) ...[
              const SizedBox(height: 3),
              Text(
                caption!,
                style: AppTextStyle.footnote
                    .of(context)
                    .copyWith(color: context.colorScheme.onSurfaceVariant),
              ),
            ],
          ],
        ),
      ),
      ?trailing,
    ],
  );
}

class GameSummaryCard extends StatelessWidget {
  const GameSummaryCard({
    super.key,
    required this.game,
    this.onPressed,
    this.selected = false,
  });

  final Game game;
  final VoidCallback? onPressed;
  final bool selected;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final accent = gameAccent(game.id);
    final instances = game.instances.length;
    return Card(
      fill: selected ? scheme.surfaceContainerHigh : scheme.surfaceContainer,
      radius: 26,
      padding: const EdgeInsets.all(20),
      onPressed: onPressed,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GameMark(gameId: game.id, size: 46, imagePath: game.imagePath),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      game.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.headline.of(
                        context,
                        emphasized: true,
                      ),
                    ),
                    const SizedBox(height: 2),
                    Text(
                      '$instances instance${instances == 1 ? '' : 's'}'
                      '${game.playStats == null
                          ? ''
                          : game.playStats!.running
                          ? ' · playing ${formatElapsedSeconds(game.playStats!.currentSeconds)}'
                          : ' · ${formatPlaySeconds(game.playStats!.totalSeconds)}'}',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                    if (game.playStats?.lastPlayedAt != null)
                      Text(
                        'Last played ${formatPlayWhen(game.playStats!.lastPlayedAt)}',
                        style: AppTextStyle.footnote
                            .of(context)
                            .copyWith(color: scheme.onSurfaceVariant),
                      ),
                  ],
                ),
              ),
              StatusDot(color: game.ready ? accent : scheme.outline),
            ],
          ),
          const SizedBox(height: 18),
          Container(
            width: double.infinity,
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 9),
            decoration: ShapeDecoration(
              color: scheme.surfaceContainerLow,
              shape: AppShape.md,
            ),
            child: Text(
              game.ready ? game.summary : game.next,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(
                    color: game.ready
                        ? scheme.onSurface
                        : scheme.onSurfaceVariant,
                  ),
            ),
          ),
        ],
      ),
    );
  }
}

class EmptyState extends StatelessWidget {
  const EmptyState({
    super.key,
    required this.title,
    required this.body,
    this.icon = LauncherGlyphs.sparkle,
    this.action,
  });

  final String title;
  final String body;
  final Glyph icon;
  final Widget? action;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 26,
      padding: const EdgeInsets.symmetric(horizontal: 24, vertical: 28),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.center,
        children: [
          Container(
            width: 54,
            height: 54,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.10),
              shape: AppShape.full,
            ),
            child: GlyphIcon(icon, size: 24, color: scheme.primary),
          ),
          const SizedBox(height: 16),
          Text(
            title,
            textAlign: TextAlign.center,
            style: AppTextStyle.title3.of(context, emphasized: true),
          ),
          const SizedBox(height: 5),
          Text(
            body,
            textAlign: TextAlign.center,
            style: AppTextStyle.footnote
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          if (action != null) ...[const SizedBox(height: 18), action!],
        ],
      ),
    );
  }
}

class ErrorBanner extends StatelessWidget {
  const ErrorBanner({
    super.key,
    required this.message,
    required this.onDismiss,
  });

  final String message;
  final VoidCallback onDismiss;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.errorContainer,
      radius: 20,
      padding: const EdgeInsets.fromLTRB(16, 12, 8, 12),
      child: Row(
        children: [
          GlyphIcon(LauncherGlyphs.info, size: 18, color: scheme.error),
          const SizedBox(width: 10),
          Expanded(
            child: Text(
              message,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onErrorContainer),
            ),
          ),
          IconButton(
            onPressed: onDismiss,
            icon: GlyphIcon(Glyphs.close, size: 16, color: scheme.error),
            tooltip: 'Dismiss',
          ),
        ],
      ),
    );
  }
}

class OperationDock extends StatelessWidget {
  const OperationDock({
    super.key,
    required this.controller,
    required this.onOpen,
  });

  final LauncherController controller;
  final VoidCallback onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final progress = controller.progress;
    final running = controller.operationRunning;
    final status = controller.operationStatus;
    final succeeded = status == 'succeeded';
    final failed = status != null && !succeeded && status != 'cancelled';
    final tone = failed
        ? scheme.error
        : succeeded
        ? scheme.primary
        : scheme.secondary;
    final instance =
        controller.activeInstanceName ?? controller.lastInstanceName;
    final subject = instance == null || instance.isEmpty ? '' : ' $instance';
    final title = running
        ? '${operationLabel(controller.activeKind)}$subject'
        : succeeded
        ? '${operationNoun(controller.lastKind)} complete'
        : status == 'cancelled'
        ? '${operationNoun(controller.lastKind)} cancelled'
        : '${operationNoun(controller.lastKind)} failed';
    final percent = progress?.fraction.clamp(0.0, 1.0);
    return Card(
      fill: scheme.surfaceContainerHigh,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(18, 14, 12, 14),
      child: Row(
        children: [
          GameMark(
            gameId:
                controller.lastGameId ??
                controller.overview?.games.firstOrNull?.id ??
                'module',
            size: 38,
          ),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisSize: MainAxisSize.min,
              children: [
                Row(
                  children: [
                    Expanded(
                      child: Text(
                        title,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.subheadline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    if (running && percent != null)
                      Text(
                        '${(percent * 100).round()}%',
                        style: AppTextStyle.caption1
                            .of(context, emphasized: true)
                            .copyWith(color: tone),
                      ),
                  ],
                ),
                const SizedBox(height: 7),
                LinearProgressIndicator(
                  value: running ? percent : (succeeded ? 1 : 0),
                  backgroundColor: scheme.surfaceContainerLowest,
                  minHeight: 4,
                ),
                const SizedBox(height: 6),
                Row(
                  children: [
                    Expanded(
                      child: Text(
                        running
                            ? progress?.stage ?? 'Waiting for the operation…'
                            : controller.error ??
                                  '${operationNoun(controller.lastKind)} finished',
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.caption1
                            .of(context)
                            .copyWith(
                              color: failed
                                  ? scheme.error
                                  : scheme.onSurfaceVariant,
                            ),
                      ),
                    ),
                    if (progress != null && running) ...[
                      const SizedBox(width: 10),
                      Text(
                        '${formatBytes(progress.completedBytes.toInt())} / ${formatBytes(progress.totalBytes.toInt())}',
                        style: AppTextStyle.caption2
                            .of(context)
                            .copyWith(
                              color: scheme.onSurfaceVariant,
                              fontFamily: 'monospace',
                            ),
                      ),
                    ],
                  ],
                ),
              ],
            ),
          ),
          const SizedBox(width: 8),
          if (running)
            TextButton(
              onPressed: controller.cancel,
              child: const Text('Cancel'),
            )
          else ...[
            TextButton(onPressed: onOpen, child: const Text('View')),
            IconButton(
              onPressed: controller.dismissOperation,
              icon: GlyphIcon(Glyphs.close, size: 16),
              tooltip: 'Dismiss',
            ),
          ],
        ],
      ),
    );
  }
}

class OperationPanel extends StatelessWidget {
  const OperationPanel({super.key, required this.controller});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final running = controller.operationRunning;
    final status = controller.operationStatus;
    final progress = controller.progress;
    final succeeded = status == 'succeeded';
    final failed = status != null && !succeeded && status != 'cancelled';
    final tone = failed
        ? scheme.error
        : succeeded
        ? scheme.primary
        : scheme.secondary;
    final instance =
        controller.activeInstanceName ?? controller.lastInstanceName;
    final subject = instance == null || instance.isEmpty ? '' : ' $instance';
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Card(
          fill: scheme.surfaceContainer,
          radius: 28,
          padding: const EdgeInsets.all(22),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  GameMark(
                    gameId:
                        controller.lastGameId ??
                        controller.overview?.games.firstOrNull?.id ??
                        'module',
                    size: 48,
                  ),
                  const SizedBox(width: 14),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          running
                              ? '${operationLabel(controller.activeKind)}$subject'
                              : '${operationNoun(controller.lastKind)} ${succeeded ? 'complete' : status ?? 'finished'}',
                          style: AppTextStyle.title2.of(
                            context,
                            emphasized: true,
                          ),
                        ),
                        const SizedBox(height: 3),
                        Text(
                          running
                              ? 'The launcher is working. You can keep browsing.'
                              : 'This operation is no longer running.',
                          style: AppTextStyle.footnote
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      ],
                    ),
                  ),
                  StatusPill(
                    label: running
                        ? 'RUNNING'
                        : (status ?? 'DONE').toUpperCase(),
                    color: tone,
                  ),
                ],
              ),
              const SizedBox(height: 22),
              LinearProgressIndicator(
                value: running
                    ? progress?.fraction.clamp(0.0, 1.0)
                    : (succeeded ? 1 : 0),
                backgroundColor: scheme.surfaceContainerLowest,
                minHeight: 7,
              ),
              const SizedBox(height: 10),
              Row(
                children: [
                  Expanded(
                    child: Text(
                      progress?.stage ?? (running ? 'Starting…' : 'Finished'),
                      style: AppTextStyle.subheadline
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
                  if (progress != null)
                    Text(
                      '${(progress.fraction.clamp(0.0, 1.0) * 100).round()}%',
                      style: AppTextStyle.headline
                          .of(context, emphasized: true)
                          .copyWith(color: tone),
                    ),
                ],
              ),
              if (progress != null) ...[
                const SizedBox(height: 14),
                Row(
                  children: [
                    _Metric(
                      label: 'BYTES',
                      value:
                          '${formatBytes(progress.completedBytes.toInt())} / ${formatBytes(progress.totalBytes.toInt())}',
                    ),
                    const SizedBox(width: 22),
                    _Metric(
                      label: 'FILES',
                      value:
                          '${progress.completedFiles.toInt()} / ${progress.totalFiles.toInt()}',
                    ),
                    const SizedBox(width: 22),
                    _Metric(
                      label: 'ITEM',
                      value: progress.currentItem.isEmpty
                          ? progress.stageKey
                          : progress.currentItem,
                      wide: true,
                    ),
                  ],
                ),
              ],
              if (controller.error != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: controller.error!,
                  onDismiss: controller.dismissError,
                ),
              ],
              const SizedBox(height: 18),
              Row(
                children: [
                  if (running)
                    TextButton(
                      onPressed: controller.cancel,
                      child: const Text('Cancel operation'),
                    )
                  else
                    TextButton(
                      onPressed: controller.dismissOperation,
                      child: const Text('Clear'),
                    ),
                ],
              ),
            ],
          ),
        ),
        const SizedBox(height: 18),
        SectionHeader(
          title: 'Live log',
          caption:
              '${controller.logs.length} line${controller.logs.length == 1 ? '' : 's'} retained',
        ),
        const SizedBox(height: 10),
        Card(
          fill: const Color(0xFF070A08),
          radius: 22,
          padding: const EdgeInsets.fromLTRB(16, 14, 16, 16),
          child: controller.logs.isEmpty
              ? Text(
                  running
                      ? 'Waiting for the first log line…'
                      : 'No log lines were emitted.',
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                )
              : Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    for (final line in controller.logs)
                      Padding(
                        padding: const EdgeInsets.symmetric(vertical: 3),
                        child: Text(
                          '${line.level.padRight(5).toUpperCase()}  ${line.message}',
                          style: TextStyle(
                            fontFamily: 'monospace',
                            fontSize: 11.5,
                            height: 1.45,
                            color: line.level == 'error'
                                ? scheme.error
                                : line.level == 'warn'
                                ? launcherWarm
                                : const Color(0xFFB9C7BD),
                          ),
                        ),
                      ),
                  ],
                ),
        ),
      ],
    );
  }
}

class _Metric extends StatelessWidget {
  const _Metric({required this.label, required this.value, this.wide = false});

  final String label;
  final String value;
  final bool wide;

  @override
  Widget build(BuildContext context) => Expanded(
    flex: wide ? 2 : 1,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        MonoLabel(label),
        const SizedBox(height: 3),
        Text(
          value,
          maxLines: 1,
          overflow: TextOverflow.ellipsis,
          style: AppTextStyle.footnote
              .of(context, emphasized: true)
              .copyWith(fontFamily: 'monospace'),
        ),
      ],
    ),
  );
}
