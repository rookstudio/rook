import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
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
                    : 'Install and launch operations, with their retained log lines.',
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
                        'Activity is event-driven. The fake backend currently '
                        'emits the same progress, log and terminal messages the '
                        'future gRPC daemon will send over WatchEvents.',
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
