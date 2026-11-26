import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/accounts_page.dart';
import 'package:relauncher_desktop/src/ui/activity_page.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/home_page.dart';
import 'package:relauncher_desktop/src/ui/instance_tools.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';
import 'package:relauncher_desktop/src/ui/library_page.dart';
import 'package:relauncher_desktop/src/ui/overlays.dart';
import 'package:relauncher_desktop/src/ui/settings_page.dart';
import 'package:relauncher_desktop/src/ui/sunrise_page.dart';
import 'package:relauncher_desktop/src/ui/tools_page.dart';

enum LauncherSection {
  home,
  library,
  accounts,
  sunrise,
  activity,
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
  var _sidebarExpanded = true;

  LauncherController get controller => widget.controller;

  void _select(LauncherSection section) {
    if (_section == section) return;
    setState(() => _section = section);
  }

  Future<void> _install(Instance instance) async {
    if (controller.operationRunning) return;
    final plan = await controller.planInstall(instance);
    if (!mounted || plan == null) return;
    final approved = await showInstallReview(context, plan);
    if (!mounted || approved != true) return;
    await controller.install(
      plan,
      allowSources: plan.sources.map((source) => source.prefix).toSet(),
    );
  }

  Future<void> _play(Instance instance) async {
    if (controller.operationRunning) return;
    final approved = await showLaunchReview(context, instance);
    if (!mounted || approved != true) return;
    await controller.launch(instance);
  }

  Future<void> _manage(Instance instance) async {
    if (controller.operationRunning) return;
    final action = await showInstanceManage(context, instance);
    if (!mounted || action == null) return;
    switch (action) {
      case InstanceAction.select:
        await controller.selectInstance(instance);
      case InstanceAction.configure:
        await showInstanceConfigure(context, controller, instance);
      case InstanceAction.rename:
        await showInstanceRename(context, controller, instance);
      case InstanceAction.mods:
        await showMods(context, controller, instance);
      case InstanceAction.packs:
        await showInstancePacks(context, controller, instance);
      case InstanceAction.snapshots:
        await showInstanceSnapshots(context, controller, instance);
      case InstanceAction.java:
        await showInstanceJava(context, controller, instance);
      case InstanceAction.repair:
        await showInstanceRepair(context, controller, instance);
      case InstanceAction.delete:
        await controller.deleteInstance(instance);
    }
  }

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
              final page = switch (_section) {
                LauncherSection.home => HomePage(
                  controller: controller,
                  onInstall: _install,
                  onPlay: _play,
                  onManage: _manage,
                  onOpenLibrary: () => _select(LauncherSection.library),
                ),
                LauncherSection.library => LibraryPage(
                  controller: controller,
                  onInstall: _install,
                  onPlay: _play,
                  onManage: _manage,
                ),
                LauncherSection.accounts => AccountsPage(
                  controller: controller,
                ),
                LauncherSection.sunrise => SunrisePage(controller: controller),
                LauncherSection.activity => ActivityPage(
                  controller: controller,
                ),
                LauncherSection.tools => ToolsPage(controller: controller),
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
                          id: 'accounts',
                          glyph: LauncherGlyphs.person,
                          label: 'Accounts',
                        ),
                        SidebarDestination(
                          id: 'sunrise',
                          glyph: LauncherGlyphs.sun,
                          label: 'Sunrise',
                          group: 1,
                        ),
                        SidebarDestination(
                          id: 'activity',
                          glyph: LauncherGlyphs.activity,
                          label: 'Activity',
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
                          compact: !wide,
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
                                id: 'accounts',
                                glyph: LauncherGlyphs.person,
                                label: 'Accounts',
                              ),
                              NavigationDockDestination(
                                id: 'sunrise',
                                glyph: LauncherGlyphs.sun,
                                label: 'Sunrise',
                              ),
                              NavigationDockDestination(
                                id: 'activity',
                                glyph: LauncherGlyphs.activity,
                                label: 'Activity',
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
    required this.compact,
  });

  final LauncherController controller;
  final LauncherSection section;
  final bool compact;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final account = selectedAccount(controller.overview);
    final sectionLabel = switch (section) {
      LauncherSection.home => 'Home',
      LauncherSection.library => 'Library',
      LauncherSection.accounts => 'Accounts',
      LauncherSection.sunrise => 'Sunrise',
      LauncherSection.activity => 'Activity',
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
                'ReLauncher',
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
    return Container(
      width: 34,
      height: 34,
      alignment: Alignment.center,
      decoration: BoxDecoration(
        borderRadius: BorderRadius.circular(11),
        gradient: const LinearGradient(
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
          colors: [Color(0xFFB9F8C8), Color(0xFF2F9A5C)],
        ),
        boxShadow: [
          BoxShadow(
            color: const Color(0xFF7CE7A0).withValues(alpha: 0.22),
            blurRadius: 18,
            spreadRadius: 1,
          ),
        ],
      ),
      child: const Text(
        'R',
        style: TextStyle(
          fontSize: 18,
          fontWeight: FontWeight.w800,
          color: Color(0xFF06140B),
          height: 1,
        ),
      ),
    );
  }
}
