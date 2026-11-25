import 'package:material_ui/material_ui.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';
import 'package:relauncher_desktop/src/state/launcher_controller.dart';
import 'package:relauncher_desktop/src/ui/widgets.dart';

/// The first screen of the desktop shell. It renders the daemon's overview, asks
/// for a plan before installing, and shows operation events as they arrive.
class LauncherHome extends StatelessWidget {
  const LauncherHome({required this.controller, super.key});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: AnimatedBuilder(
        animation: controller,
        builder: (context, _) {
          return SafeArea(
            child: Center(
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 1180),
                child: SingleChildScrollView(
                  padding: const EdgeInsets.fromLTRB(28, 24, 28, 48),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      _Header(controller: controller),
                      const SizedBox(height: 26),
                      if (controller.loading)
                        const Padding(
                          padding: EdgeInsets.symmetric(vertical: 80),
                          child: Center(child: CircularProgressIndicator()),
                        )
                      else ...[
                        if (controller.error != null) ...[
                          _ErrorBanner(
                            message: controller.error!,
                            onDismiss: controller.dismissError,
                          ),
                          const SizedBox(height: 18),
                        ],
                        if (controller.overview != null) ...[
                          _AccountStrip(overview: controller.overview!),
                          const SizedBox(height: 18),
                          _ActiveOperation(controller: controller),
                          if (controller.operationStatus != null ||
                              controller.operationRunning)
                            const SizedBox(height: 18),
                          ...controller.overview!.games.map(
                            (game) => Padding(
                              padding: const EdgeInsets.only(bottom: 26),
                              child: _GameSection(
                                game: game,
                                controller: controller,
                              ),
                            ),
                          ),
                        ],
                      ],
                      const SizedBox(height: 30),
                      const _Footer(),
                    ],
                  ),
                ),
              ),
            ),
          );
        },
      ),
    );
  }
}

class _Header extends StatelessWidget {
  const _Header({required this.controller});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Container(
          width: 48,
          height: 48,
          decoration: BoxDecoration(
            color: colors.primary.withValues(alpha: 0.14),
            borderRadius: BorderRadius.circular(15),
            border: Border.all(color: colors.primary.withValues(alpha: 0.35)),
          ),
          child: Icon(Icons.rocket_launch_rounded, color: colors.primary, size: 25),
        ),
        const SizedBox(width: 16),
        Expanded(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text('ReLauncher', style: Theme.of(context).textTheme.displaySmall),
              const SizedBox(height: 4),
              Text(
                'Your library, without the terminal.',
                style: Theme.of(context).textTheme.bodyMedium?.copyWith(
                      color: colors.onSurfaceVariant,
                    ),
              ),
            ],
          ),
        ),
        const SizedBox(width: 12),
        const _FakeBadge(),
        const SizedBox(width: 8),
        IconButton(
          tooltip: 'Refresh',
          onPressed: controller.loading ? null : controller.refresh,
          icon: const Icon(Icons.refresh_rounded),
        ),
      ],
    );
  }
}

class _ErrorBanner extends StatelessWidget {
  const _ErrorBanner({required this.message, required this.onDismiss});

  final String message;
  final VoidCallback onDismiss;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.fromLTRB(14, 10, 8, 10),
      decoration: BoxDecoration(
        color: colors.errorContainer.withValues(alpha: 0.45),
        borderRadius: BorderRadius.circular(12),
        border: Border.all(color: colors.error.withValues(alpha: 0.45)),
      ),
      child: Row(
        children: [
          Icon(Icons.error_outline, color: colors.error, size: 18),
          const SizedBox(width: 9),
          Expanded(
            child: Text(
              message,
              style: Theme.of(context).textTheme.bodySmall?.copyWith(
                    color: colors.onErrorContainer,
                  ),
            ),
          ),
          IconButton(
            tooltip: 'Dismiss',
            onPressed: onDismiss,
            icon: const Icon(Icons.close, size: 16),
          ),
        ],
      ),
    );
  }
}

