import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

/// A side sheet on desktop and a bottom sheet on a narrow window. The person
/// sees the exact hosts and bytes before any effect is allowed to start.
Future<bool?> showInstallReview(BuildContext context, InstallPlan plan) {
  return showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _InstallReview(plan: plan),
  );
}

Future<bool?> showLaunchReview(BuildContext context, Instance instance) {
  return showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _LaunchReview(instance: instance),
  );
}

class _InstallReview extends StatelessWidget {
  const _InstallReview({required this.plan});

  final InstallPlan plan;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final instance = plan.instanceId;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Container(
                width: 44,
                height: 44,
                alignment: Alignment.center,
                decoration: ShapeDecoration(
                  color: scheme.primary.withValues(alpha: 0.12),
                  shape: AppShape.full,
                ),
                child: GlyphIcon(
                  LauncherGlyphs.download,
                  size: 21,
                  color: scheme.primary,
                ),
              ),
              const SizedBox(width: 13),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Review install',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      '$instance · ${formatBytes(plan.networkBytes.toInt())} across ${plan.sources.length} hosts',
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
          MonoLabel('WHAT WILL BE REACHED'),
          const SizedBox(height: 8),
          Card(
            fill: scheme.surfaceContainer,
            radius: 20,
            padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
            child: Column(
              children: [
                for (final (index, source) in plan.sources.indexed) ...[
                  if (index > 0)
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 8),
                      child: Container(
                        height: 1,
                        color: scheme.outlineVariant.withValues(alpha: 0.55),
                      ),
                    ),
                  Row(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Padding(
                        padding: const EdgeInsets.only(top: 3),
                        child: GlyphIcon(
                          LauncherGlyphs.folder,
                          size: 15,
                          color: scheme.primary,
                        ),
                      ),
                      const SizedBox(width: 9),
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(
                              source.prefix,
                              style: const TextStyle(
                                fontFamily: 'monospace',
                                fontSize: 11.5,
                                height: 1.4,
                              ),
                            ),
                            const SizedBox(height: 1),
                            Text(
                              source.purpose,
                              style: AppTextStyle.caption1
                                  .of(context)
                                  .copyWith(color: scheme.onSurfaceVariant),
                            ),
                          ],
                        ),
                      ),
                    ],
                  ),
                ],
              ],
            ),
          ),
          const SizedBox(height: 14),
          Card(
            fill: scheme.tertiaryContainer.withValues(alpha: 0.55),
            radius: 18,
            padding: const EdgeInsets.all(13),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                GlyphIcon(
                  LauncherGlyphs.info,
                  size: 17,
                  color: scheme.tertiary,
                ),
                const SizedBox(width: 9),
                Expanded(
                  child: Text(
                    'Approve only if these hosts and the '
                    '${formatBytes(plan.networkBytes.toInt())} plan are expected. '
                    'A stale plan is rejected, not silently replaced.',
                    style: AppTextStyle.footnote
                        .of(context)
                        .copyWith(color: scheme.onTertiaryContainer),
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(height: 22),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton.icon(
                  onPressed: () => Navigator.of(context).pop(true),
                  icon: GlyphIcon(LauncherGlyphs.checkCircle, size: 16),
                  label: const Text('Approve & install'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _LaunchReview extends StatelessWidget {
  const _LaunchReview({required this.instance});

  final Instance instance;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: instance.gameId, size: 48),
              const SizedBox(width: 14),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Launch ${instance.name}?',
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      instanceMeta(instance),
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 20),
          Text(
            'This starts a game process. The launcher will keep the operation '
            'visible here and in Activity until it exits.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
          ),
          const SizedBox(height: 22),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton.icon(
                  onPressed: () => Navigator.of(context).pop(true),
                  icon: GlyphIcon(LauncherGlyphs.play, size: 16),
                  label: const Text('Launch game'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

enum InstanceAction { select, delete }

/// A small management sheet: choosing an instance is a normal action, while
/// deletion needs a second tap after the consequence is visible.
Future<InstanceAction?> showInstanceManage(
  BuildContext context,
  Instance instance,
) {
  return showSheet<InstanceAction>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _InstanceManage(instance: instance),
  );
}

class _InstanceManage extends StatefulWidget {
  const _InstanceManage({required this.instance});

  final Instance instance;

  @override
  State<_InstanceManage> createState() => _InstanceManageState();
}

class _InstanceManageState extends State<_InstanceManage> {
  var _confirmDelete = false;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final instance = widget.instance;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GameMark(gameId: instance.gameId, size: 48),
              const SizedBox(width: 14),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      instance.name,
                      style: AppTextStyle.title2.of(context, emphasized: true),
                    ),
                    const SizedBox(height: 3),
                    Text(
                      '${instanceMeta(instance)} · ${instance.installed ? 'installed' : 'not installed'}',
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              if (instance.selected)
                StatusPill(label: 'DEFAULT', color: scheme.primary),
            ],
          ),
          const SizedBox(height: 20),
          Card(
            fill: scheme.surfaceContainer,
            radius: 18,
            padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
            child: Column(
              children: [
                _ManageFact(label: 'Instance', value: instance.id),
                _ManageFact(label: 'Game', value: instance.gameId),
                _ManageFact(label: 'Minecraft', value: instance.gameVersion),
                _ManageFact(label: 'Loader', value: instanceLoader(instance)),
                if (instance.accountId.isNotEmpty)
                  _ManageFact(label: 'Account', value: instance.accountId),
              ],
            ),
          ),
          const SizedBox(height: 16),
          if (!instance.selected)
            FilledButton(
              onPressed: () => Navigator.of(context).pop(InstanceAction.select),
              child: const Text('Set as default'),
            ),
          if (!instance.selected) const SizedBox(height: 10),
          OutlinedButton(
            onPressed: () {
              if (!_confirmDelete) {
                setState(() => _confirmDelete = true);
                return;
              }
              Navigator.of(context).pop(InstanceAction.delete);
            },
            child: Text(
              _confirmDelete
                  ? 'Tap again to delete ${instance.name}'
                  : 'Delete instance',
            ),
          ),
          if (_confirmDelete) ...[
            const SizedBox(height: 8),
            Text(
              'This permanently removes the instance and its files. The CLI has '
              'the same irreversible contract.',
              textAlign: TextAlign.center,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          ],
          const SizedBox(height: 8),
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('Close'),
          ),
        ],
      ),
    );
  }
}

class _ManageFact extends StatelessWidget {
  const _ManageFact({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(
        children: [
          SizedBox(
            width: 90,
            child: Text(
              label,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ),
          Expanded(
            child: Text(
              value,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.footnote.of(context, emphasized: true),
            ),
          ),
        ],
      ),
    );
  }
}
