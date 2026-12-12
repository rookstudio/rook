import 'dart:io';

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_form.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

enum _LibraryFilter { all, ready, favorites, hidden }

enum _LibrarySort { name, recent, playtime }

String formatLocalPlaytime(int seconds) {
  if (seconds <= 0) return 'Never played';
  final hours = seconds ~/ 3600;
  final minutes = (seconds % 3600) ~/ 60;
  if (hours == 0) return '${minutes}m';
  return minutes == 0 ? '${hours}h' : '${hours}h ${minutes}m';
}

String formatLocalDate(String value) {
  if (value.trim().isEmpty) return 'never';
  final parsed = DateTime.tryParse(value);
  if (parsed == null) return value;
  final local = parsed.toLocal();
  String two(int number) => number.toString().padLeft(2, '0');
  return '${local.year}-${two(local.month)}-${two(local.day)}';
}

CatalogCommand? _commandFor(
  Iterable<CatalogCommand> commands,
  List<String> path,
) {
  for (final command in commands) {
    if (command.path.length != path.length) continue;
    var matches = true;
    for (var index = 0; index < path.length; index++) {
      if (command.path[index] != path[index]) {
        matches = false;
        break;
      }
    }
    if (matches) return command;
  }
  return null;
}

class LocalLibraryBrowser extends StatefulWidget {
  const LocalLibraryBrowser({
    super.key,
    required this.controller,
    required this.games,
    required this.onOpen,
    this.onOpenWorkspace,
    required this.onCommand,
  });

  final LauncherController controller;
  final List<LocalLibraryGame> games;

  /// Opens the local detail/recipe surface. Only local entries call this.
  final ValueChanged<LocalLibraryGame> onOpen;

  /// Opens the game workspace behind a module contribution. Null when the
  /// surface has no workspace to show; module entries then stay inert instead
  /// of falling back to the local-only detail.
  final ValueChanged<LocalLibraryGame>? onOpenWorkspace;

  final ValueChanged<CatalogCommand> onCommand;

  @override
  State<LocalLibraryBrowser> createState() => _LocalLibraryBrowserState();
}

class _LocalLibraryBrowserState extends State<LocalLibraryBrowser> {
  static const _pageSize = 60;

  final _search = TextEditingController();
  var _filter = _LibraryFilter.all;
  var _sort = _LibrarySort.name;
  var _grid = true;
  var _shown = _pageSize;

  void _resetPage() => _shown = _pageSize;

  @override
  void dispose() {
    _search.dispose();
    super.dispose();
  }

  List<LocalLibraryGame> get _visible {
    final query = _search.text.trim().toLowerCase();
    final games = widget.games.where((game) {
      if (_filter != _LibraryFilter.hidden && game.hidden) return false;
      if (_filter == _LibraryFilter.hidden && !game.hidden) return false;
      if (_filter == _LibraryFilter.ready && (!game.ready || game.stale)) {
        return false;
      }
      if (_filter == _LibraryFilter.favorites && !game.favorite) return false;
      if (query.isEmpty) return true;
      return [
        game.name,
        game.developer,
        game.platform,
        ...game.genres,
        ...game.categories,
        ...game.tags,
      ].any((value) => value.toLowerCase().contains(query));
    }).toList();

    games.sort((left, right) {
      final result = switch (_sort) {
        _LibrarySort.name => left.sortKey.toLowerCase().compareTo(
          right.sortKey.toLowerCase(),
        ),
        _LibrarySort.recent => right.lastLaunchedAt.compareTo(
          left.lastLaunchedAt,
        ),
        _LibrarySort.playtime => right.playtimeSeconds.compareTo(
          left.playtimeSeconds,
        ),
      };
      return result != 0
          ? result
          : left.name.toLowerCase().compareTo(right.name.toLowerCase());
    });
    return games;
  }

