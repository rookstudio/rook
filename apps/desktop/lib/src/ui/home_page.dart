import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

class HomePage extends StatelessWidget {
  const HomePage({
    super.key,
    required this.controller,
    required this.onInstall,
    required this.onPlay,
    required this.onManage,
    required this.onOpenLibrary,
  });

  final LauncherController controller;
  final ValueChanged<Instance> onInstall;
  final ValueChanged<Instance> onPlay;
  final ValueChanged<Instance> onManage;
  final VoidCallback onOpenLibrary;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final overview = controller.overview;
    final account = selectedAccount(overview);
    final game = primaryGame(overview);
    final instance = selectedInstance(game);
    final instances = [
      for (final game in overview?.games ?? const <Game>[])
        for (final instance in game.instances) instance,
    ];
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        final compact = constraints.maxWidth < 680;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // HOME',
                title: _greeting(account?.username),
                subtitle: game?.ready == true
                    ? 'Everything is ready. Pick an instance and get in.'
                    : 'Finish setup once, then the launcher stays out of the way.',
                trailing: wide
                    ? StatusPill(
                        label: '${overview?.games.length ?? 0} ECOSYSTEMS',
                        color: scheme.primary,
                        icon: LauncherGlyphs.sparkle,
                      )
                    : null,
              ),
              if (controller.error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: controller.error!,
                  onDismiss: controller.dismissError,
                ),
              ],
              const SizedBox(height: 24),
              if (game != null && (account == null || instance == null))
                SetupCard(controller: controller)
              else if (game != null && instance != null)
                wide
                    ? SizedBox(
                        height: 440,
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: [
                            Expanded(
                              flex: 7,
                              child: _FeaturedGame(
                                game: game,
                                instance: instance,
                                onPlay: () => onPlay(instance),
                                onOpenLibrary: onOpenLibrary,
                                busy: controller.operationRunning,
                              ),
                            ),
                            const SizedBox(width: 18),
                            Expanded(
                              flex: 4,
                              child: _AccountCard(
                                account: account,
                                overview: overview,
                              ),
                            ),
                          ],
                        ),
                      )
                    : Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          _FeaturedGame(
                            game: game,
                            instance: instance,
                            onPlay: () => onPlay(instance),
                            onOpenLibrary: onOpenLibrary,
                            busy: controller.operationRunning,
                          ),
                          const SizedBox(height: 16),
                          _AccountCard(account: account, overview: overview),
                        ],
                      )
              else
                EmptyState(
                  title: 'No game is configured',
                  body:
                      'The daemon returned an overview without a launchable ecosystem. '
                      'Refresh or open Library to inspect what was discovered.',
                  icon: LauncherGlyphs.gamepad,
                  action: FilledButton(
                    onPressed: controller.refresh,
                    child: const Text('Refresh overview'),
                  ),
                ),
              const SizedBox(height: 30),
              SectionHeader(
                title: 'Your games',
                caption:
                    'Every ecosystem the daemon can drive from this surface.',
                trailing: TextButton(
                  onPressed: onOpenLibrary,
                  child: const Text('Open library'),
                ),
              ),
              const SizedBox(height: 12),
              if ((overview?.games ?? const <Game>[]).isEmpty)
                EmptyState(
                  title: 'No ecosystems discovered',
                  body: 'Install a game module or refresh the overview to see it here.',
                  icon: LauncherGlyphs.library,
                )
              else
                LayoutBuilder(
                  builder: (context, inner) {
                    final cards = [
                      for (final game in overview!.games)
                        GameSummaryCard(
                          game: game,
                          selected: game.id == primaryGame(overview)?.id,
                          onPressed: onOpenLibrary,
                        ),
                    ];
                    if (inner.maxWidth < 720) {
                      return Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          for (final (index, card) in cards.indexed) ...[
                            if (index > 0) const SizedBox(height: 12),
                            card,
                          ],
                        ],
                      );
                    }
                    return Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        for (final (index, card) in cards.indexed) ...[
                          if (index > 0) const SizedBox(width: 14),
                          Expanded(child: card),
                        ],
                      ],
                    );
                  },
                ),
              const SizedBox(height: 30),
              SectionHeader(
                title: 'Instances',
                caption: instances.isEmpty
                    ? 'Nothing has been created yet.'
                    : '${instances.length} ready to inspect. Install or launch without leaving Home.',
                trailing: TextButton(
                  onPressed: onOpenLibrary,
                  child: const Text('Manage'),
                ),
              ),
              const SizedBox(height: 12),
              if (instances.isEmpty)
                EmptyState(
                  title: 'No instances yet',
                  body:
                      'Create an instance above, then install it once. '
                      'The same consent contract is used by the CLI and this window.',
                  icon: LauncherGlyphs.folder,
                )
              else
                for (final (index, instance) in instances.indexed) ...[
                  if (index > 0) const SizedBox(height: 10),
                  InstanceRow(
                    instance: instance,
                    compact: compact,
                    busy: controller.operationRunning,
                    onPlay: () => onPlay(instance),
                    onInstall: () => onInstall(instance),
                    onManage: () => onManage(instance),
                  ),
                ],
            ],
          ),
        );
      },
    );
  }

  static String _greeting(String? name) {
    final who = name == null || name.isEmpty ? 'back' : name;
    final hour = DateTime.now().hour;
    final part = hour < 5
        ? 'Night'
        : hour < 12
        ? 'Morning'
        : hour < 18
        ? 'Afternoon'
        : 'Evening';
    return '$part, $who.';
  }
}

