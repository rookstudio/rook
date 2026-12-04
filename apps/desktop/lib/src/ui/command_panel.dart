import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// The machine result of one CLI command, rendered as its flat fields plus the
/// typed JSON the core returned. Used by the accounts, Sunrise and tools pages so
/// every command-driven action shows the same evidence.
class CommandResultCard extends StatelessWidget {
  const CommandResultCard({
    super.key,
    required this.result,
    this.title = 'Command result',
    this.onRunNext,
  });

  final CommandResult result;
  final String title;

  /// Runs a recovery argv the core attached to a failed result. The shell
  /// never guesses a next command from prose; a null callback leaves the argv
  /// visible and copyable.
  final Future<void> Function(List<String> argv)? onRunNext;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final fields = result.fields;
    final payload = _pretty(result.payloadJson);
    final data = _pretty(result.dataJson);
    final typed = typedCommandPayload(result);
    final serverBrowser = typed is LauncherServerBrowserList ? typed : null;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GlyphIcon(
                result.succeeded
                    ? LauncherGlyphs.checkCircle
                    : LauncherGlyphs.info,
                size: 18,
                color: result.succeeded ? scheme.primary : scheme.error,
              ),
              const SizedBox(width: 9),
              Expanded(
                child: Text(
                  title,
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
              ),
              StatusPill(
                label: result.succeeded ? 'OK' : 'FAILED',
                color: result.succeeded ? scheme.primary : scheme.error,
              ),
            ],
          ),
          if (!result.succeeded && result.error.isNotEmpty) ...[
            const SizedBox(height: 10),
            Text(
              result.error,
              style: AppTextStyle.footnote
                  .of(context)
                  .copyWith(color: scheme.error, height: 1.4),
            ),
          ],
          if (result.diagnostics.isNotEmpty) ...[
            const SizedBox(height: 12),
            for (final diagnostic in result.diagnostics)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: Container(
                  width: double.infinity,
                  padding: const EdgeInsets.all(12),
                  decoration: ShapeDecoration(
                    color: scheme.errorContainer.withValues(alpha: 0.28),
                    shape: AppShape.md,
                  ),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          MonoLabel(
                            diagnostic.code.isEmpty
                                ? 'DIAGNOSTIC'
                                : diagnostic.code,
                          ),
                          if (diagnostic.severity.isNotEmpty) ...[
                            const SizedBox(width: 8),
                            Text(
                              diagnostic.severity.toUpperCase(),
                              style: AppTextStyle.caption2
                                  .of(context)
                                  .copyWith(color: scheme.error),
                            ),
                          ],
                        ],
                      ),
                      if (diagnostic.message.isNotEmpty) ...[
                        const SizedBox(height: 5),
                        Text(
                          diagnostic.message,
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(height: 1.4),
                        ),
                      ],
                      if (diagnostic.hint.isNotEmpty) ...[
                        const SizedBox(height: 4),
                        Text(
                          diagnostic.hint,
                          style: AppTextStyle.caption1
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      ],
                      if (diagnostic.next.isNotEmpty) ...[
                        const SizedBox(height: 6),
                        Wrap(
                          spacing: 8,
                          runSpacing: 4,
                          crossAxisAlignment: WrapCrossAlignment.center,
                          children: [
                            SelectableText(
                              'rl ${diagnostic.next.join(' ')}',
                              style: const TextStyle(
                                fontFamily: 'monospace',
                                fontSize: 11,
                              ),
                            ),
                            if (onRunNext != null)
                              TextButton(
                                onPressed: () async {
                                  await onRunNext!(diagnostic.next);
                                },
                                child: const Text('Run next'),
                              ),
                          ],
                        ),
                      ],
                    ],
                  ),
                ),
              ),
          ],
          if (serverBrowser != null) ...[
            const SizedBox(height: 12),
            _ServerBrowserRows(servers: serverBrowser.servers),
            if (serverBrowser.next?.isNotEmpty == true) ...[
              const SizedBox(height: 8),
              SelectableText(
                serverBrowser.next!,
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            ],
          ],
          if (serverBrowser == null && fields.isNotEmpty) ...[
            const SizedBox(height: 12),
            for (final field in fields)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 3),
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    SizedBox(
                      width: 150,
                      child: Text(
                        field.label,
                        style: AppTextStyle.caption1
                            .of(context)
                            .copyWith(color: scheme.onSurfaceVariant),
                      ),
                    ),
                    Expanded(
                      child: SelectableText(
                        field.value,
                        style: AppTextStyle.caption1.of(context),
                      ),
                    ),
                  ],
                ),
              ),
          ],
          if (serverBrowser == null && (payload != null || data != null)) ...[
            const SizedBox(height: 14),
            const MonoLabel('MACHINE PAYLOAD'),
            const SizedBox(height: 6),
            Container(
              width: double.infinity,
              constraints: const BoxConstraints(maxHeight: 220),
              padding: const EdgeInsets.all(12),
              decoration: ShapeDecoration(
                color: scheme.surfaceContainerLowest,
                shape: AppShape.md,
              ),
              child: SingleChildScrollView(
                child: SelectableText(
                  payload ?? data!,
                  style: const TextStyle(
                    fontFamily: 'monospace',
                    fontSize: 11,
                    height: 1.45,
                  ),
                ),
              ),
            ),
          ],
        ],
      ),
    );
  }

  static String? _pretty(String json) {
    final text = json.trim();
    if (text.isEmpty || text == 'null') return null;
    try {
      return const JsonEncoder.withIndent('  ').convert(jsonDecode(text));
    } catch (_) {
      return text;
    }
  }
}