class _FakeBadge extends StatelessWidget {
  const _FakeBadge();

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 7),
      decoration: BoxDecoration(
        color: colors.tertiary.withValues(alpha: 0.12),
        borderRadius: BorderRadius.circular(999),
        border: Border.all(color: colors.tertiary.withValues(alpha: 0.4)),
      ),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(Icons.science_outlined, size: 14, color: colors.tertiary),
          const SizedBox(width: 6),
          Text(
            'FAKE BACKEND',
            style: Theme.of(context).textTheme.labelSmall?.copyWith(
                  color: colors.tertiary,
                ),
          ),
        ],
      ),
    );
  }
}

class _AccountStrip extends StatelessWidget {
  const _AccountStrip({required this.overview});

  final Overview overview;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    final account = overview.accounts.cast<Account?>().firstWhere(
          (candidate) => candidate?.id == overview.selectedAccountId,
          orElse: () => overview.accounts.isEmpty ? null : overview.accounts.first,
        );
    if (account == null) {
      return const SizedBox.shrink();
    }
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 13),
      decoration: BoxDecoration(
        color: colors.surfaceContainerHighest.withValues(alpha: 0.42),
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: colors.outlineVariant.withValues(alpha: 0.45)),
      ),
      child: Row(
        children: [
          CircleAvatar(
            radius: 16,
            backgroundColor: colors.primary.withValues(alpha: 0.18),
            child: Text(
              account.username.isEmpty ? '?' : account.username[0].toUpperCase(),
              style: TextStyle(color: colors.primary, fontWeight: FontWeight.w700),
            ),
          ),
          const SizedBox(width: 11),
          Text(
            account.username,
            style: Theme.of(context).textTheme.titleMedium,
          ),
          const SizedBox(width: 8),
          Text(
            account.offline ? 'offline profile' : account.provider,
            style: Theme.of(context).textTheme.bodySmall?.copyWith(
                  color: colors.onSurfaceVariant,
                ),
          ),
          const Spacer(),
          Icon(Icons.check_circle_outline, size: 16, color: colors.primary),
          const SizedBox(width: 6),
          Text(
            'selected',
            style: Theme.of(context).textTheme.bodySmall?.copyWith(
                  color: colors.primary,
                ),
          ),
        ],
      ),
    );
  }
}

class _GameSection extends StatelessWidget {
  const _GameSection({required this.game, required this.controller});

  final Game game;
  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          children: [
            Text(game.name, style: Theme.of(context).textTheme.headlineSmall),
            const SizedBox(width: 10),
            _StatusChip(
              label: game.ready ? 'READY' : 'SETUP',
              color: game.ready ? colors.primary : colors.tertiary,
            ),
            const Spacer(),
            Text(
              game.summary,
              style: Theme.of(context).textTheme.bodySmall?.copyWith(
                    color: colors.onSurfaceVariant,
                  ),
            ),
          ],
        ),
        const SizedBox(height: 10),
        if (game.instances.isEmpty)
          _EmptyGame(game: game)
        else
          LayoutBuilder(
            builder: (context, constraints) {
              final columns = constraints.maxWidth > 830 ? 2 : 1;
              final width = columns == 2
                  ? (constraints.maxWidth - 14) / 2
                  : constraints.maxWidth;
              return Wrap(
                spacing: 14,
                runSpacing: 14,
                children: game.instances
                    .map((instance) => SizedBox(
                          width: width,
                          child: _InstanceCard(
                            instance: instance,
                            controller: controller,
                          ),
                        ))
                    .toList(),
              );
            },
          ),
      ],
    );
  }
}

class _EmptyGame extends StatelessWidget {
  const _EmptyGame({required this.game});

  final Game game;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.all(18),
      decoration: BoxDecoration(
        color: colors.surfaceContainerHighest.withValues(alpha: 0.3),
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: colors.outlineVariant.withValues(alpha: 0.4)),
      ),
      child: Row(
        children: [
          Icon(Icons.construction_outlined, color: colors.tertiary),
          const SizedBox(width: 12),
          Expanded(
            child: Text(
              '${game.summary}. ${game.next}',
              style: Theme.of(context).textTheme.bodyMedium,
            ),
          ),
        ],
      ),
    );
  }
}