  VoidCallback? _actionFor(LocalLibraryGame game) {
    // A stale projection has no live module behind it: it must not reopen the
    // local edit/status/play surface or a workspace that the overview cannot
    // resolve.
    if (game.stale) return null;
    if (game.hasLocalActions) return () => widget.onOpen(game);
    final openWorkspace = widget.onOpenWorkspace;
    return openWorkspace == null ? null : () => openWorkspace(game);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final add = _commandFor(widget.controller.catalog, ['library', 'add']);
    final import = _commandFor(widget.controller.catalog, [
      'library',
      'import',
    ]);
    final install = _commandFor(widget.controller.catalog, [
      'library',
      'install',
      'run',
    ]);
    final visible = _visible;
    final shown = visible.take(_shown).toList();
    final remaining = visible.length - shown.length;
    final localCount = widget.games.where((game) => game.isLocal).length;
    final moduleCount = widget.games.length - localCount;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        SectionHeader(
          title: 'Catalog',
          caption: [
            '${widget.games.length} entr${widget.games.length == 1 ? 'y' : 'ies'}',
            if (moduleCount > 0) '$localCount local · $moduleCount module',
            'one grid for every installed contribution',
          ].join(' · '),
          trailing: Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [
              if (add != null)
                TextButton(
                  onPressed: () => widget.onCommand(add),
                  child: const Text('Add game'),
                ),
              if (import != null)
                TextButton(
                  onPressed: () => widget.onCommand(import),
                  child: const Text('Import'),
                ),
              if (install != null)
                TextButton(
                  onPressed: () => widget.onCommand(install),
                  child: const Text('Install recipe'),
                ),
            ],
          ),
        ),
        const SizedBox(height: 12),
        if (widget.games.isEmpty)
          EmptyState(
            title: 'The library is empty',
            body:
                'Add a launch recipe or import installed games from Lutris, '
                'Steam, Heroic, GOG, Bottles or RetroArch. Module games appear '
                'here as their modules publish them.',
            icon: LauncherGlyphs.library,
            action: add == null
                ? null
                : FilledButton(
                    onPressed: () => widget.onCommand(add),
                    child: const Text('Add local game'),
                  ),
          )
        else ...[
          Wrap(
            spacing: 10,
            runSpacing: 10,
            crossAxisAlignment: WrapCrossAlignment.center,
            children: [
              SizedBox(
                width: 280,
                child: SearchField(
                  controller: _search,
                  hintText: 'Search library',
                  onChanged: (_) => setState(_resetPage),
                ),
              ),
              SegmentedControl<_LibraryFilter>(
                size: TonalButtonSize.compact,
                segments: [
                  for (final (value, label) in const [
                    (_LibraryFilter.all, 'All'),
                    (_LibraryFilter.ready, 'Ready'),
                    (_LibraryFilter.favorites, 'Favorites'),
                    (_LibraryFilter.hidden, 'Hidden'),
                  ])
                    (value, label),
                ],
                value: _filter,
                onChanged: (value) => setState(() {
                  _filter = value;
                  _resetPage();
                }),
              ),
              SegmentedControl<_LibrarySort>(
                size: TonalButtonSize.compact,
                segments: const [
                  (_LibrarySort.name, 'A–Z'),
                  (_LibrarySort.recent, 'Recent'),
                  (_LibrarySort.playtime, 'Playtime'),
                ],
                value: _sort,
                onChanged: (value) => setState(() {
                  _sort = value;
                  _resetPage();
                }),
              ),
              SegmentedControl<bool>(
                size: TonalButtonSize.compact,
                segments: const [(true, 'Grid'), (false, 'List')],
                value: _grid,
                onChanged: (value) => setState(() => _grid = value),
              ),
            ],
          ),
          const SizedBox(height: 14),
          if (visible.isEmpty)
            EmptyState(
              title: 'No games match',
              body: 'Clear the search or choose another filter.',
              icon: LauncherGlyphs.library,
              action: TextButton(
                onPressed: () {
                  _search.clear();
                  setState(() {
                    _filter = _LibraryFilter.all;
                    _resetPage();
                  });
                },
                child: const Text('Clear filters'),
              ),
            )
          else if (_grid)
            LayoutBuilder(
              builder: (context, constraints) {
                final columns = constraints.maxWidth >= 1100
                    ? 4
                    : constraints.maxWidth >= 760
                    ? 3
                    : constraints.maxWidth >= 480
                    ? 2
                    : 1;
                const spacing = 12.0;
                final width =
                    (constraints.maxWidth - spacing * (columns - 1)) / columns;
                return Wrap(
                  spacing: spacing,
                  runSpacing: spacing,
                  children: [
                    for (final game in shown)
                      SizedBox(
                        width: width,
                        child: _LocalGameCard(
                          game: game,
                          onOpen: _actionFor(game),
                        ),
                      ),
                  ],
                );
              },
            )
          else
            Column(
              children: [
                for (final game in shown) ...[
                  _LocalGameRow(game: game, onOpen: _actionFor(game)),
                  const SizedBox(height: 8),
                ],
              ],
            ),
          if (remaining > 0) ...[
            const SizedBox(height: 4),
            Center(
              child: TextButton(
                onPressed: () => setState(() => _shown += _pageSize),
                child: Text('Show $remaining more'),
              ),
            ),
          ],
          const SizedBox(height: 8),
          Text(
            '${shown.length} of ${visible.length} matching · '
            '${widget.games.length} total',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
        ],
      ],
    );
  }
}