/// A neutral server-browser result. The platform owns the shape, so every game
/// that contributes an `IServerBrowser` gets the same list rendering.
class _ServerBrowserRows extends StatelessWidget {
  const _ServerBrowserRows({required this.servers});

  final List<LauncherServerBrowserView> servers;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    if (servers.isEmpty) {
      return Text(
        'No servers matched.',
        style: AppTextStyle.caption1
            .of(context)
            .copyWith(color: scheme.onSurfaceVariant),
      );
    }
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        for (final (index, server) in servers.indexed) ...[
          if (index > 0) const SizedBox(height: 8),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: ShapeDecoration(
              color: scheme.surfaceContainerLowest,
              shape: AppShape.md,
            ),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Expanded(
                      child: Text(
                        server.name.isEmpty ? server.address : server.name,
                        style: AppTextStyle.subheadline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    if (server.favorite)
                      const GlyphIcon(LauncherGlyphs.sparkle, size: 14),
                    if (server.players != null) ...[
                      const SizedBox(width: 8),
                      MonoLabel(
                        server.maxPlayers == null
                            ? '${server.players}'
                            : '${server.players}/${server.maxPlayers}',
                      ),
                    ],
                  ],
                ),
                const SizedBox(height: 3),
                SelectableText(
                  server.address,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
                if (server.region != null || server.status != 'unknown')
                  Padding(
                    padding: const EdgeInsets.only(top: 4),
                    child: Text(
                      [
                        if (server.region != null) server.region!,
                        if (server.status != 'unknown') server.status,
                      ].join(' · '),
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
                if (server.facts.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(top: 5),
                    child: Wrap(
                      spacing: 6,
                      runSpacing: 4,
                      children: [
                        for (final entry in server.facts.entries)
                          if (entry.value.trim().isNotEmpty)
                            MonoLabel('${entry.key}: ${entry.value}'),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        ],
      ],
    );
  }
}

/// The live stderr and terminal result of the last streamed command. A page
/// keeps this beside its form so device-code sign-in instructions are visible
/// before the command finishes.
class CommandFeed extends StatelessWidget {
  const CommandFeed({super.key, required this.controller, this.empty});

  final LauncherController controller;
  final String? empty;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final running = controller.operationRunning;
    final result = controller.lastCommand;
    if (!running && result == null && controller.logs.isEmpty) {
      if (empty == null) return const SizedBox.shrink();
      return Text(
        empty!,
        style: AppTextStyle.caption1
            .of(context)
            .copyWith(color: scheme.onSurfaceVariant),
      );
    }
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GlyphIcon(
                running ? LauncherGlyphs.activity : LauncherGlyphs.checkCircle,
                size: 17,
                color: running ? scheme.secondary : scheme.primary,
              ),
              const SizedBox(width: 9),
              Expanded(
                child: Text(
                  controller.commandLabel ??
                      (running ? 'Running command' : 'Last command'),
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
              ),
              if (running)
                StatusPill(label: 'LIVE', color: scheme.secondary)
              else if (result != null)
                StatusPill(
                  label: result.succeeded ? 'OK' : 'FAILED',
                  color: result.succeeded ? scheme.primary : scheme.error,
                ),
            ],
          ),
          if (controller.logs.isNotEmpty) ...[
            const SizedBox(height: 10),
            Container(
              width: double.infinity,
              constraints: const BoxConstraints(maxHeight: 180),
              padding: const EdgeInsets.all(10),
              decoration: ShapeDecoration(
                color: scheme.surfaceContainerLowest,
                shape: AppShape.md,
              ),
              child: SingleChildScrollView(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    for (final line in controller.logs)
                      Text(
                        line.message,
                        style: TextStyle(
                          fontFamily: 'monospace',
                          fontSize: 11,
                          height: 1.45,
                          color: line.level == 'error'
                              ? scheme.error
                              : scheme.onSurfaceVariant,
                        ),
                      ),
                  ],
                ),
              ),
            ),
          ],
          if (!running && result != null) ...[
            const SizedBox(height: 12),
            CommandResultCard(
              result: result,
              title: controller.commandLabel ?? 'Command result',
              onRunNext: controller.runCommand,
            ),
          ],
        ],
      ),
    );
  }
}
