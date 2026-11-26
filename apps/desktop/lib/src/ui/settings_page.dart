import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/instance_tools.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

class SettingsPage extends StatelessWidget {
  const SettingsPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final account = selectedAccount(controller.overview);
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // SETTINGS',
                title: 'Settings',
                subtitle: 'The small surface around the parts the daemon owns.',
                trailing: wide
                    ? StatusPill(
                        label: 'LOCAL ONLY',
                        color: scheme.secondary,
                        icon: LauncherGlyphs.info,
                      )
                    : null,
              ),
              const SizedBox(height: 24),
              _SettingsCard(
                title: 'Profile',
                children: [
                  _SettingRow(
                    icon: LauncherGlyphs.person,
                    title: account?.username ?? 'No account',
                    subtitle:
                        '${account?.provider ?? 'offline'} account · no password is stored by this surface',
                    trailing: StatusPill(
                      label: account?.offline == true ? 'OFFLINE' : 'ONLINE',
                      color: scheme.secondary,
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 14),
              _SettingsCard(
                title: 'Connection',
                children: [
                  _SettingRow(
                    icon: LauncherGlyphs.activity,
                    title: 'Protocol v$launcherProtocolVersion',
                    subtitle:
                        'Schema ${controller.overview?.schemaVersion ?? 1} · '
                        'handshake checked before the first overview',
                    trailing: StatusPill(
                      label: 'MATCHED',
                      color: scheme.primary,
                    ),
                  ),
                  _SettingRow(
                    icon: LauncherGlyphs.gamepad,
                    title: controller.backendIsFake
                        ? 'Fake in-process backend'
                        : 'Real launcher daemon',
                    subtitle: controller.backendIsFake
                        ? 'No socket, network, disk or game process is touched. '
                              'Start relaunchd to drive real state.'
                        : 'relaunchd ${controller.daemonVersion ?? ''} · '
                              'every install, launch and command call drives the real rl core.',
                    trailing: StatusPill(
                      label: controller.backendIsFake ? 'FAKE' : 'REAL',
                      color: controller.backendIsFake
                          ? scheme.tertiary
                          : scheme.primary,
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 14),
              _SettingsCard(
                title: 'Data',
                children: [
                  _SettingRow(
                    icon: LauncherGlyphs.refresh,
                    title: 'Refresh overview',
                    subtitle:
                        'Ask the backend for a new snapshot. '
                        'The current operation is not interrupted.',
                    trailing: FilledButton(
                      onPressed: controller.operationRunning
                          ? null
                          : controller.refresh,
                      child: const Text('Refresh'),
                    ),
                  ),
                  _SettingRow(
                    icon: LauncherGlyphs.folder,
                    title: 'Content store',
                    subtitle:
                        'Keep every blob a launch, repair or restore can still reach; '
                        'delete the rest after a dry-run review.',
                    trailing: OutlinedButton(
                      onPressed: controller.operationRunning
                          ? null
                          : () => showStoreCollect(context, controller),
                      child: const Text('Collect'),
                    ),
                  ),
                  _SettingRow(
                    icon: LauncherGlyphs.info,
                    title: 'About this build',
                    subtitle:
                        'Flutter desktop shell · protocol-first · '
                        'Linux, macOS and Windows targets',
                    trailing: const MonoLabel('0.1.0'),
                  ),
                ],
              ),
              const SizedBox(height: 18),
              Text(
                'The daemon will own accounts, installs, consent and process '
                'launch. This window never reads secrets and never starts a '
                'game without an explicit confirmation.',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant, height: 1.5),
              ),
            ],
          ),
        );
      },
    );
  }
}

class _SettingsCard extends StatelessWidget {
  const _SettingsCard({required this.title, required this.children});

  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.fromLTRB(18, 16, 18, 8),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          MonoLabel(title.toUpperCase(), color: scheme.onSurfaceVariant),
          const SizedBox(height: 6),
          for (final (index, child) in children.indexed) ...[
            if (index > 0)
              Container(
                height: 1,
                color: scheme.outlineVariant.withValues(alpha: 0.55),
              ),
            child,
          ],
        ],
      ),
    );
  }
}

class _SettingRow extends StatelessWidget {
  const _SettingRow({
    required this.icon,
    required this.title,
    required this.subtitle,
    required this.trailing,
  });

  final Glyph icon;
  final String title;
  final String subtitle;
  final Widget trailing;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 13),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.center,
        children: [
          Container(
            width: 36,
            height: 36,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.surfaceContainerLow,
              shape: AppShape.md,
            ),
            child: GlyphIcon(icon, size: 18, color: scheme.primary),
          ),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  title,
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
                const SizedBox(height: 2),
                Text(
                  subtitle,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant, height: 1.35),
                ),
              ],
            ),
          ),
          const SizedBox(width: 12),
          trailing,
        ],
      ),
    );
  }
}