class _LocalGameCard extends StatelessWidget {
  const _LocalGameCard({required this.game, required this.onOpen});

  final LocalLibraryGame game;
  final VoidCallback? onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return _EntryTap(
      onTap: onOpen,
      child: Card(
        fill: scheme.surfaceContainer,
        radius: 20,
        padding: EdgeInsets.zero,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(20),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              SizedBox(
                height: 150,
                child: LocalArtwork(
                  gameId: game.id.isEmpty ? game.platformId : game.id,
                  path: game.artworkPath,
                  size: 150,
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(13, 11, 13, 13),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Expanded(
                          child: Text(
                            game.name,
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                            style: AppTextStyle.subheadline.of(
                              context,
                              emphasized: true,
                            ),
                          ),
                        ),
                        if (game.favorite)
                          GlyphIcon(
                            LauncherGlyphs.checkCircle,
                            size: 14,
                            color: scheme.tertiary,
                          ),
                      ],
                    ),
                    const SizedBox(height: 3),
                    Text(
                      _subtitle(game),
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                    const SizedBox(height: 9),
                    Row(
                      crossAxisAlignment: CrossAxisAlignment.end,
                      children: [
                        Expanded(child: _EntryBadges(game: game)),
                        const SizedBox(width: 6),
                        Text(
                          formatLocalPlaytime(game.playtimeSeconds),
                          style: AppTextStyle.caption2
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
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

  static String _subtitle(LocalLibraryGame game) {
    final parts = [
      if (game.year != null) '${game.year}',
      if (game.developer.isNotEmpty) game.developer,
      if (game.runnerKind.isNotEmpty) game.runnerKind,
    ];
    return parts.isEmpty ? game.runner : parts.join(' · ');
  }
}

class _LocalGameRow extends StatelessWidget {
  const _LocalGameRow({required this.game, required this.onOpen});

  final LocalLibraryGame game;
  final VoidCallback? onOpen;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return _EntryTap(
      onTap: onOpen,
      child: Card(
        fill: scheme.surfaceContainer,
        radius: 18,
        padding: const EdgeInsets.fromLTRB(12, 10, 10, 10),
        child: Row(
          children: [
            SizedBox(
              width: 58,
              height: 58,
              child: ClipRRect(
                borderRadius: BorderRadius.circular(14),
                child: LocalArtwork(
                  gameId: game.id.isEmpty ? game.platformId : game.id,
                  path: game.artworkPath,
                  size: 58,
                ),
              ),
            ),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    game.name,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.subheadline.of(
                      context,
                      emphasized: true,
                    ),
                  ),
                  const SizedBox(height: 2),
                  Text(
                    '${_LocalGameCard._subtitle(game)} · ${game.summary}',
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
              ),
            ),
            const SizedBox(width: 8),
            Text(
              formatLocalPlaytime(game.playtimeSeconds),
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const SizedBox(width: 10),
            Flexible(child: _EntryBadges(game: game)),
            if (onOpen != null) ...[
              const SizedBox(width: 5),
              GlyphIcon(
                Glyphs.chevronForward,
                size: 16,
                color: scheme.onSurfaceVariant,
              ),
            ],
          ],
        ),
      ),
    );
  }
}

/// A tappable surface that stays non-interactive for entries without an
/// action, so a module row never pretends to open a local detail page.
class _EntryTap extends StatelessWidget {
  const _EntryTap({required this.onTap, required this.child});

  final VoidCallback? onTap;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    return MouseRegion(
      cursor: onTap == null
          ? SystemMouseCursors.basic
          : SystemMouseCursors.click,
      child: GestureDetector(onTap: onTap, child: child),
    );
  }
}

/// The source, kind and state chips every catalog row shows. Local rows keep
/// the recipe readiness chip; module rows show the install state they publish.
class _EntryBadges extends StatelessWidget {
  const _EntryBadges({required this.game});

  final LocalLibraryGame game;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Wrap(
      spacing: 5,
      runSpacing: 5,
      children: [
        StatusPill(
          label: game.sourceLabel,
          color: game.isLocal ? scheme.primary : scheme.tertiary,
        ),
        if (game.kindLabel.isNotEmpty && game.kindLabel != game.sourceLabel)
          StatusPill(label: game.kindLabel, color: scheme.onSurfaceVariant),
        StatusPill(
          label: game.stateLabel,
          color: game.stale
              ? scheme.error
              : game.ready
              ? scheme.primary
              : scheme.tertiary,
        ),
      ],
    );
  }
}

class LocalArtwork extends StatelessWidget {
  const LocalArtwork({
    super.key,
    required this.gameId,
    required this.path,
    required this.size,
  });

  final String gameId;
  final String path;
  final double size;

  @override
  Widget build(BuildContext context) {
    final fallback = ColoredBox(
      color: context.colorScheme.surfaceContainerHigh,
      child: Center(
        child: GameMark(gameId: gameId, size: size * 0.58),
      ),
    );
    if (path.isEmpty) return fallback;
    return Image.file(
      File(path),
      fit: BoxFit.cover,
      width: double.infinity,
      height: double.infinity,
      errorBuilder: (_, _, _) => fallback,
    );
  }
}

class LocalGameDetail extends StatefulWidget {
  const LocalGameDetail({
    super.key,
    required this.controller,
    required this.item,
    required this.onBack,
    this.onOpenWorkspace,
  });

  final LauncherController controller;
  final LocalLibraryGame item;
  final VoidCallback onBack;
  final ValueChanged<String>? onOpenWorkspace;

  @override
  State<LocalGameDetail> createState() => _LocalGameDetailState();
}

class _LocalGameDetailState extends State<LocalGameDetail> {
  LocalLibraryDetail? _detail;
  String? _error;
  var _busy = false;

  LauncherController get controller => widget.controller;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  Future<void> _load() async {
    final result = await controller.runCommand([
      'library',
      'status',
      widget.item.id,
    ]);
    final payload = commandPayload(result);
    if (!mounted) return;
    setState(() {
      if (result.succeeded && payload != null) {
        _detail = LocalLibraryDetail.fromJson(payload);
        _error = null;
      } else {
        _error = result.error.isEmpty
            ? 'The local game could not be read.'
            : result.error;
      }
    });
  }

  Future<void> _openForm(List<String> path) async {
    final command = _commandFor(controller.catalog, path);
    if (command == null) return;
    await showCommandForm(
      context,
      controller,
      command,
      initialValues: {'id': widget.item.id},
    );
    if (!mounted) return;
    await _load();
    await controller.loadLocalLibrary(force: true);
  }

  Future<void> _play() async {
    final argv = [
      'library',
      'play',
      widget.item.id,
      '--allow-launch',
      '--background',
    ];
    setState(() {
      _busy = true;
      _error = null;
    });
    final command = controller.commandForArgv(argv);
    if (command?.isLongRunning == true) {
      await controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
    } else {
      final result = await controller.runCommand(argv);
      if (!result.succeeded && mounted) {
        setState(() => _error = result.error);
      }
    }
    if (!mounted) return;
    setState(() => _busy = false);
    await _load();
    await controller.loadLocalLibrary(force: true);
  }

  Future<void> _toggleFavorite() async {
    final detail = _detail;
    if (detail == null) return;
    setState(() => _busy = true);
    final result = await controller.runCommand([
      'library',
      'set',
      detail.id,
      detail.favorite ? '--no-favorite' : '--favorite',
    ]);
    if (!mounted) return;
    setState(() => _busy = false);
    if (!result.succeeded) {
      setState(() => _error = result.error);
      return;
    }
    await _load();
    await controller.loadLocalLibrary(force: true);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final detail = _detail;
    final item = widget.item;
    final title = detail?.name ?? item.name;
    final subtitle = [
      if (detail?.year != null) '${detail!.year}',
      if ((detail?.developer ?? item.developer).isNotEmpty)
        detail?.developer ?? item.developer,
      if ((detail?.platform ?? item.platform).isNotEmpty)
        detail?.platform ?? item.platform,
    ].join(' · ');
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(24, 18, 24, 30),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Align(
            alignment: Alignment.centerLeft,
            child: TextButton.icon(
              onPressed: widget.onBack,
              icon: GlyphIcon(Glyphs.chevronBack, size: 15),
              label: const Text('Library'),
            ),
          ),
          const SizedBox(height: 4),
          PageIntro(
            eyebrow: 'ROOK // LOCAL GAME',
            title: title,
            subtitle: subtitle.isEmpty ? item.summary : subtitle,
            trailing: StatusPill(
              label: (detail?.ready ?? item.ready) ? 'READY' : 'SETUP',
              color: (detail?.ready ?? item.ready)
                  ? scheme.primary
                  : scheme.tertiary,
              icon: LauncherGlyphs.gamepad,
            ),
          ),
          if (_error != null) ...[
            const SizedBox(height: 14),
            ErrorBanner(
              message: _error!,
              onDismiss: () => setState(() => _error = null),
            ),
          ],
          if (controller.error != null) ...[
            const SizedBox(height: 14),
            ErrorBanner(
              message: controller.error!,
              onDismiss: controller.dismissError,
            ),
          ],
          const SizedBox(height: 18),
          SizedBox(
            height: 210,
            child: ClipRRect(
              borderRadius: BorderRadius.circular(22),
              child: LocalArtwork(
                gameId: item.id,
                path: detail?.primaryArtwork ?? item.artworkPath,
                size: 210,
              ),
            ),
          ),
          const SizedBox(height: 14),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              FilledButton.icon(
                onPressed: _busy ? null : _play,
                icon: const GlyphIcon(LauncherGlyphs.play, size: 15),
                label: const Text('Play'),
              ),
              OutlinedButton(
                onPressed: _busy ? null : () => _openForm(['library', 'set']),
                child: const Text('Edit recipe'),
              ),
              OutlinedButton(
                onPressed: _busy
                    ? null
                    : () => _openForm(['library', 'install', 'run']),
                child: const Text('Install recipe'),
              ),
              if (widget.onOpenWorkspace != null)
                OutlinedButton(
                  onPressed: () => widget.onOpenWorkspace!(item.platformId),
                  child: const Text('Command workspace'),
                ),
              TextButton(
                onPressed: _busy ? null : _toggleFavorite,
                child: Text(
                  (detail?.favorite ?? item.favorite)
                      ? 'Remove favorite'
                      : 'Favorite',
                ),
              ),
            ],
          ),
          if (_busy) ...[const SizedBox(height: 10), LinearProgressIndicator()],
          const SizedBox(height: 22),
          SectionHeader(
            title: 'Playtime',
            caption: 'Recorded by the daemon when a supervised session ends.',
          ),
          const SizedBox(height: 10),
          Card(
            fill: scheme.surfaceContainer,
            radius: 20,
            padding: const EdgeInsets.all(16),
            child: Wrap(
              spacing: 28,
              runSpacing: 12,
              children: [
                _Fact(
                  label: 'Total',
                  value: formatLocalPlaytime(
                    detail?.playtimeSeconds ?? item.playtimeSeconds,
                  ),
                ),
                _Fact(
                  label: 'Last played',
                  value: formatLocalDate(
                    detail?.lastLaunchedAt ?? item.lastLaunchedAt,
                  ),
                ),
                _Fact(label: 'Launches', value: '${detail?.launchCount ?? 0}'),
              ],
            ),
          ),
          const SizedBox(height: 18),
          SectionHeader(
            title: 'Launch',
            caption: detail?.summary ?? item.summary,
          ),
          const SizedBox(height: 10),
          Card(
            fill: scheme.surfaceContainer,
            radius: 20,
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                _FactRow(label: 'Runner', value: detail?.runner ?? item.runner),
                _FactRow(
                  label: 'Kind',
                  value: detail?.runnerKind ?? item.runnerKind,
                ),
                if ((detail?.wineArch ?? '').isNotEmpty)
                  _FactRow(label: 'Wine arch', value: detail!.wineArch),
                _FactRow(label: 'Executable', value: detail?.executable ?? ''),
                _FactRow(label: 'Prefix', value: detail?.prefix ?? ''),
                _FactRow(
                  label: 'Working directory',
                  value: detail?.workingDirectory ?? '',
                ),
                _FactRow(label: 'Arguments', value: detail?.arguments ?? ''),
                _FactRow(label: 'Command', value: detail?.command ?? ''),
                if ((detail?.next ?? '').isNotEmpty)
                  _FactRow(label: 'Next', value: detail!.next),
              ],
            ),
          ),
          if ((detail?.description ?? '').isNotEmpty ||
              (detail?.notes ?? '').isNotEmpty) ...[
            const SizedBox(height: 18),
            SectionHeader(title: 'About', caption: detail?.description ?? ''),
            if ((detail?.notes ?? '').isNotEmpty) ...[
              const SizedBox(height: 8),
              Text(
                detail!.notes,
                style: AppTextStyle.footnote
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
              ),
            ],
          ],
          const SizedBox(height: 18),
          SectionHeader(
            title: 'Profiles',
            caption: detail == null
                ? 'Reading launch profiles...'
                : '${detail.profiles.length} launch recipe'
                      '${detail.profiles.length == 1 ? '' : 's'}',
          ),
          const SizedBox(height: 10),
          for (final profile
              in detail?.profiles ?? const <LocalLibraryProfile>[]) ...[
            _ProfileCard(profile: profile),
            const SizedBox(height: 8),
          ],
        ],
      ),
    );
  }
}

