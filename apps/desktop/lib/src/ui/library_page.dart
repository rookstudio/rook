import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_form.dart';
import 'package:rook_desktop/src/ui/local_library_view.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

class LibraryPage extends StatefulWidget {
  const LibraryPage({
    super.key,
    required this.controller,
    required this.onOpenGame,
    required this.onOpenDiscover,
  });

  final LauncherController controller;
  final ValueChanged<Game> onOpenGame;
  final VoidCallback onOpenDiscover;

  @override
  State<LibraryPage> createState() => _LibraryPageState();
}

class _LibraryPageState extends State<LibraryPage> {
  LocalLibraryGame? _selected;

  LauncherController get controller => widget.controller;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(() async {
      await controller.loadCommandCatalog();
      await controller.loadLocalLibrary();
    });
  }

  Future<void> _openCatalogCommand(CatalogCommand command) async {
    await showCommandForm(context, controller, command);
    if (!mounted) return;
    await controller.loadLocalLibrary(force: true);
  }

  void _openWorkspace(String gameId) {
    final game = gameById(controller.overview, gameId);
    if (game != null) widget.onOpenGame(game);
  }

  void _openModuleWorkspace(LocalLibraryGame entry) {
    // The overview is display-name deduplicated and may contain a different id for the same
    // game. Exact id wins; the display name keeps the row reachable when it was deduplicated.
    final exact = gameById(controller.overview, entry.platformId);
    final fallback = exact == null
        ? controller.overview?.games
              .where((game) => game.name == entry.name)
              .firstOrNull
        : null;
    final game = exact ?? fallback;
    if (game != null) widget.onOpenGame(game);
  }

  @override
  Widget build(BuildContext context) {
    final selected = _selected;
    if (selected != null) {
      final exact = gameById(controller.overview, selected.platformId);
      final workspace =
          exact ??
          (selected.stale
              ? null
              : controller.overview?.games
                    .where((game) => game.name == selected.name)
                    .firstOrNull);
      return LocalGameDetail(
        controller: controller,
        item: selected,
        onBack: () => setState(() => _selected = null),
        onOpenWorkspace: workspace == null ? null : _openWorkspace,
      );
    }
    final overview = controller.overview;
    final local = controller.localLibrary;
    final allGames = overview?.games ?? const <Game>[];
    final moduleGames = uncoveredOverviewGames(local, allGames);
    final entryCount = local?.games.length ?? 0;
    final instanceCount = allGames.fold<int>(
      0,
      (sum, game) => sum + game.instances.length,
    );
    final installed = allGames.fold<int>(
      0,
      (sum, game) =>
          sum + game.instances.where((instance) => instance.installed).length,
    );
    final subtitle = StringBuffer(
      '$entryCount entr${entryCount == 1 ? 'y' : 'ies'} · '
      '$instanceCount instance${instanceCount == 1 ? '' : 's'} · '
      '$installed installed',
    );
    if (local != null && moduleGames.isNotEmpty) {
      subtitle.write(
        ' · ${moduleGames.length} module card'
        '${moduleGames.length == 1 ? '' : 's'}',
      );
    }
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'ROOK // LIBRARY',
                title: 'Library',
                subtitle: subtitle.toString(),
                trailing: wide
                    ? StatusPill(
                        label: 'MODULE DRIVEN',
                        color: context.colorScheme.primary,
                        icon: LauncherGlyphs.library,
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
              if (controller.localLibraryLoading)
                const Padding(
                  padding: EdgeInsets.symmetric(vertical: 20),
                  child: LinearProgressIndicator(),
                )
              else ...[
                if (controller.localLibraryError != null)
                  ErrorBanner(
                    message: controller.localLibraryError!,
                    onDismiss: controller.dismissError,
                  ),
                if (local != null)
                  LocalLibraryBrowser(
                    controller: controller,
                    games: local.games,
                    onOpen: (game) => setState(() => _selected = game),
                    onOpenWorkspace: _openModuleWorkspace,
                    onCommand: _openCatalogCommand,
                  ),
                if (local != null && moduleGames.isNotEmpty) ...[
                  const SizedBox(height: 24),
                  SectionHeader(
                    title: 'Other modules',
                    caption:
                        'Cards for modules whose games the library listing did '
                        'not include.',
                  ),
                ],
                if (moduleGames.isEmpty) ...[
                  if (local == null)
                    EmptyState(
                      title: 'Nothing in the library',
                      body:
                          'Games ship separately. Discover installs a signed game '
                          'package; its workspace appears here after a refresh. The '
                          'launcher never bundles a game.',
                      icon: LauncherGlyphs.library,
                      action: FilledButton(
                        onPressed: widget.onOpenDiscover,
                        child: const Text('Discover games'),
                      ),
                    )
                  else
                    const SizedBox.shrink(),
                ] else ...[
                  for (final (index, game) in moduleGames.indexed) ...[
                    if (index > 0) const SizedBox(height: 26),
                    _GameSection(
                      game: game,
                      onOpen: () => widget.onOpenGame(game),
                    ),
                  ],
                ],
              ],
            ],
          ),
        );
      },
    );
  }
}