class _FeaturedGame extends StatelessWidget {
  const _FeaturedGame({
    required this.game,
    required this.instance,
    required this.onPlay,
    required this.onOpenLibrary,
    required this.busy,
  });

  final Game game;
  final Instance instance;
  final VoidCallback onPlay;
  final VoidCallback onOpenLibrary;
  final bool busy;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return SizedBox(
      height: 440,
      child: Card(
        fill: const Color(0xFF11261A),
        radius: 32,
        padding: EdgeInsets.zero,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(32),
          child: Stack(
            fit: StackFit.expand,
            children: [
              CustomPaint(painter: _HeroPatternPainter(scheme.primary)),
              Positioned(
                right: -58,
                bottom: -76,
                child: Opacity(
                  opacity: 0.16,
                  child: GameMark(gameId: game.id, size: 280),
                ),
              ),
              Positioned(
                left: 0,
                top: 0,
                bottom: 0,
                width: 3,
                child: ColoredBox(color: scheme.primary),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(28, 24, 28, 24),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        StatusPill(
                          label: 'FEATURED GAME',
                          color: scheme.primary,
                          icon: LauncherGlyphs.sparkle,
                        ),
                        const Spacer(),
                        StatusPill(
                          label: game.ready ? 'READY' : 'SETUP NEEDED',
                          color: game.ready ? scheme.primary : scheme.tertiary,
                        ),
                      ],
                    ),
                    const Spacer(),
                    MonoLabel(
                      '${game.name.toUpperCase()} // ${instance.gameVersion}',
                      color: scheme.primary.withValues(alpha: 0.9),
                      size: 11,
                    ),
                    const SizedBox(height: 8),
                    Text(
                      instance.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.display
                          .of(context, emphasized: true)
                          .copyWith(
                            height: 0.98,
                            letterSpacing: -1.6,
                            color: const Color(0xFFF3FFF6),
                          ),
                    ),
                    const SizedBox(height: 7),
                    Text(
                      '${instanceLoader(instance)} · offline profile · ${instance.installed ? 'installed' : 'not installed'}',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: const Color(0xFFB9D2C0)),
                    ),
                    const SizedBox(height: 20),
                    Wrap(
                      spacing: 10,
                      runSpacing: 8,
                      children: [
                        FilledButton.icon(
                          onPressed: busy
                              ? null
                              : instance.installed
                              ? onPlay
                              : onOpenLibrary,
                          icon: GlyphIcon(
                            instance.installed
                                ? LauncherGlyphs.play
                                : LauncherGlyphs.download,
                            size: 16,
                          ),
                          label: Text(
                            instance.installed ? 'Play now' : 'Finish setup',
                          ),
                        ),
                        TextButton(
                          onPressed: onOpenLibrary,
                          child: const Text('View instances'),
                        ),
                      ],
                    ),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _AccountCard extends StatelessWidget {
  const _AccountCard({required this.account, required this.overview});

  final Account? account;
  final Overview? overview;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final games = overview?.games.length ?? 0;
    final instances =
        overview?.games.fold<int>(
          0,
          (sum, game) => sum + game.instances.length,
        ) ??
        0;
    final installed =
        overview?.games.fold<int>(
          0,
          (sum, game) =>
              sum +
              game.instances.where((instance) => instance.installed).length,
        ) ??
        0;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 32,
      padding: const EdgeInsets.all(22),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              MonoLabel('ACTIVE PROFILE'),
              const Spacer(),
              StatusPill(
                label: account?.offline == true ? 'OFFLINE' : 'ONLINE',
                color: scheme.secondary,
              ),
            ],
          ),
          const SizedBox(height: 22),
          Row(
            children: [
              AccountAvatar(name: account?.username ?? '?', size: 48),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      account?.username ?? 'No account',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.title3.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 2),
                    Text(
                      account?.provider ?? 'offline',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 22),
          Container(
            height: 1,
            color: scheme.outlineVariant.withValues(alpha: 0.6),
          ),
          const SizedBox(height: 16),
          _AccountStat(label: 'Ecosystems', value: '$games'),
          const SizedBox(height: 11),
          _AccountStat(label: 'Instances', value: '$instances'),
          const SizedBox(height: 11),
          _AccountStat(label: 'Installed', value: '$installed'),
          const SizedBox(height: 18),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: ShapeDecoration(
              color: scheme.surfaceContainerLow,
              shape: AppShape.md,
            ),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                GlyphIcon(
                  LauncherGlyphs.info,
                  size: 15,
                  color: scheme.secondary,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    'Offline accounts never send a password. The real daemon '
                    'owns the account store; this window only renders it.',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          Container(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 11),
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.08),
              shape: AppShape.md,
            ),
            child: Row(
              children: [
                StatusDot(
                  color: installed == instances && instances > 0
                      ? scheme.primary
                      : scheme.tertiary,
                  size: 6,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    installed == instances && instances > 0
                        ? 'All instances are installed'
                        : 'Finish setup to play',
                    style: AppTextStyle.caption1
                        .of(context, emphasized: true)
                        .copyWith(
                          color: installed == instances && instances > 0
                              ? scheme.primary
                              : scheme.tertiary,
                        ),
                  ),
                ),
                MonoLabel('$installed/$instances'),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _AccountStat extends StatelessWidget {
  const _AccountStat({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Row(
      children: [
        Expanded(
          child: Text(
            label,
            style: AppTextStyle.footnote
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
        ),
        Text(
          value,
          style: AppTextStyle.footnote
              .of(context, emphasized: true)
              .copyWith(fontFamily: 'monospace'),
        ),
      ],
    );
  }
}

class _HeroPatternPainter extends CustomPainter {
  const _HeroPatternPainter(this.accent);

  final Color accent;

  @override
  void paint(Canvas canvas, Size size) {
    final grid = Paint()
      ..color = const Color(0x14FFFFFF)
      ..strokeWidth = 1;
    for (var x = 0.0; x < size.width; x += 34) {
      canvas.drawLine(Offset(x, 0), Offset(x, size.height), grid);
    }
    for (var y = 0.0; y < size.height; y += 34) {
      canvas.drawLine(Offset(0, y), Offset(size.width, y), grid);
    }
    final glow = Paint()
      ..shader =
          RadialGradient(
            colors: [
              accent.withValues(alpha: 0.22),
              accent.withValues(alpha: 0),
            ],
          ).createShader(
            Rect.fromCircle(
              center: Offset(size.width * 0.74, size.height * 0.38),
              radius: math.max(size.width, size.height) * 0.62,
            ),
          );
    canvas.drawRect(Offset.zero & size, glow);
    final diagonal = Paint()
      ..color = accent.withValues(alpha: 0.12)
      ..strokeWidth = 1;
    for (var x = -size.height; x < size.width; x += 22) {
      canvas.drawLine(
        Offset(x, size.height),
        Offset(x + size.height, 0),
        diagonal,
      );
    }
  }

  @override
  bool shouldRepaint(_HeroPatternPainter oldDelegate) =>
      oldDelegate.accent != accent;
}