class _ProfileCard extends StatelessWidget {
  const _ProfileCard({required this.profile});

  final LocalLibraryProfile profile;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 18,
      padding: const EdgeInsets.all(14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  profile.name.isEmpty ? profile.id : profile.name,
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
              ),
              if (profile.isDefault)
                StatusPill(label: 'DEFAULT', color: scheme.primary),
              const SizedBox(width: 6),
              StatusPill(
                label: profile.ready ? 'READY' : 'SETUP',
                color: profile.ready ? scheme.primary : scheme.tertiary,
              ),
            ],
          ),
          const SizedBox(height: 6),
          Text(
            profile.summary,
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          const SizedBox(height: 7),
          _FactRow(label: 'Runner', value: profile.runner),
          if (profile.wineArch.isNotEmpty)
            _FactRow(label: 'Wine arch', value: profile.wineArch),
          if (profile.prefix.isNotEmpty)
            _FactRow(label: 'Prefix', value: profile.prefix),
          if (profile.command.isNotEmpty)
            _FactRow(label: 'Command', value: profile.command),
        ],
      ),
    );
  }
}

class _Fact extends StatelessWidget {
  const _Fact({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: AppTextStyle.caption2
              .of(context)
              .copyWith(color: context.colorScheme.onSurfaceVariant),
        ),
        const SizedBox(height: 2),
        Text(
          value,
          style: AppTextStyle.subheadline.of(context, emphasized: true),
        ),
      ],
    );
  }
}

class _FactRow extends StatelessWidget {
  const _FactRow({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    if (value.trim().isEmpty) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 3),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(
            width: 140,
            child: Text(
              label,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: context.colorScheme.onSurfaceVariant),
            ),
          ),
          Expanded(
            child: SelectableText(
              value,
              style: AppTextStyle.caption1.of(context),
            ),
          ),
        ],
      ),
    );
  }
}
