import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/accounts_page.dart';
import 'package:rook_desktop/src/ui/activity_page.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/home_page.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/library_page.dart';
import 'package:rook_desktop/src/ui/game_workspace_page.dart';
import 'package:rook_desktop/src/ui/modules_page.dart';
import 'package:rook_desktop/src/ui/party_page.dart';
import 'package:rook_desktop/src/ui/prompt_banner.dart';
import 'package:rook_desktop/src/ui/registry_page.dart';
import 'package:rook_desktop/src/ui/settings_page.dart';
import 'package:rook_desktop/src/ui/sharing_page.dart';
import 'package:rook_desktop/src/ui/stats_page.dart';
import 'package:rook_desktop/src/ui/tools_page.dart';

enum LauncherSection {
  home,
  library,
  discover,
  sharing,
  party,
  accounts,
  stats,
  activity,
  modules,
  tools,
  settings,
}

class LauncherShell extends StatefulWidget {
  const LauncherShell({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<LauncherShell> createState() => _LauncherShellState();
}

class _LauncherShellState extends State<LauncherShell> {
  LauncherSection _section = LauncherSection.home;
  Game? _game;
  var _sidebarExpanded = true;

  LauncherController get controller => widget.controller;

  void _select(LauncherSection section) {
    if (_section == section && _game == null) return;
    setState(() {
      _section = section;
      _game = null;
    });
  }

  void _openGame(Game game) => setState(() => _game = game);

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: controller,
      builder: (context, _) {
        final scheme = context.colorScheme;
        return Surface(
          color: scheme.surface,
          child: LayoutBuilder(
            builder: (context, constraints) {
              final wide = constraints.maxWidth >= 900;
              final openGame = _game == null
                  ? null
                  : gameById(controller.overview, _game!.id) ?? _game;
              final page = openGame != null
                  ? GameWorkspacePage(
                      controller: controller,
                      game: openGame,
                      onBack: () => setState(() => _game = null),
                    )
                  : switch (_section) {
                      LauncherSection.home => HomePage(
                        controller: controller,
                        onOpenLibrary: () => _select(LauncherSection.library),
                        onOpenAccounts: () => _select(LauncherSection.accounts),
                        onOpenDiscover: () => _select(LauncherSection.discover),
                        onOpenGame: _openGame,
                      ),
                      LauncherSection.library => LibraryPage(
                        controller: controller,
                        onOpenGame: _openGame,
                        onOpenDiscover: () => _select(LauncherSection.discover),
                      ),
                      LauncherSection.discover => RegistryPage(
                        controller: controller,
                      ),
                      LauncherSection.sharing => SharingPage(
                        controller: controller,
                      ),
                      LauncherSection.party => PartyPage(
                        controller: controller,
                      ),
                      LauncherSection.accounts => AccountsPage(
                        controller: controller,
                      ),
                      LauncherSection.stats => StatsPage(
                        controller: controller,
                      ),
                      LauncherSection.activity => ActivityPage(
                        controller: controller,
                      ),
                      LauncherSection.modules => ModulesPage(
                        controller: controller,
                      ),
                      LauncherSection.tools => ToolsPage(
                        controller: controller,
                      ),
                      LauncherSection.settings => SettingsPage(
                        controller: controller,
                      ),
                    };
              return Row(
                children: [
                  if (wide)
                    NavigationSidebar(
                      destinations: const [
                        SidebarDestination(
                          id: 'home',
                          glyph: LauncherGlyphs.home,
                          label: 'Home',
                        ),
                        SidebarDestination(
                          id: 'library',
                          glyph: LauncherGlyphs.library,
                          label: 'Library',
                        ),
                        SidebarDestination(
                          id: 'discover',
                          glyph: LauncherGlyphs.download,
                          label: 'Discover',
                        ),
                        SidebarDestination(
                          id: 'sharing',
                          glyph: LauncherGlyphs.library,
                          label: 'Sharing',
                        ),
                        SidebarDestination(
                          id: 'party',
                          glyph: LauncherGlyphs.gamepad,
                          label: 'Play together',
                        ),
                        SidebarDestination(
                          id: 'accounts',
                          glyph: LauncherGlyphs.person,
                          label: 'Accounts',
                        ),
                        SidebarDestination(
                          id: 'stats',
                          glyph: LauncherGlyphs.activity,
                          label: 'Stats',
                          group: 2,
                        ),
                        SidebarDestination(
                          id: 'activity',
                          glyph: LauncherGlyphs.activity,
                          label: 'Activity',
                          group: 2,
                        ),
                        SidebarDestination(
                          id: 'modules',
                          glyph: LauncherGlyphs.sparkle,
                          label: 'Modules',
                          group: 2,
                        ),
                        SidebarDestination(
                          id: 'tools',
                          glyph: LauncherGlyphs.folder,
                          label: 'Tools',
                          group: 2,
                        ),
                        SidebarDestination(
                          id: 'settings',
                          glyph: LauncherGlyphs.settings,
                          label: 'Settings',
                          group: 3,
                        ),
                      ],
                      selectedIndex: _section.index,
                      expanded: _sidebarExpanded,
                      onSelected: (index) =>
                          _select(LauncherSection.values[index]),
                      onToggle: () =>
                          setState(() => _sidebarExpanded = !_sidebarExpanded),
                      actions: [
                        SidebarAction(
                          glyph: LauncherGlyphs.refresh,
                          tooltip: 'Refresh overview',
                          onPressed: controller.refresh,
                        ),
                      ],
                      windowControls: const Size(0, 44),
                    ),
                  Expanded(
                    child: Column(
                      children: [
                        _TopBar(
                          controller: controller,
                          section: _section,
                          game: openGame,
                          compact: !wide,
                        ),
                        if (controller.pendingPrompt case final prompt?)
                          PromptBanner(
                            key: ValueKey(prompt.promptId),
                            controller: controller,
                            prompt: prompt,
                          ),
                        Expanded(
                          child: AnimatedSwitcher(
                            duration: const Duration(milliseconds: 220),
                            switchInCurve: Curves.easeOutCubic,
                            switchOutCurve: Curves.easeInCubic,
                            child: KeyedSubtree(
                              key: ValueKey(_section),
                              child: page,
                            ),
                          ),
                        ),
                        if (controller.hasOperation &&
                            _section != LauncherSection.activity)
                          Padding(
                            padding: EdgeInsets.fromLTRB(
                              wide ? 34 : 20,
                              0,
                              wide ? 34 : 20,
                              wide ? 14 : 10,
                            ),
                            child: OperationDock(
                              controller: controller,
                              onOpen: () => _select(LauncherSection.activity),
                            ),
                          ),
                        if (!wide)
                          NavigationDock(
                            destinations: const [
                              NavigationDockDestination(
                                id: 'home',
                                glyph: LauncherGlyphs.home,
                                label: 'Home',
                              ),
                              NavigationDockDestination(
                                id: 'library',
                                glyph: LauncherGlyphs.library,
                                label: 'Library',
                              ),
                              NavigationDockDestination(
                                id: 'discover',
                                glyph: LauncherGlyphs.download,
                                label: 'Discover',
                              ),
                              NavigationDockDestination(
                                id: 'sharing',
                                glyph: LauncherGlyphs.library,
                                label: 'Sharing',
                              ),
                              NavigationDockDestination(
                                id: 'party',
                                glyph: LauncherGlyphs.gamepad,
                                label: 'Together',
                              ),
                              NavigationDockDestination(
                                id: 'accounts',
                                glyph: LauncherGlyphs.person,
                                label: 'Accounts',
                              ),
                              NavigationDockDestination(
                                id: 'stats',
                                glyph: LauncherGlyphs.activity,
                                label: 'Stats',
                              ),
                              NavigationDockDestination(
                                id: 'activity',
                                glyph: LauncherGlyphs.activity,
                                label: 'Activity',
                              ),
                              NavigationDockDestination(
                                id: 'modules',
                                glyph: LauncherGlyphs.sparkle,
                                label: 'Modules',
                              ),
                              NavigationDockDestination(
                                id: 'tools',
                                glyph: LauncherGlyphs.folder,
                                label: 'Tools',
                              ),
                              NavigationDockDestination(
                                id: 'settings',
                                glyph: LauncherGlyphs.settings,
                                label: 'Settings',
                              ),
                            ],
                            selectedIndex: _section.index,
                            onSelected: (index) =>
                                _select(LauncherSection.values[index]),
                            labelBehavior: NavigationDestinationLabelBehavior
                                .onlyShowSelected,
                          ),
                      ],
                    ),
                  ),
                ],
              );
            },
          ),
        );
      },
    );
  }
}

