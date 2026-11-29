import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/command_panel.dart';
import 'package:relauncher_desktop/src/ui/components.dart';
import 'package:relauncher_desktop/src/ui/launcher_glyphs.dart';

class ActivityPage extends StatelessWidget {
  const ActivityPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'RELAUNCHER // ACTIVITY',
                title: 'Activity',
                subtitle: controller.operationRunning
                    ? 'One operation is live. Progress and logs update as events arrive.'
                    : 'Installs, launches, mod changes and raw commands, with retained log lines.',
                trailing: wide
                    ? StatusPill(
                        label: controller.operationRunning
                            ? 'LIVE'
                            : controller.operationStatus == 'succeeded'
                            ? 'COMPLETE'
                            : (controller.operationStatus ?? 'idle')
                                  .toUpperCase(),
                        color:
                            controller.operationRunning ||
                                controller.operationStatus == 'succeeded'
                            ? scheme.primary
                            : controller.operationStatus == 'cancelled'
                            ? scheme.tertiary
                            : controller.operationStatus != null
                            ? scheme.error
                            : scheme.onSurfaceVariant,
                      )
                    : null,
              ),
              const SizedBox(height: 24),
              if (controller.hasOperation)
                OperationPanel(controller: controller)
              else
                EmptyState(
                  title: 'No operation running',
                  body:
                      'Start an install or launch from Home or Library. '
                      'This page will show the exact stage, bytes and log lines '
                      'the daemon emits — no polling.',
                  icon: LauncherGlyphs.activity,
                  action: FilledButton(
                    onPressed: controller.refresh,
                    child: const Text('Refresh overview'),
                  ),
                ),
              if (controller.operations.isNotEmpty) ...[
                const SizedBox(height: 18),
                SectionHeader(
                  title: 'Retained operations',
                  caption:
                      'The daemon keeps terminal sessions across a GUI restart. '
                      'Attach to replay one without starting it again.',
                  trailing: TextButton(
                    onPressed: controller.operationRunning
                        ? null
                        : controller.loadOperations,
                    child: const Text('Refresh'),
                  ),
                ),
                const SizedBox(height: 8),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.all(14),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      for (final operation in controller.operations)
                        _RetainedOperationRow(
                          operation: operation,
                          enabled: !controller.operationRunning,
                          onAttach: () =>
                              controller.attachOperation(operation.operationId),
                        ),
                    ],
                  ),
                ),
              ],
              if (controller.lastCommand != null) ...[
                const SizedBox(height: 14),
                CommandResultCard(
                  result: controller.lastCommand!,
                  title: controller.commandLabel ?? 'Command result',
                  onRunNext: controller.runCommand,
                ),
              ],
              const SizedBox(height: 18),
              Card(
                fill: scheme.surfaceContainer,
                radius: 24,
                padding: const EdgeInsets.all(20),
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    GlyphIcon(
                      LauncherGlyphs.info,
                      size: 18,
                      color: scheme.secondary,
                    ),
                    const SizedBox(width: 10),
                    Expanded(
                      child: Text(
                        'Activity is event-driven. The daemon streams the same '
                        'progress, log and terminal messages for installs, '
                        'launches, mod changes and raw commands over WatchEvents.',
                        style: AppTextStyle.footnote
                            .of(context)
                            .copyWith(
                              color: scheme.onSurfaceVariant,
                              height: 1.45,
                            ),
                      ),
                    ),
                  ],
                ),
              ),
            ],
          ),
        );
      },
    );
  }
}

/// One terminal session the daemon retained. Its payload and logs replay on
/// attach, so this row is history, not a new command invitation.
class _RetainedOperationRow extends StatelessWidget {
  const _RetainedOperationRow({
    required this.operation,
    required this.enabled,
    required this.onAttach,
  });

  final OperationSummary operation;
  final bool enabled;
  final VoidCallback onAttach;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final started = operation.startedAtMs > 0
        ? DateTime.fromMillisecondsSinceEpoch(operation.startedAtMs.toInt())
        : null;
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 3),
      child: Row(
        children: [
          SizedBox(
            width: 78,
            child: Text(
              operation.status.toUpperCase(),
              style: AppTextStyle.caption2.of(context).copyWith(
                color: operation.status == 'succeeded'
                    ? scheme.primary
                    : operation.status == 'failed'
                    ? scheme.error
                    : scheme.onSurfaceVariant,
                fontWeight: FontWeight.w600,
              ),
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  operation.label,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.caption1.of(context),
                ),
                if (started != null)
                  Text(
                    started.toLocal().toString(),
                    style: AppTextStyle.caption2
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
              ],
            ),
          ),
          TextButton(
            onPressed: enabled ? onAttach : null,
            child: const Text('Attach'),
          ),
        ],
      ),
    );
  }
}