class _InstanceCard extends StatelessWidget {
  const _InstanceCard({required this.instance, required this.controller});

  final Instance instance;
  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    final isActive = controller.activeInstanceId == instance.id &&
        (controller.operationRunning || controller.operationStatus != null);
    final borderColor = instance.selected
        ? colors.primary.withValues(alpha: 0.65)
        : colors.outlineVariant.withValues(alpha: 0.42);
    final loader = instance.loader.name.isEmpty
        ? 'Vanilla'
        : '${instance.loader.name} ${instance.loader.version}';
    return Container(
      padding: const EdgeInsets.all(17),
      decoration: BoxDecoration(
        color: colors.surfaceContainerHighest.withValues(alpha: 0.34),
        borderRadius: BorderRadius.circular(16),
        border: Border.all(color: borderColor, width: instance.selected ? 1.4 : 1),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  instance.name,
                  style: Theme.of(context).textTheme.titleMedium,
                  overflow: TextOverflow.ellipsis,
                ),
              ),
              if (instance.selected)
                _StatusChip(label: 'SELECTED', color: colors.primary),
            ],
          ),
          const SizedBox(height: 7),
          Text(
            'Minecraft ${instance.gameVersion}',
            style: Theme.of(context).textTheme.bodyMedium?.copyWith(
                  color: colors.onSurfaceVariant,
                ),
          ),
          Text(
            loader,
            style: Theme.of(context).textTheme.bodySmall?.copyWith(
                  color: colors.onSurfaceVariant,
                ),
          ),
          const SizedBox(height: 14),
          Row(
            children: [
              _StatusChip(
                label: instance.installed
                    ? 'INSTALLED'
                    : instance.pendingInstall
                        ? 'PENDING'
                        : 'NOT INSTALLED',
                color: instance.installed
                    ? colors.primary
                    : instance.pendingInstall
                        ? colors.tertiary
                        : colors.outline,
              ),
              const Spacer(),
              if (isActive)
                Text(
                  controller.operationRunning ? 'working…' : 'done',
                  style: Theme.of(context).textTheme.bodySmall?.copyWith(
                        color: colors.primary,
                      ),
                )
              else if (instance.installed)
                FilledButton.icon(
                  onPressed: controller.operationRunning
                      ? null
                      : () => _launch(context),
                  icon: const Icon(Icons.play_arrow_rounded, size: 18),
                  label: const Text('Launch'),
                )
              else
                FilledButton.icon(
                  onPressed: controller.operationRunning
                      ? null
                      : () => _install(context),
                  icon: const Icon(Icons.download_rounded, size: 18),
                  label: const Text('Install'),
                ),
            ],
          ),
        ],
      ),
    );
  }

  Future<void> _install(BuildContext context) async {
    final plan = await controller.planInstall(instance);
    if (!context.mounted || plan == null) return;
    final approved = await showDialog<bool>(
      context: context,
      builder: (context) => InstallPlanDialog(plan: plan),
    );
    if (approved != true || !context.mounted) return;
    await controller.install(
      plan,
      allowSources: plan.sources.map((source) => source.prefix).toSet(),
    );
  }

  Future<void> _launch(BuildContext context) async {
    final approved = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text('Launch ${instance.name}?'),
        content: const Text(
          'This starts the game process. You can cancel it while it is running.',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(context).pop(false),
            child: const Text('Not now'),
          ),
          FilledButton.icon(
            onPressed: () => Navigator.of(context).pop(true),
            icon: const Icon(Icons.play_arrow_rounded),
            label: const Text('Launch'),
          ),
        ],
      ),
    );
    if (approved == true && context.mounted) await controller.launch(instance);
  }
}

class _ActiveOperation extends StatelessWidget {
  const _ActiveOperation({required this.controller});

  final LauncherController controller;