class _TopBar extends StatelessWidget {
  const _TopBar({
    required this.controller,
    required this.section,
    required this.game,
    required this.compact,
  });

  final LauncherController controller;
  final LauncherSection section;
  final Game? game;
  final bool compact;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final account = selectedAccount(controller.overview);
    final sectionLabel =
        game?.name ??
        switch (section) {
          LauncherSection.home => 'Home',
          LauncherSection.library => 'Library',
          LauncherSection.discover => 'Discover',
          LauncherSection.sharing => 'Sharing',
          LauncherSection.party => 'Play together',
          LauncherSection.accounts => 'Accounts',
          LauncherSection.stats => 'Stats',
          LauncherSection.activity => 'Activity',
          LauncherSection.modules => 'Modules',
          LauncherSection.tools => 'Tools',
          LauncherSection.settings => 'Settings',
        };
    return Container(
      padding: EdgeInsets.fromLTRB(
        compact ? 18 : 28,
        14,
        compact ? 16 : 26,
        14,
      ),
      decoration: BoxDecoration(
        color: scheme.surface,
        border: Border(
          bottom: BorderSide(
            color: scheme.outlineVariant.withValues(alpha: 0.45),
          ),
        ),
      ),
      child: Row(
        children: [
          _BrandMark(),
          const SizedBox(width: 11),
          Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            mainAxisSize: MainAxisSize.min,
            children: [
              Text(
                'Rook',
                style: AppTextStyle.title3.of(context, emphasized: true),
              ),
              if (!compact)
                MonoLabel(
                  'DESKTOP // PROTOCOL V$launcherProtocolVersion',
                  size: 9.5,
                ),
            ],
          ),
          const SizedBox(width: 18),
          if (!compact)
            Container(
              width: 1,
              height: 26,
              color: scheme.outlineVariant.withValues(alpha: 0.5),
            ),
          if (!compact) ...[
            const SizedBox(width: 16),
            Text(
              sectionLabel,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
          const Spacer(),
          if (!compact) ...[
            StatusPill(
              label: controller.backendLabel,
              color: controller.backendIsFake
                  ? scheme.tertiary
                  : scheme.primary,
              icon: LauncherGlyphs.info,
            ),
            const SizedBox(width: 12),
          ] else ...[
            StatusPill(
              label: controller.backendIsFake ? 'FAKE' : 'GRPC',
              color: controller.backendIsFake
                  ? scheme.tertiary
                  : scheme.primary,
              icon: LauncherGlyphs.info,
            ),
            const SizedBox(width: 8),
          ],
          IconButton(
            onPressed: controller.operationRunning ? null : controller.refresh,
            icon: GlyphIcon(LauncherGlyphs.refresh, size: 18),
            tooltip: 'Refresh overview',
          ),
          const SizedBox(width: 6),
          AccountAvatar(name: account?.username ?? '?', size: 34),
          if (!compact) ...[
            const SizedBox(width: 9),
            Text(
              account?.username ?? 'Offline',
              style: AppTextStyle.footnote.of(context, emphasized: true),
            ),
          ],
        ],
      ),
    );
  }
}

class _BrandMark extends StatelessWidget {
  @override
  Widget build(BuildContext context) {
    return Image.asset(
      'assets/brand/rook-mark.png',
      width: 34,
      height: 34,
      filterQuality: FilterQuality.high,
    );
  }
}
