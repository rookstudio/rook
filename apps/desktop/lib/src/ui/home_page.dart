import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

class HomePage extends StatelessWidget {
  const HomePage({
    super.key,
    required this.controller,
    required this.onOpenLibrary,
    required this.onOpenAccounts,
    required this.onOpenDiscover,
    required this.onOpenGame,
  });

  final LauncherController controller;
  final VoidCallback onOpenLibrary;
  final VoidCallback onOpenAccounts;
  final VoidCallback onOpenDiscover;
  final ValueChanged<Game> onOpenGame;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final overview = controller.overview;
    final account = selectedAccount(overview);
    final games = overview?.games ?? const <Game>[];
    final game = primaryGame(overview);
    final usesAccounts = games.any((game) => game.capabilities.usesAccounts);
    Widget noGame() => EmptyState(
      title: 'No game is installed',
      body:
          'Games ship separately from the launcher. Open Discover, install a '
          'signed game package, and its workspace appears here after the next '
          'refresh. Nothing is bundled into the base launcher.',
      icon: LauncherGlyphs.gamepad,
      action: FilledButton(
        onPressed: onOpenDiscover,
        child: const Text('Discover games'),
      ),
    );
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
                eyebrow: 'ROOK // HOME',
                title: _greeting(account?.username),
                subtitle: games.isEmpty
                    ? 'No game module is installed yet.'
                    : 'Every installed module gets its own workspace. This page '
                          'is the shared account and readiness view.',
                trailing: wide
                    ? StatusPill(
                        label: '${games.length} MODULES',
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
              if (!usesAccounts)
                game == null
                    ? noGame()
                    : _FeaturedGame(
                        game: game,
                        onOpen: () => onOpenGame(game),
                        onOpenLibrary: onOpenLibrary,
                      )
              else if (account == null)
                _AccountPrompt(onOpenAccounts: onOpenAccounts)
              else if (game != null)
                wide
                    ? SizedBox(
                        height: 380,
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: [
                            Expanded(
                              flex: 7,
                              child: _FeaturedGame(
                                game: game,
                                onOpen: () => onOpenGame(game),
                                onOpenLibrary: onOpenLibrary,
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
                            onOpen: () => onOpenGame(game),
                            onOpenLibrary: onOpenLibrary,
                          ),
                          const SizedBox(height: 16),
                          _AccountCard(account: account, overview: overview),
                        ],
                      )
              else
                noGame(),
              const SizedBox(height: 30),
              SectionHeader(
                title: 'Your games',
                caption:
                    'Each module owns its instances, commands and readiness.',
                trailing: TextButton(
                  onPressed: onOpenLibrary,
                  child: const Text('Open library'),
                ),
              ),
              const SizedBox(height: 12),
              if (games.isEmpty)
                EmptyState(
                  title: 'No modules discovered',
                  body:
                      'Games ship as separate packages. Discover installs a '
                      'signed package; its workspace appears here after a restart.',
                  icon: LauncherGlyphs.library,
                  action: FilledButton(
                    onPressed: onOpenDiscover,
                    child: const Text('Discover games'),
                  ),
                )
              else
                LayoutBuilder(
                  builder: (context, inner) {
                    final cards = [
                      for (final game in games)
                        GameSummaryCard(
                          game: game,
                          selected: game.id == primaryGame(overview)?.id,
                          onPressed: () => onOpenGame(game),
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
                caption: games.isEmpty
                    ? 'No module has reported an instance yet.'
                    : 'Open a game workspace to create, install, configure or play.',
                trailing: TextButton(
                  onPressed: onOpenLibrary,
                  child: const Text('Manage'),
                ),
              ),
              const SizedBox(height: 12),
              if (games.every((game) => game.instances.isEmpty))
                EmptyState(
                  title: 'No instances yet',
                  body:
                      'Open a game workspace and run its create command. The '
                      'module owns the instance format and validation.',
                  icon: LauncherGlyphs.folder,
                )
              else
                for (final game in games)
                  for (final instance in game.instances) ...[
                    _InstanceRow(
                      instance: instance,
                      compact: compact,
                      onOpen: () => onOpenGame(game),
                    ),
                    const SizedBox(height: 9),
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

class _AccountPrompt extends StatelessWidget {
  const _AccountPrompt({required this.onOpenAccounts});

  final VoidCallback onOpenAccounts;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 28,
      padding: const EdgeInsets.all(24),
      child: Row(
        children: [
          Container(
            width: 48,
            height: 48,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.12),
              shape: AppShape.full,
            ),
            child: GlyphIcon(
              LauncherGlyphs.person,
              size: 23,
              color: scheme.primary,
            ),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Create a player first',
                  style: AppTextStyle.title3.of(context, emphasized: true),
                ),
                const SizedBox(height: 3),
                Text(
                  'Offline accounts need no password or network. Online '
                  'providers are optional modules.',
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          FilledButton(
            onPressed: onOpenAccounts,
            child: const Text('Open accounts'),
          ),
        ],
      ),
    );
  }
}

class _FeaturedGame extends StatelessWidget {
  const _FeaturedGame({
    required this.game,
    required this.onOpen,
    required this.onOpenLibrary,
  });

  final Game game;
  final VoidCallback onOpen;
  final VoidCallback onOpenLibrary;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final accent = gameAccent(game.id);
    return SizedBox(
      height: 380,
      child: Card(
        fill: scheme.surfaceContainer,
        radius: 32,
        padding: EdgeInsets.zero,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(32),
          child: Stack(
            fit: StackFit.expand,
            children: [
              CustomPaint(painter: _HeroPatternPainter(accent)),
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
                child: ColoredBox(color: accent),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(28, 24, 28, 24),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        StatusPill(
                          label: 'FEATURED MODULE',
                          color: accent,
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
                      game.id.toUpperCase(),
                      color: accent.withValues(alpha: 0.9),
                      size: 11,
                    ),
                    const SizedBox(height: 8),
                    Text(
                      game.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.display
                          .of(context, emphasized: true)
                          .copyWith(height: 0.98, letterSpacing: -1.6),
                    ),
                    const SizedBox(height: 7),
                    Text(
                      game.summary.isEmpty ? game.next : game.summary,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                    const SizedBox(height: 20),
                    Wrap(
                      spacing: 10,
                      runSpacing: 8,
                      children: [
                        FilledButton.icon(
                          onPressed: onOpen,
                          icon: GlyphIcon(LauncherGlyphs.play, size: 16),
                          label: const Text('Open game'),
                        ),
                        TextButton(
                          onPressed: onOpenLibrary,
                          child: const Text('View library'),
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

class _InstanceRow extends StatelessWidget {
  const _InstanceRow({
    required this.instance,
    required this.compact,
    required this.onOpen,
  });

  final Instance instance;
  final bool compact;
  final VoidCallback onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.fromLTRB(14, 12, 10, 12),
      child: Row(
        children: [
          GameMark(
            gameId: instance.gameId,
            size: 38,
            imagePath: instance.imagePath.isEmpty ? null : instance.imagePath,
          ),
          const SizedBox(width: 11),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  instance.name,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
                const SizedBox(height: 2),
                Text(
                  '${instanceMeta(instance)} · '
                  '${instance.installed ? 'installed' : 'not installed'}',
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
              ],
            ),
          ),
          TextButton(
            onPressed: onOpen,
            child: Text(compact ? 'Open' : 'Open workspace'),
          ),
        ],
      ),
    );
  }
}

class _AccountCard extends StatelessWidget {
  const _AccountCard({required this.account, required this.overview});

  final Account account;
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
              const MonoLabel('ACTIVE PROFILE'),
              const Spacer(),
              StatusPill(
                label: account.offline ? 'OFFLINE' : 'ONLINE',
                color: scheme.secondary,
              ),
            ],
          ),
          const SizedBox(height: 22),
          Row(
            children: [
              AccountAvatar(name: account.username, size: 48),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      account.username,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.title3.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 2),
                    Text(
                      account.provider,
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
          _AccountStat(label: 'Modules', value: '$games'),
          const SizedBox(height: 11),
          _AccountStat(label: 'Instances', value: '$instances'),
          const SizedBox(height: 11),
          _AccountStat(label: 'Installed', value: '$installed'),
          const SizedBox(height: 18),
          Text(
            'Open a game workspace for its own install, launch and settings '
            'commands. Accounts are shared; tokens stay in the OS vault.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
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
