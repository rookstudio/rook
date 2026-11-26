import 'dart:math' as math;

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';
import 'package:relauncher_desktop/src/ui/theme.dart';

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

String instanceLoader(Instance instance) => instance.loader.name.isEmpty
    ? 'Vanilla'
    : '${instance.loader.name} ${instance.loader.version}';

String instanceMeta(Instance instance) =>
    '${instance.gameVersion} · ${instanceLoader(instance)}';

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
  for (final game in games) {
    if (game.id.contains('minecraft')) return game;
  }
  return games.isEmpty ? null : games.first;
}

Instance? selectedInstance(Game? game) {
  if (game == null) return null;
  for (final instance in game.instances) {
    if (instance.selected || instance.id == game.selectedInstanceId) {
      return instance;
    }
  }
  return game.instances.isEmpty ? null : game.instances.first;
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
class GameMark extends StatelessWidget {
  const GameMark({super.key, required this.gameId, this.size = 48});

  final String gameId;
  final double size;

  bool get _sunrise => gameId.contains('sunrise');

  @override
  Widget build(BuildContext context) {
    final accent = _sunrise ? launcherWarm : launcherAccent;
    final deep = _sunrise ? const Color(0xFF9C4B1E) : const Color(0xFF2B6B45);
    return Semantics(
      label: _sunrise ? 'Sunrise' : 'Minecraft',
      image: true,
      child: SizedBox.square(
        dimension: size,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(size * 0.28),
          child: DecoratedBox(
            decoration: BoxDecoration(
              gradient: LinearGradient(
                begin: Alignment.topLeft,
                end: Alignment.bottomRight,
                colors: [accent.withValues(alpha: 0.95), deep],
              ),
            ),
            child: CustomPaint(painter: _GameMarkPainter(sunrise: _sunrise)),
          ),
        ),
      ),
    );
  }
}

class _GameMarkPainter extends CustomPainter {
  const _GameMarkPainter({required this.sunrise});

  final bool sunrise;

  @override
  void paint(Canvas canvas, Size size) {
    final w = size.width;
    final h = size.height;
    final ink = const Color(0xFF07110A);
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

    if (sunrise) {
      final center = Offset(w * 0.5, h * 0.5);
      final sun = Paint()..color = const Color(0xFFFFF1C9);
      canvas.drawCircle(center, w * 0.19, sun);
      final ray = Paint()
        ..color = const Color(0xFFFFE2A6)
        ..strokeWidth = math.max(1, w * 0.035)
        ..strokeCap = StrokeCap.round;
      for (var i = 0; i < 8; i++) {
        final angle = i * math.pi / 4;
        final from =
            center + Offset(math.cos(angle), math.sin(angle)) * (w * 0.27);
        final to =
            center + Offset(math.cos(angle), math.sin(angle)) * (w * 0.36);
        canvas.drawLine(from, to, ray);
      }
      canvas.drawCircle(
        center,
        w * 0.09,
        Paint()..color = const Color(0x33FFFFFF),
      );
      return;
    }

    // A small isometric grass block: top, left, right.
    final cx = w * 0.5;
    final cy = h * 0.48;
    final rx = w * 0.27;
    final ry = h * 0.15;
    final top = Path()
      ..moveTo(cx, cy - ry)
      ..lineTo(cx + rx, cy)
      ..lineTo(cx, cy + ry)
      ..lineTo(cx - rx, cy)
      ..close();
    final left = Path()
      ..moveTo(cx - rx, cy)
      ..lineTo(cx, cy + ry)
      ..lineTo(cx, cy + ry + h * 0.20)
      ..lineTo(cx - rx, cy + h * 0.20)
      ..close();
    final right = Path()
      ..moveTo(cx + rx, cy)
      ..lineTo(cx, cy + ry)
      ..lineTo(cx, cy + ry + h * 0.20)
      ..lineTo(cx + rx, cy + h * 0.20)
      ..close();
    canvas.drawPath(left, Paint()..color = const Color(0xFF2C5A3B));
    canvas.drawPath(right, Paint()..color = const Color(0xFF1C3B28));
    canvas.drawPath(top, Paint()..color = const Color(0xFFB9F8C8));
    final edge = Paint()
      ..color = ink.withValues(alpha: 0.38)
      ..style = PaintingStyle.stroke
      ..strokeWidth = math.max(0.8, w * 0.018);
    canvas
      ..drawPath(top, edge)
      ..drawPath(left, edge)
      ..drawPath(right, edge);
    final pixel = Paint()..color = const Color(0x55204B31);
    for (final offset in [
      Offset(cx - rx * 0.55, cy + h * 0.06),
      Offset(cx + rx * 0.18, cy + h * 0.16),
      Offset(cx - rx * 0.12, cy + h * 0.25),
    ]) {
      canvas.drawRect(
        Rect.fromCenter(center: offset, width: w * 0.045, height: w * 0.045),
        pixel,
      );
    }
  }