  @override
  Widget build(BuildContext context) {
    if (!controller.operationRunning && controller.operationStatus == null) {
      return const SizedBox.shrink();
    }
    final colors = Theme.of(context).colorScheme;
    final kind = controller.activeKind == 'launch' ? 'Launching' : 'Installing';
    final progress = controller.progress;
    final status = controller.operationStatus;
    final running = controller.operationRunning;
    return Container(
      padding: const EdgeInsets.all(17),
      decoration: BoxDecoration(
        color: colors.primary.withValues(alpha: 0.06),
        borderRadius: BorderRadius.circular(16),
        border: Border.all(color: colors.primary.withValues(alpha: 0.35)),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              if (running)
                const SizedBox(
                  width: 16,
                  height: 16,
                  child: CircularProgressIndicator(strokeWidth: 2),
                )
              else
                Icon(
                  status == 'succeeded'
                      ? Icons.check_circle_outline
                      : Icons.info_outline,
                  size: 18,
                  color: colors.primary,
                ),
              const SizedBox(width: 9),
              Text(
                running
                    ? '$kind ${controller.activeInstanceName ?? ''}'
                    : '${status ?? 'operation'} ${controller.activeInstanceName ?? ''}',
                style: Theme.of(context).textTheme.titleMedium,
              ),
              const Spacer(),
              if (running)
                TextButton(
                  onPressed: controller.cancel,
                  child: const Text('Cancel'),
                ),
            ],
          ),
          const SizedBox(height: 11),
          if (running)
            ClipRRect(
              borderRadius: BorderRadius.circular(99),
              child: LinearProgressIndicator(
                value: progress?.fraction,
                minHeight: 7,
                backgroundColor: colors.surfaceContainerHighest,
              ),
            ),
          if (progress != null && running) ...[
            const SizedBox(height: 9),
            Text(
              '${progress.stage.isEmpty ? 'Working' : progress.stage}'
              '  ·  ${(progress.fraction * 100).clamp(0, 100).toStringAsFixed(0)}%'
              '  ·  ${formatBytes(progress.completedBytes.toInt())} / '
              '${formatBytes(progress.totalBytes.toInt())}',
              style: Theme.of(context).textTheme.bodySmall?.copyWith(
                    color: colors.onSurfaceVariant,
                  ),
            ),
          ],
          if (controller.logs.isNotEmpty) ...[
            const SizedBox(height: 13),
            Container(
              width: double.infinity,
              constraints: const BoxConstraints(maxHeight: 142),
              padding: const EdgeInsets.all(11),
              decoration: BoxDecoration(
                color: const Color(0xFF080C0B),
                borderRadius: BorderRadius.circular(10),
                border: Border.all(
                  color: colors.outlineVariant.withValues(alpha: 0.3),
                ),
              ),
              child: ListView.builder(
                shrinkWrap: true,
                itemCount: controller.logs.length,
                itemBuilder: (context, index) {
                  final line = controller.logs[index];
                  return Text(
                    '${line.level.toUpperCase().padRight(5)}  ${line.message}',
                    style: const TextStyle(
                      fontFamily: 'monospace',
                      fontSize: 11,
                      height: 1.55,
                      color: Color(0xFFB7C7C1),
                    ),
                  );
                },
              ),
            ),
          ],
        ],
      ),
    );
  }
}

class _Footer extends StatelessWidget {
  const _Footer();

  @override
  Widget build(BuildContext context) {
    final colors = Theme.of(context).colorScheme;
    return Text(
      'protocol v1  ·  fake backend  ·  no real files or processes touched',
      style: Theme.of(context).textTheme.labelSmall?.copyWith(
            color: colors.onSurfaceVariant.withValues(alpha: 0.65),
          ),
    );
  }
}

class _StatusChip extends StatelessWidget {
  const _StatusChip({required this.label, required this.color});

  final String label;
  final Color color;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.1),
        borderRadius: BorderRadius.circular(999),
        border: Border.all(color: color.withValues(alpha: 0.35)),
      ),
      child: Text(
        label,
        style: Theme.of(context).textTheme.labelSmall?.copyWith(color: color),
      ),
    );
  }
}