class _GameSection extends StatelessWidget {
  const _GameSection({required this.game, required this.onOpen});

  final Game game;
  final VoidCallback onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final accent = gameAccent(game.id);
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
            OutlinedButton(
              onPressed: onOpen,
              child: const Text('Open workspace'),
            ),
            const SizedBox(width: 8),
            StatusPill(
              label: game.ready ? 'READY' : 'SETUP',
              color: game.ready ? accent : scheme.tertiary,
            ),
          ],
        ),
        if (game.steps.isNotEmpty) ...[
          const SizedBox(height: 10),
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
        const SizedBox(height: 12),
        if (!game.capabilities.contributesInstances)
          Card(
            fill: scheme.surfaceContainer,
            radius: 22,
            padding: const EdgeInsets.all(18),
            child: Row(
              children: [
                Expanded(
                  child: Text(
                    game.next.isEmpty
                        ? 'Readiness only; open the workspace for this module\'s commands.'
                        : 'Next: ${game.next}',
                    style: AppTextStyle.footnote
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
                const SizedBox(width: 10),
                TextButton(onPressed: onOpen, child: const Text('Open')),
              ],
            ),
          )
        else if (game.instances.isEmpty)
          Card(
            fill: scheme.surfaceContainer,
            radius: 22,
            padding: const EdgeInsets.all(18),
            child: Row(
              children: [
                Expanded(
                  child: Text(
                    game.ready
                        ? 'No instances yet. Open the workspace and run a create command.'
                        : game.next.isEmpty
                        ? 'This module is not ready yet.'
                        : 'Next: ${game.next}',
                    style: AppTextStyle.footnote
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
                const SizedBox(width: 10),
                TextButton(onPressed: onOpen, child: const Text('Open')),
              ],
            ),
          )
        else
          for (final (index, instance) in game.instances.indexed) ...[
            if (index > 0) const SizedBox(height: 8),
            _InstanceLine(instance: instance, onOpen: onOpen),
          ],
      ],
    );
  }
}

class _InstanceLine extends StatelessWidget {
  const _InstanceLine({required this.instance, required this.onOpen});

  final Instance instance;
  final VoidCallback onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.fromLTRB(14, 11, 8, 11),
      child: Row(
        children: [
          GameMark(
            gameId: instance.gameId,
            size: 36,
            imagePath: instance.imagePath.isEmpty ? null : instance.imagePath,
          ),
          const SizedBox(width: 10),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(
                      child: Text(
                        instance.name,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.subheadline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    if (instance.selected) ...[
                      const SizedBox(width: 7),
                      StatusPill(
                        label: 'DEFAULT',
                        color: gameAccent(instance.gameId),
                      ),
                    ],
                  ],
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
          TextButton(onPressed: onOpen, child: const Text('Open')),
        ],
      ),
    );
  }
}
