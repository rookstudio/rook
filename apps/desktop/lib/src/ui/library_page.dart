import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/instance_tools.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';
import 'package:relauncher_desktop/src/ui/theme.dart';

class LibraryPage extends StatelessWidget {
  const LibraryPage({
    super.key,
    required this.controller,
    required this.onInstall,
    required this.onPlay,
    required this.onManage,
  });

  final LauncherController controller;
  final ValueChanged<Instance> onInstall;
  final ValueChanged<Instance> onPlay;
  final ValueChanged<Instance> onManage;

  @override
  Widget build(BuildContext context) {
    final overview = controller.overview;
    final games = overview?.games ?? const <Game>[];
    final instanceCount = games.fold<int>(
      0,
      (sum, game) => sum + game.instances.length,
    );
    final installed = games.fold<int>(
      0,
      (sum, game) =>
          sum + game.instances.where((instance) => instance.installed).length,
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
                eyebrow: 'RELAUNCHER // LIBRARY',
                title: 'Library',
                subtitle:
                    '$instanceCount instance${instanceCount == 1 ? '' : 's'} · '
                    '$installed installed · ${games.length} ecosystem${games.length == 1 ? '' : 's'}',
                trailing: wide
                    ? StatusPill(
                        label: 'OFFLINE READY',
                        color: context.colorScheme.primary,
                        icon: LauncherGlyphs.checkCircle,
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
              if (games.isEmpty)
                EmptyState(
                  title: 'Nothing in the library',
                  body: 'The daemon has not reported any ecosystems. Refresh to ask it again.',
                  icon: LauncherGlyphs.library,
                  action: FilledButton(
                    onPressed: controller.refresh,
                    child: const Text('Refresh overview'),
                  ),
                )
              else
                for (final (index, game) in games.indexed) ...[
                  if (index > 0) const SizedBox(height: 26),
                  _GameSection(
                    game: game,
                    controller: controller,
                    compact: compact,
                    onInstall: onInstall,
                    onPlay: onPlay,
                    onManage: onManage,
                  ),
                ],
            ],
          ),
        );
      },
    );
  }
}

class _GameSection extends StatelessWidget {
  const _GameSection({
    required this.game,
    required this.controller,
    required this.compact,
    required this.onInstall,
    required this.onPlay,
    required this.onManage,
  });

  final Game game;
  final LauncherController controller;
  final bool compact;
  final ValueChanged<Instance> onInstall;
  final ValueChanged<Instance> onPlay;
  final ValueChanged<Instance> onManage;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final accent = game.id.contains('sunrise') ? launcherWarm : launcherAccent;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          children: [
            GameMark(gameId: game.id, size: 38),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    game.name,
                    style: AppTextStyle.title2.of(context, emphasized: true),
                  ),
                  const SizedBox(height: 2),
                  Text(
                    game.summary,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.footnote
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
              ),
            ),
            if (game.id.contains('minecraft'))
              TextButton(
                onPressed: () => showCreateInstance(context, controller),
                child: const Text('New instance'),
              ),
            StatusPill(
              label: game.ready ? 'READY' : 'SETUP',
              color: game.ready ? accent : scheme.tertiary,
            ),
          ],
        ),
        const SizedBox(height: 12),
        if (game.instances.isEmpty && game.id == 'eco:minecraft')
          SetupCard(controller: controller)
        else if (game.instances.isEmpty)
          Card(
            fill: scheme.surfaceContainer,
            radius: 24,
            padding: const EdgeInsets.all(20),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  game.ready
                      ? 'No instances yet'
                      : 'This ecosystem is not ready',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
                const SizedBox(height: 5),
                Text(
                  game.next.isEmpty
                      ? 'The daemon will add instances here when they exist.'
                      : game.next,
                  style: AppTextStyle.footnote
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
                if (game.steps.isNotEmpty) ...[
                  const SizedBox(height: 14),
                  Wrap(
                    spacing: 7,
                    runSpacing: 7,
                    children: [
                      for (final step in game.steps)
                        StatusPill(
                          label: step.label,
                          color: step.done ? scheme.primary : scheme.outline,
                          icon: step.done
                              ? LauncherGlyphs.checkCircle
                              : LauncherGlyphs.info,
                        ),
                    ],
                  ),
                ],
              ],
            ),
          )
        else
          for (final (index, instance) in game.instances.indexed) ...[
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
    );
  }
}
