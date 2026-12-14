import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_form.dart';
import 'package:rook_desktop/src/ui/command_panel.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/client_update_card.dart';
import 'package:rook_desktop/src/ui/content_deployment_card.dart';
import 'package:rook_desktop/src/ui/mods_panel.dart';

/// One installed game as its own launcher. Everything specific to a game comes
/// from its module: readiness and instances from the overview, and every action
/// from the declared command catalog. Adding a game module adds this page with
/// no Dart change.
class GameWorkspacePage extends StatefulWidget {
  const GameWorkspacePage({
    super.key,
    required this.controller,
    required this.game,
    required this.onBack,
  });

  final LauncherController controller;
  final Game game;
  final VoidCallback onBack;

  @override
  State<GameWorkspacePage> createState() => _GameWorkspacePageState();
}

class _GameWorkspacePageState extends State<GameWorkspacePage> {
  final _raw = TextEditingController();
  CommandResult? _rawResult;
  String? _bindingAccountId;
  String? _error;
  var _busy = false;
  List<ContentProfile> _profiles = const [];
  var _profilesLoaded = false;

  String get _root => commandRootForGame(widget.game.id);

  @override
  void initState() {
    super.initState();
    _raw.text = '$_root status';
    Future<void>.microtask(() async {
      await widget.controller.loadCommandCatalog();
      if (widget.game.capabilities.usesAccounts) await _loadBinding();
      await _loadProfiles();
    });
  }

  @override
  void dispose() {
    _raw.dispose();
    super.dispose();
  }