  @override
  bool shouldRepaint(_GameMarkPainter oldDelegate) =>
      oldDelegate.sunrise != sunrise;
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
    final accent = game.id.contains('sunrise') ? launcherWarm : launcherAccent;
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
              GameMark(gameId: game.id, size: 46),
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
                      '$instances instance${instances == 1 ? '' : 's'}',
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

class InstanceRow extends StatelessWidget {
  const InstanceRow({
    super.key,
    required this.instance,
    required this.onPlay,
    required this.onInstall,
    this.onManage,
    this.compact = false,
    this.busy = false,
  });

  final Instance instance;
  final VoidCallback onPlay;
  final VoidCallback onInstall;
  final VoidCallback? onManage;
  final bool compact;
  final bool busy;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final accent = instance.gameId.contains('sunrise')
        ? launcherWarm
        : launcherAccent;
    final action = instance.installed
        ? FilledButton.icon(
            onPressed: busy ? null : onPlay,
            icon: GlyphIcon(LauncherGlyphs.play, size: 15),
            label: const Text('Play'),
          )
        : FilledButton.icon(
            onPressed: busy ? null : onInstall,
            icon: GlyphIcon(LauncherGlyphs.download, size: 15),
            label: const Text('Install'),
          );
    final details = Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          children: [
            Flexible(
              child: Text(
                instance.name,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: AppTextStyle.headline.of(context, emphasized: true),
              ),
            ),
            if (instance.selected) ...[
              const SizedBox(width: 8),
              StatusPill(label: 'DEFAULT', color: accent),
            ],
          ],
        ),
        const SizedBox(height: 3),
        Text(
          '${instanceMeta(instance)} · ${instance.installed ? 'Ready' : 'Not installed'}',
          maxLines: 1,
          overflow: TextOverflow.ellipsis,
          style: AppTextStyle.footnote
              .of(context)
              .copyWith(color: scheme.onSurfaceVariant),
        ),
      ],
    );
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
      child: compact
          ? Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Row(
                  children: [
                    GameMark(gameId: instance.gameId, size: 40),
                    const SizedBox(width: 12),
                    Expanded(child: details),
                    if (onManage != null)
                      IconButton(
                        onPressed: busy ? null : onManage,
                        icon: GlyphIcon(LauncherGlyphs.settings, size: 18),
                        tooltip: 'Manage instance',
                      ),
                  ],
                ),
                const SizedBox(height: 12),
                SizedBox(width: double.infinity, child: action),
              ],
            )
          : Row(
              children: [
                GameMark(gameId: instance.gameId, size: 42),
                const SizedBox(width: 13),
                Expanded(child: details),
                const SizedBox(width: 12),
                if (onManage != null)
                  IconButton(
                    onPressed: busy ? null : onManage,
                    icon: GlyphIcon(LauncherGlyphs.settings, size: 18),
                    tooltip: 'Manage instance',
                  ),
                const SizedBox(width: 6),
                action,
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
          GameMark(gameId: controller.lastGameId ?? 'eco:minecraft', size: 38),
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
                    gameId: controller.lastGameId ?? 'eco:minecraft',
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

/// First-run setup that creates real local state through the daemon: an
/// offline account first, then a Minecraft instance. Install consent remains a
/// separate review sheet; this card never downloads anything.
class SetupCard extends StatefulWidget {
  const SetupCard({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<SetupCard> createState() => _SetupCardState();
}

class _SetupCardState extends State<SetupCard> {
  final _player = TextEditingController(text: 'Player');
  final _instance = TextEditingController(text: 'Minecraft');
  final _version = TextEditingController(text: '1.21.1');
  final _loaderVersion = TextEditingController();
  var _loader = '';
  var _submitting = false;

  bool get _needsAccount =>
      widget.controller.overview?.accounts.isEmpty ?? true;

  @override
  void dispose() {
    _player.dispose();
    _instance.dispose();
    _version.dispose();
    _loaderVersion.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_submitting) return;
    _submitting = true;
    try {
      if (_needsAccount) {
        await widget.controller.createOfflineAccount(_player.text);
        return;
      }
      var loaderVersion = _loaderVersion.text.trim();
      if (_loader.isNotEmpty && loaderVersion.isEmpty) {
        final list = await widget.controller.loadLoaderVersions(
          loader: _loader,
          minecraft: _version.text.trim(),
        );
        if (list == null) return;
        final supported = list.versions.where((version) => version.supported);
        final chosen =
            supported.where((version) => version.recommended).firstOrNull ??
            supported.firstOrNull;
        if (chosen == null) {
          widget.controller.reportError(
            'No ${_loaderLabel(_loader)} build is published for '
            'Minecraft ${_version.text.trim()}.',
          );
          return;
        }
        loaderVersion = chosen.version;
      }
      await widget.controller.createInstance(
        name: _instance.text,
        version: _version.text,
        loader: _loader,
        loaderVersion: loaderVersion,
      );
    } finally {
      _submitting = false;
    }
    // A successful create refreshes the overview; the card then either switches
    // from account to instance mode or gives way to the normal install flow.
  }

  static String _loaderLabel(String loader) => switch (loader) {
    'fabric' => 'Fabric',
    'quilt' => 'Quilt',
    'forge' => 'Forge',
    'neoforge' => 'NeoForge',
    'liteloader' => 'LiteLoader',
    _ => 'Vanilla',
  };

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final account = _needsAccount;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 28,
      padding: const EdgeInsets.all(24),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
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
                  account ? LauncherGlyphs.person : LauncherGlyphs.gamepad,
                  size: 21,
                  color: scheme.primary,
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      account ? 'Create a player' : 'Create an instance',
                      style: AppTextStyle.title3.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      account
                          ? 'A local offline account is enough to start. No password leaves this machine.'
                          : 'Choose the name and version you want to install. This only records state; downloads ask separately.',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(
                            color: scheme.onSurfaceVariant,
                            height: 1.4,
                          ),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 20),
          if (account)
            TextField(
              controller: _player,
              textInputAction: TextInputAction.done,
              onSubmitted: (_) => _submit(),
              decoration: const InputDecoration(hintText: 'Player name'),
            )
          else ...[
            TextField(
              controller: _instance,
              decoration: const InputDecoration(hintText: 'Instance name'),
            ),
            const SizedBox(height: 10),
            TextField(
              controller: _version,
              textInputAction: TextInputAction.done,
              onSubmitted: (_) => _submit(),
              decoration: const InputDecoration(
                hintText: 'Minecraft version, for example 1.21.1',
              ),
            ),
            const SizedBox(height: 14),
            Text(
              'Mod loader',
              style: AppTextStyle.caption1
                  .of(context, emphasized: true)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const SizedBox(height: 8),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                for (final (value, label) in const [
                  ('', 'Vanilla'),
                  ('fabric', 'Fabric'),
                  ('quilt', 'Quilt'),
                  ('forge', 'Forge'),
                  ('neoforge', 'NeoForge'),
                  ('liteloader', 'LiteLoader'),
                ])
                  _LoaderChoice(
                    label: label,
                    selected: _loader == value,
                    onTap: () => setState(() {
                      _loader = value;
                      _loaderVersion.clear();
                    }),
                  ),
              ],
            ),
            if (_loader.isNotEmpty) ...[
              const SizedBox(height: 10),
              TextField(
                controller: _loaderVersion,
                textInputAction: TextInputAction.done,
                onSubmitted: (_) => _submit(),
                decoration: InputDecoration(
                  hintText:
                      '${_loaderLabel(_loader)} version '
                      '(blank picks the recommended build)',
                ),
              ),
            ],
          ],
          const SizedBox(height: 18),
          Row(
            children: [
              FilledButton(
                onPressed: _submit,
                child: Text(account ? 'Create account' : 'Create instance'),
              ),
              const SizedBox(width: 12),
              if (!account)
                Text(
                  '${_loaderLabel(_loader)} · install next',
                  style: AppTextStyle.caption1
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

class _LoaderChoice extends StatelessWidget {
  const _LoaderChoice({
    required this.label,
    required this.selected,
    required this.onTap,
  });

  final String label;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return GestureDetector(
      onTap: onTap,
      child: AnimatedContainer(
        duration: const Duration(milliseconds: 140),
        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
        decoration: ShapeDecoration(
          color: selected
              ? scheme.primary.withValues(alpha: 0.16)
              : scheme.surfaceContainerHigh,
          shape: AppShape.full.copyWith(
            side: BorderSide(
              color: selected
                  ? scheme.primary.withValues(alpha: 0.55)
                  : scheme.outlineVariant.withValues(alpha: 0.55),
            ),
          ),
        ),
        child: Text(
          label,
          style: AppTextStyle.caption1
              .of(context, emphasized: selected)
              .copyWith(
                color: selected ? scheme.primary : scheme.onSurfaceVariant,
              ),
        ),
      ),
    );
  }
}