  Future<void> _run(String raw, {bool stream = false}) async {
    final argv = splitCommandLine(raw);
    if (argv.isEmpty || _busy) return;
    final command = widget.controller.commandForArgv(argv);
    if (!stream &&
        command != null &&
        (command.isLongRunning || command.isExternalHandoff)) {
      stream = true;
    }
    setState(() {
      _busy = true;
      _error = null;
      _rawResult = null;
    });
    if (stream) {
      await widget.controller.startCommand(argv, label: 'rl $raw');
      if (mounted) setState(() => _busy = false);
      return;
    }
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _rawResult = result;
      if (!result.succeeded) _error = result.error;
    });
    if (result.succeeded) {
      await widget.controller.refresh();
      await _loadProfiles(force: true);
    }
  }

  /// Reads this game's installed content profiles. A game that exposes no
  /// content capability answers with a refusal; the section then stays absent
  /// rather than turning a missing capability into an error.
  Future<void> _loadProfiles({bool force = false}) async {
    if (_profilesLoaded && !force) return;
    final result = await widget.controller.runCommand(['content', 'list']);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    final profiles = payload == null
        ? const <ContentProfile>[]
        : LauncherContentProfileList.fromJson(
            payload,
          ).profiles.where((profile) => profile.gameId == widget.game.id).toList();
    setState(() {
      _profilesLoaded = true;
      _profiles = profiles;
    });
  }

  Future<void> _loadBinding() async {
    final result = await widget.controller.runCommand(['account', 'bindings']);
    if (!mounted) return;
    final binding = objectList(commandPayload(result)?['bindings'])
        .where((entry) => text(entry['consumer']) == _root)
        .firstOrNull;
    final value = binding?['accountId'];
    if (value is String && value.isNotEmpty) {
      setState(() => _bindingAccountId = value);
    }
  }

  Future<void> _openCommand(CatalogCommand command) async {
    final argv = await showCommandForm(context, widget.controller, command);
    if (!mounted || argv == null) return;
    await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
  }

  Future<void> _bind(String accountId) async {
    final result = await widget.controller.runCommand([
      'account',
      'use',
      accountId,
      '--for',
      _root,
    ]);
    if (!mounted) return;
    if (result.succeeded) {
      setState(() => _bindingAccountId = accountId);
    } else {
      setState(() => _error = result.error);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final game = widget.game;
    final commands = widget.controller.catalog
        .where((command) => command.root == _root)
        .toList();
    final groups = <String, List<CatalogCommand>>{};
    for (final command in commands) {
      groups.putIfAbsent(command.group, () => []).add(command);
    }
    final groupNames = groups.keys.toList()..sort();
    final caps = game.capabilities;
    final accounts = widget.controller.overview?.accounts ?? const <Account>[];
    final boundId = _bindingAccountId ?? game.selectedAccountId;
    final bound = accounts
        .where((account) => account.id == boundId)
        .firstOrNull;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 18, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Align(
                alignment: Alignment.centerLeft,
                child: TextButton.icon(
                  onPressed: widget.onBack,
                  icon: GlyphIcon(LauncherGlyphs.library, size: 15),
                  label: const Text('Back'),
                ),
              ),
              const SizedBox(height: 6),
              PageIntro(
                eyebrow: 'ROOK // ${_root.toUpperCase()}',
                title: game.name,
                subtitle: game.summary.isEmpty
                    ? 'A module-owned game surface.'
                    : game.summary,
                trailing: wide
                    ? StatusPill(
                        label: game.ready ? 'READY' : 'SETUP NEEDED',
                        color: game.ready ? scheme.primary : scheme.tertiary,
                        icon: LauncherGlyphs.gamepad,
                      )
                    : null,
              ),
              if (widget.controller.error != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: widget.controller.error!,
                  onDismiss: widget.controller.dismissError,
                ),
              ],
              if (_error != null) ...[
                const SizedBox(height: 12),
                ErrorBanner(
                  message: _error!,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              const SizedBox(height: 18),
              _readiness(context, game),
              if (game.playStats case final stats?) ...[
                const SizedBox(height: 18),
                _playStats(context, stats),
              ],
              if (caps.contributesInstances) ...[
                const SizedBox(height: 18),
                SectionHeader(
                  title: 'Instances',
                  caption: game.instances.isEmpty
                      ? 'This module has no instances yet.'
                      : 'Instances this module reports. Create, install and play '
                            'through the commands below.',
                ),
                const SizedBox(height: 10),
                if (game.instances.isEmpty)
                  EmptyState(
                    title: 'No ${game.name} instances',
                    body:
                        'Use a create command below. The module owns its '
                        'instance format and validation.',
                    icon: LauncherGlyphs.folder,
                  )
                else
                  for (final instance in game.instances) ...[
                    _InstanceCard(instance: instance),
                    const SizedBox(height: 8),
                  ],
              ],
              if (caps.usesAccounts) ...[
                const SizedBox(height: 18),
                SectionHeader(
                  title: 'Account',
                  caption:
                      'The shared account broker binds one account for the '
                      '$_root consumer.',
                ),
                const SizedBox(height: 10),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 22,
                  padding: const EdgeInsets.all(16),
                  child: Row(
                    children: [
                      AccountAvatar(name: bound?.username ?? '?', size: 38),
                      const SizedBox(width: 11),
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(
                              bound?.username ?? 'No bound account',
                              style: AppTextStyle.subheadline.of(
                                context,
                                emphasized: true,
                              ),
                            ),
                            Text(
                              bound == null
                                  ? 'The game uses the launcher-wide default.'
                                  : '${bound.provider} · consumer $_root',
                              style: AppTextStyle.caption1
                                  .of(context)
                                  .copyWith(color: scheme.onSurfaceVariant),
                            ),
                          ],
                        ),
                      ),
                      if (accounts.isNotEmpty)
                        Wrap(
                          spacing: 6,
                          children: [
                            for (final account in accounts.take(4))
                              Chip(
                                label: account.username,
                                selected: account.id == boundId,
                                onPressed: _busy
                                    ? null
                                    : () => _bind(account.id),
                              ),
                          ],
                        ),
                    ],
                  ),
                ),
              ],
              const SizedBox(height: 22),
              SectionHeader(
                title: 'Client',
                caption:
                    'The installed game build, its selectable versions and the '
                    'integrity check the module itself declares. A check reaches '
                    'the game\'s own update source; nothing runs on page load.',
              ),
              const SizedBox(height: 10),
              ClientUpdateCard(
                controller: widget.controller,
                gameId: widget.game.id,
                instanceId: widget.game.selectedInstanceId,
              ),
              const SizedBox(height: 10),
              ContentDeploymentCard(
                controller: widget.controller,
                gameId: widget.game.id,
                instanceId: widget.game.selectedInstanceId,
              ),
              if (_profiles.isNotEmpty) ...[
                const SizedBox(height: 22),
                SectionHeader(
                  title: 'Mods',
                  caption:
                      'Installed content per instance, with the order, enabled '
                      'state and conflicts the module itself reports. Enable, '
                      'reorder and sort use that module\'s own edit capability.',
                  trailing: TextButton(
                    onPressed: _busy ? null : () => _loadProfiles(force: true),
                    child: const Text('Reload'),
                  ),
                ),
                const SizedBox(height: 10),
                for (final profile in _profiles) ...[
                  ModsPanel(
                    controller: widget.controller,
                    profile: profile,
                    onChanged: (updated) => setState(() {
                      _profiles = [
                        for (final item in _profiles)
                          if (item.instanceId == updated.instanceId) updated else item,
                      ];
                    }),
                  ),
                  const SizedBox(height: 10),
                ],
              ],
              const SizedBox(height: 22),
              SectionHeader(
                title: 'Commands',
                caption: widget.controller.catalogLoading
                    ? 'Reading the module command catalog...'
                    : commands.isEmpty
                    ? 'No declared command matched this module yet.'
                    : 'Every command this module declares, drawn from the same '
                          'declaration the CLI uses.',
                trailing: TextButton(
                  onPressed: _busy
                      ? null
                      : () async {
                          await widget.controller.loadCommandCatalog(
                            force: true,
                          );
                          await widget.controller.refresh();
                        },
                  child: const Text('Reload'),
                ),
              ),
              const SizedBox(height: 10),
              if (groups.isEmpty)
                _fallbackRunner(context)
              else
                for (final group in groupNames) ...[
                  Padding(
                    padding: const EdgeInsets.only(top: 8, bottom: 6),
                    child: MonoLabel(group.toUpperCase()),
                  ),
                  for (final command in groups[group]!) ...[
                    _CommandCard(
                      command: command,
                      busy: _busy,
                      onRun: () => _openCommand(command),
                    ),
                    const SizedBox(height: 8),
                  ],
                ],
              if (groups.isEmpty) ...[
                const SizedBox(height: 16),
                _fallbackRunner(context),
              ],
              const SizedBox(height: 16),
              if (_rawResult != null)
                CommandResultCard(
                  result: _rawResult!,
                  title: 'Command result',
                  onRunNext: widget.controller.runCommand,
                ),
            ],
          ),
        );
      },
    );
  }

  Widget _playStats(BuildContext context, GamePlayStats stats) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GlyphIcon(
                LauncherGlyphs.activity,
                size: 16,
                color: scheme.primary,
              ),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  stats.running
                      ? 'Playing now · ${formatElapsedSeconds(stats.currentSeconds)}'
                      : 'Play time',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
              ),
              StatusPill(
                label: formatPlaySeconds(stats.totalSeconds),
                color: scheme.primary,
              ),
            ],
          ),
          const SizedBox(height: 10),
          Wrap(
            spacing: 18,
            runSpacing: 8,
            children: [
              _playFact(context, 'Sessions', stats.sessionCount.toString()),
              _playFact(
                context,
                'Last played',
                formatPlayWhen(stats.lastPlayedAt),
              ),
              _playFact(
                context,
                'Last session',
                formatPlaySeconds(stats.lastSessionSeconds),
              ),
              _playFact(
                context,
                'Longest',
                formatPlaySeconds(stats.longestSessionSeconds),
              ),
            ],
          ),
          if (stats.instances.length > 1) ...[
            const SizedBox(height: 14),
            for (final instance in stats.instances.take(4))
              Padding(
                padding: const EdgeInsets.only(bottom: 5),
                child: Row(
                  children: [
                    Expanded(
                      child: Text(
                        instance.instanceName,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.footnote.of(context),
                      ),
                    ),
                    Text(
                      formatPlaySeconds(instance.totalSeconds),
                      style: AppTextStyle.footnote
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
          ],
        ],
      ),
    );
  }

  Widget _playFact(BuildContext context, String label, String value) {
    final scheme = context.colorScheme;
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        Text(
          '$label: ',
          style: AppTextStyle.footnote
              .of(context)
              .copyWith(color: scheme.onSurfaceVariant),
        ),
        Text(value, style: AppTextStyle.footnote.of(context)),
      ],
    );
  }

  Widget _readiness(BuildContext context, Game game) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GameMark(gameId: game.id, size: 40, imagePath: game.imagePath),
              const SizedBox(width: 11),
              Expanded(
                child: Text(
                  game.ready ? 'Ready to play' : 'Setup needed',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
              ),
              if (game.steps.isNotEmpty)
                Wrap(
                  spacing: 6,
                  runSpacing: 6,
                  children: [
                    for (final step in game.steps)
                      StatusPill(
                        label: step.label,
                        color: step.done ? scheme.primary : scheme.tertiary,
                        icon: step.done
                            ? LauncherGlyphs.checkCircle
                            : LauncherGlyphs.info,
                      ),
                  ],
                ),
            ],
          ),
          if (game.next.isNotEmpty) ...[
            const SizedBox(height: 10),
            Text(
              'Next: ${game.next}',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
          if (_installFact(game) case final fact when fact.isNotEmpty) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                GlyphIcon(
                  game.capabilities.externalStores.isEmpty
                      ? LauncherGlyphs.download
                      : LauncherGlyphs.gamepad,
                  size: 13,
                  color: scheme.onSurfaceVariant,
                ),
                const SizedBox(width: 7),
                MonoLabel(fact),
              ],
            ),
          ],
          if (game.selectedSubject case final subject?) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                GlyphIcon(
                  LauncherGlyphs.info,
                  size: 13,
                  color: scheme.onSurfaceVariant,
                ),
                const SizedBox(width: 7),
                MonoLabel('Selected ${subject.kind}'),
                const SizedBox(width: 9),
                Flexible(
                  child: Text(
                    subject.displayName.isNotEmpty
                        ? subject.displayName
                        : subject.id,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.caption1.of(context),
                  ),
                ),
              ],
            ),
          ],
          if (game.facts.values.any((value) => value.trim().isNotEmpty)) ...[
            const SizedBox(height: 12),
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final key in game.facts.keys.toList()..sort())
                  if (game.facts[key]!.trim().isNotEmpty)
                    Chip(
                      label:
                          '${instanceFactLabel(key)}: '
                          '${game.facts[key]!.trim()}',
                    ),
              ],
            ),
          ],
        ],
      ),
    );
  }

  /// A compact `STEAM · installed`-style fact for games whose install is owned
  /// outside the launcher. Empty when the module reports neither a store nor an
  /// install state.
  String _installFact(Game game) {
    final caps = game.capabilities;
    final store = caps.externalStores
        .where((value) => value.trim().isNotEmpty)
        .map((value) => value.trim().toUpperCase())
        .join(' / ');
    final state = game.installState.trim();
    final informativeState = state.isNotEmpty && state != 'unknown';
    if (store.isEmpty && !informativeState) return '';
    final fact = store.isEmpty
        ? state
        : informativeState
        ? '$store · $state'
        : store;
    final build = game.hasInstallEvidence()
        ? game.installEvidence!.buildId.trim()
        : '';
    return build.isEmpty ? fact : '$fact · build $build';
  }

  Widget _fallbackRunner(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'The catalog is unavailable. This module can still run any command '
            'its root declares.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _raw,
            textInputAction: TextInputAction.done,
            onSubmitted: (_) => _run(_raw.text),
            decoration: const InputDecoration(hintText: 'command arguments'),
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              Expanded(
                child: OutlinedButton(
                  onPressed: _busy ? null : () => _run(_raw.text),
                  child: const Text('Run'),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: FilledButton(
                  onPressed: _busy ? null : () => _run(_raw.text, stream: true),
                  child: const Text('Run with live log'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _CommandCard extends StatelessWidget {
  const _CommandCard({
    required this.command,
    required this.busy,
    required this.onRun,
  });

  final CatalogCommand command;
  final bool busy;
  final VoidCallback onRun;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 18,
      padding: const EdgeInsets.fromLTRB(14, 10, 8, 10),
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  command.label,
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
                if (command.summary.isNotEmpty) ...[
                  const SizedBox(height: 2),
                  Text(
                    command.summary,
                    maxLines: 2,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ],
                if (command.params.isNotEmpty) ...[
                  const SizedBox(height: 3),
                  Text(
                    command.params
                        .map((param) {
                          final name = param.isArgument
                              ? param.name
                              : param.flag;
                          return param.required ? '<$name>' : '[$name]';
                        })
                        .join(' '),
                    style: AppTextStyle.caption2
                        .of(context)
                        .copyWith(
                          color: scheme.onSurfaceVariant,
                          fontFamily: 'monospace',
                        ),
                  ),
                ],
              ],
            ),
          ),
          const SizedBox(width: 8),
          TextButton(onPressed: busy ? null : onRun, child: const Text('Run')),
        ],
      ),
    );
  }
}

class _InstanceCard extends StatelessWidget {
  const _InstanceCard({required this.instance});

  final Instance instance;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final loader = instanceLoader(instance);
    final hasExtraFacts = instance.facts.entries.any(
      (entry) =>
          entry.key != 'loader' &&
          entry.key != 'java' &&
          entry.value.trim().isNotEmpty,
    );
    final detail = [
      instance.id,
      if (instance.gameVersion.isNotEmpty) instance.gameVersion,
      if (loader.isNotEmpty) loader,
      instance.installed ? 'installed' : 'not installed',
    ].join(' · ');
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.all(14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GameMark(
                gameId: instance.gameId,
                size: 38,
                imagePath: instance.imagePath.isEmpty
                    ? null
                    : instance.imagePath,
              ),
              const SizedBox(width: 11),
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
                          StatusPill(label: 'DEFAULT', color: scheme.primary),
                        ],
                      ],
                    ),
                    const SizedBox(height: 2),
                    Text(
                      detail,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              if (instance.javaLabel.isNotEmpty) MonoLabel(instance.javaLabel),
            ],
          ),
          if (hasExtraFacts) ...[
            const SizedBox(height: 10),
            const Divider(height: 1),
            const SizedBox(height: 6),
            InstanceFactsTable(
              instance: instance,
              exclude: const {'loader', 'java'},
            ),
          ],
        ],
      ),
    );
  }
}
