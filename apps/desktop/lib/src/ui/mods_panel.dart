import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// One instance's installed content as a table a person can act on: enable or
/// disable a row, drag the active rows into a load order, ask the game to sort
/// itself, and see the conflicts the game reports for what is installed now.
///
/// Every mutation goes through the neutral `rl content` surface, so the panel
/// names no game and works for any module that declares an edit capability.
/// A profile whose game exposes no edit still renders, read-only.
class ModsPanel extends StatefulWidget {
  const ModsPanel({
    super.key,
    required this.controller,
    required this.profile,
    required this.onChanged,
  });

  final LauncherController controller;
  final ContentProfile profile;
  final ValueChanged<ContentProfile> onChanged;

  @override
  State<ModsPanel> createState() => _ModsPanelState();
}

class _ModsPanelState extends State<ModsPanel> {
  late ContentProfile _profile = widget.profile;
  var _busy = false;
  String? _error;
  String? _notice;
  List<LauncherContentUpdateView>? _updates;
  var _checking = false;

  ContentProfile get _p => _profile;

  @override
  void didUpdateWidget(ModsPanel oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (!identical(oldWidget.profile, widget.profile)) {
      _profile = widget.profile;
    }
  }

  List<ContentEntry> get _active {
    final rows = _profile.entries.where((entry) => entry.enabled).toList()
      ..sort((left, right) {
        final byOrder = (left.order ?? 1 << 20).compareTo(right.order ?? 1 << 20);
        return byOrder != 0 ? byOrder : left.name.compareTo(right.name);
      });
    return rows;
  }

  List<ContentEntry> get _inactive {
    final rows = _profile.entries.where((entry) => !entry.enabled).toList()
      ..sort((left, right) => left.name.compareTo(right.name));
    return rows;
  }

  List<String> _ids(Iterable<ContentEntry> entries) =>
      [for (final entry in entries) entry.id];

  Future<void> _mutate(List<String> argv) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _error = result.error;
      });
      return;
    }
    final payload = commandPayload(result);
    final updated = payload == null
        ? null
        : ContentProfile.fromJson(payload);
    setState(() {
      _busy = false;
      if (updated != null) _profile = updated;
    });
    if (updated != null) widget.onChanged(updated);
  }

  Future<void> _toggle(ContentEntry entry, bool enabled) => _mutate([
    'content',
    enabled ? 'enable' : 'disable',
    entry.id,
    '--instance',
    _p.instanceId,
    '--game',
    _p.gameId,
    '--yes',
  ]);

  Future<void> _moveBefore(String draggedId, String beforeId) =>
      _submitOrder(orderWith(_ids(_active), draggedId, beforeId));

  Future<void> _moveToEnd(String draggedId) =>
      _submitOrder(orderWith(_ids(_active), draggedId, null));

  Future<void> _submitOrder(List<String> ids) async {
    if (_sameOrder(ids, _ids(_active))) return;
    await _mutate([
      'content',
      'order',
      ids.join(','),
      '--instance',
      _p.instanceId,
      '--game',
      _p.gameId,
      '--yes',
    ]);
  }

  static bool _sameOrder(List<String> left, List<String> right) {
    if (left.length != right.length) return false;
    for (var index = 0; index < left.length; index++) {
      if (left[index] != right[index]) return false;
    }
    return true;
  }

  Future<void> _sort() => _mutate([
    'content',
    'sort',
    '--instance',
    _p.instanceId,
    '--game',
    _p.gameId,
    '--yes',
  ]);

  Future<void> _checkUpdates() async {
    if (_checking) return;
    setState(() {
      _checking = true;
      _error = null;
    });
    final result = await widget.controller.runCommand([
      'content',
      'update',
      'list',
      '--check',
      '--game',
      _p.gameId,
      '--instance',
      _p.instanceId,
    ]);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    setState(() {
      _checking = false;
      _updates = payload == null
          ? const <LauncherContentUpdateView>[]
          : LauncherContentUpdateList.fromJson(payload).updates;
      if (!result.succeeded) _error = result.error;
    });
  }

  Future<void> _applyUpdate() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    final result = await widget.controller.runCommand([
      'content',
      'update',
      'apply',
      _p.gameId,
      '--instance',
      _p.instanceId,
      '--yes',
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _error = result.error;
      });
      return;
    }
    final payload = commandPayload(result);
    final applied = payload == null
        ? null
        : LauncherContentUpdateApplyView.fromJson(payload);
    setState(() {
      _busy = false;
      _notice = applied == null
          ? 'Update command finished.'
          : '${applied.summary} — ${applied.applied} package(s).';
    });
    await _reload();
    await _checkUpdates();
  }

  Future<void> _reload() => _mutate([
    'content',
    'show',
    '--instance',
    _p.instanceId,
    '--game',
    _p.gameId,
  ]);

  Future<void> _addMod() async {
    final started = await showAddModDialog(context, widget.controller, _p);
    if (!mounted || !started) return;
    setState(() {
      _notice = 'Install started. Reload when the operation finishes.';
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final edits = _p.edit;
    final active = _active;
    final inactive = _inactive;
    final conflicts = _p.conflicts;
    final disabled = _busy;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.center,
            children: [
              GlyphIcon(LauncherGlyphs.library, size: 16, color: scheme.primary),
              const SizedBox(width: 8),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      _p.displayName,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.subheadline.of(context, emphasized: true),
                    ),
                    Text(
                      '${_p.instanceId}'
                      ' · ${active.length} of ${_p.entries.length} enabled'
                      '${_p.gameVersion == null ? '' : ' · ${_p.gameVersion}'}',
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              Wrap(
                spacing: 6,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  if (edits.sort)
                    TextButton(
                      onPressed: disabled ? null : _sort,
                      child: const Text('Sort'),
                    ),
                  TextButton(
                    onPressed: disabled ? null : _addMod,
                    child: const Text('Add mod'),
                  ),
                  TextButton(
                    onPressed: disabled || _checking ? null : _checkUpdates,
                    child: Text(_checking ? 'Checking…' : 'Check updates'),
                  ),
                  IconButton(
                    onPressed: disabled ? null : _reload,
                    icon: GlyphIcon(LauncherGlyphs.refresh, size: 15),
                    tooltip: 'Reload this profile',
                  ),
                ],
              ),
            ],
          ),
          if (conflicts.isNotEmpty) ...[
            const SizedBox(height: 10),
            _Conflicts(conflicts: conflicts),
          ],
          if (_updates case final updates?) ...[
            const SizedBox(height: 10),
            _Updates(updates: updates, busy: disabled, onApply: _applyUpdate),
          ],
          if (_p.warnings.isNotEmpty) ...[
            const SizedBox(height: 8),
            for (final warning in _p.warnings.take(6))
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: Text(
                  warning,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.tertiary),
                ),
              ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 10),
            ErrorBanner(
              message: _error!,
              onDismiss: () => setState(() => _error = null),
            ),
          ],
          if (_notice != null) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: Text(
                    _notice!,
                    style: AppTextStyle.caption1.of(context),
                  ),
                ),
                TextButton(
                  onPressed: () => setState(() => _notice = null),
                  child: const Text('Dismiss'),
                ),
              ],
            ),
          ],
          const SizedBox(height: 10),
          if (_p.entries.isEmpty)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 10),
              child: Text(
                'This instance has no installed content yet.',
                style: AppTextStyle.footnote
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
            )
          else ...[
            if (edits.order && active.length > 1) ...[
              for (final entry in active)
                _dropRow(context, entry, disabled: disabled),
              _endDropZone(context, disabled: disabled),
            ] else
              for (var index = 0; index < active.length; index++)
                _row(context, active[index], index, draggable: false),
            if (inactive.isNotEmpty) ...[
              const SizedBox(height: 12),
              MonoLabel('DISABLED · ${inactive.length}'),
              const SizedBox(height: 4),
              for (final entry in inactive)
                _row(context, entry, null, draggable: false),
            ],
          ],
        ],
      ),
    );
  }

  Widget _handle(BuildContext context) => MouseRegion(
    cursor: SystemMouseCursors.grab,
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 2, vertical: 4),
      child: MonoLabel('::', color: context.colorScheme.onSurfaceVariant),
    ),
  );

  Widget _dragFeedback(BuildContext context, ContentEntry entry) {
    final scheme = context.colorScheme;
    return Container(
      constraints: const BoxConstraints(maxWidth: 320),
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      decoration: BoxDecoration(
        color: scheme.surfaceContainerHighest,
        borderRadius: BorderRadius.circular(10),
        border: Border.all(color: scheme.primary),
      ),
      child: Text(
        entry.name.isEmpty ? entry.id : entry.name,
        maxLines: 1,
        overflow: TextOverflow.ellipsis,
        style: AppTextStyle.footnote.of(context, emphasized: true),
      ),
    );
  }

  Widget _dropRow(
    BuildContext context,
    ContentEntry entry, {
    required bool disabled,
  }) {
    final scheme = context.colorScheme;
    return DragTarget<String>(
      onWillAcceptWithDetails: (details) =>
          !disabled && details.data != entry.id,
      onAcceptWithDetails: (details) => _moveBefore(details.data, entry.id),
      builder: (context, candidates, rejected) => DecoratedBox(
        decoration: BoxDecoration(
          border: Border(
            top: BorderSide(
              color: candidates.isEmpty
                  ? scheme.outlineVariant
                  : scheme.primary,
              width: candidates.isEmpty ? 1 : 2,
            ),
          ),
        ),
        child: _row(context, entry, null, draggable: true),
      ),
    );
  }

  Widget _endDropZone(BuildContext context, {required bool disabled}) {
    final scheme = context.colorScheme;
    return DragTarget<String>(
      onWillAcceptWithDetails: (details) =>
          !disabled &&
          _active.isNotEmpty &&
          details.data != _active.last.id,
      onAcceptWithDetails: (details) => _moveToEnd(details.data),
      builder: (context, candidates, rejected) => Container(
        height: 26,
        margin: const EdgeInsets.only(top: 6),
        alignment: Alignment.center,
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(8),
          border: Border.all(
            color: candidates.isEmpty ? scheme.outlineVariant : scheme.primary,
          ),
        ),
        child: MonoLabel(
          candidates.isEmpty ? 'DROP HERE TO MOVE LAST' : 'MOVE TO END',
          color: candidates.isEmpty ? scheme.onSurfaceVariant : scheme.primary,
        ),
      ),
    );
  }

  Widget _row(
    BuildContext context,
    ContentEntry entry,
    int? index, {
    required bool draggable,
  }) {
    final scheme = context.colorScheme;
    final edits = _p.edit;
    final conflicts = _p.conflicts
        .where((conflict) => conflict.packageId == entry.id)
        .toList();
    final tone = conflicts.isEmpty ? scheme.outlineVariant : scheme.error;
    return Padding(
      key: ValueKey(entry.id),
      padding: const EdgeInsets.only(top: 6),
      child: Container(
        padding: const EdgeInsets.fromLTRB(8, 6, 8, 6),
        decoration: BoxDecoration(
          color: entry.enabled
              ? scheme.surfaceContainerHighest
              : scheme.surfaceContainer,
          borderRadius: BorderRadius.circular(12),
          border: Border(left: BorderSide(color: tone, width: conflicts.isEmpty ? 1 : 3)),
        ),
        child: Row(
          children: [
            if (draggable)
              Padding(
                padding: const EdgeInsets.only(right: 6),
                child: Tooltip(
                  message: 'Drop this row on another to move it in front',
                  child: Draggable<String>(
                    data: entry.id,
                    feedback: _dragFeedback(context, entry),
                    childWhenDragging: Opacity(
                      opacity: 0.4,
                      child: _handle(context),
                    ),
                    child: _handle(context),
                  ),
                ),
              )
            else if (entry.order == null)
              const SizedBox(width: 8),
            if (entry.order != null)
              SizedBox(
                width: 30,
                child: MonoLabel(
                  '#${entry.order! + 1}',
                  color: scheme.onSurfaceVariant,
                ),
              ),
            const SizedBox(width: 6),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Flexible(
                        child: Text(
                          entry.name.isEmpty ? entry.id : entry.name,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: AppTextStyle.footnote.of(
                            context,
                            emphasized: true,
                          ).copyWith(
                            color: entry.enabled
                                ? scheme.onSurface
                                : scheme.onSurfaceVariant,
                          ),
                        ),
                      ),
                      if (entry.pinned) ...[
                        const SizedBox(width: 6),
                        StatusPill(label: 'PINNED', color: scheme.tertiary),
                      ],
                    ],
                  ),
                  Text(
                    [
                      entry.id,
                      if (entry.version != null) 'v${entry.version}',
                      if (entry.source != null) entry.source!,
                    ].join(' · '),
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                  for (final conflict in conflicts)
                    Padding(
                      padding: const EdgeInsets.only(top: 2),
                      child: Text(
                        '${conflict.kind}: ${conflict.message}',
                        style: AppTextStyle.caption1
                            .of(context)
                            .copyWith(color: scheme.error),
                      ),
                    ),
                ],
              ),
            ),
            if (edits.enabled) ...[
              const SizedBox(width: 8),
              Switch(
                value: entry.enabled,
                semanticLabel: 'Enable ${entry.name}',
                onChanged: _busy ? null : (value) => _toggle(entry, value),
              ),
            ] else if (!entry.enabled) ...[
              const SizedBox(width: 8),
              StatusPill(label: 'OFF', color: scheme.onSurfaceVariant),
            ],
          ],
        ),
      ),
    );
  }
}

class _Conflicts extends StatelessWidget {
  const _Conflicts({required this.conflicts});

  final List<ContentConflict> conflicts;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Container(
      padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
      decoration: BoxDecoration(
        color: scheme.error.withValues(alpha: 0.08),
        borderRadius: BorderRadius.circular(12),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          MonoLabel(
            'CONFLICTS · ${conflicts.length}',
            color: scheme.error,
          ),
          const SizedBox(height: 4),
          for (final conflict in conflicts.take(8))
            Padding(
              padding: const EdgeInsets.only(top: 2),
              child: Text(
                '${conflict.kind}: ${conflict.message}',
                style: AppTextStyle.caption1.of(context).copyWith(color: scheme.error),
              ),
            ),
        ],
      ),
    );
  }
}

class _Updates extends StatelessWidget {
  const _Updates({
    required this.updates,
    required this.busy,
    required this.onApply,
  });

  final List<LauncherContentUpdateView> updates;
  final bool busy;
  final VoidCallback onApply;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    if (updates.isEmpty) {
      return Text(
        'This module exposes no managed update source for this instance.',
        style: AppTextStyle.caption1
            .of(context)
            .copyWith(color: scheme.onSurfaceVariant),
      );
    }
    final available = updates.where((update) => update.available).toList();
    return Container(
      padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
      decoration: BoxDecoration(
        color: scheme.primary.withValues(alpha: 0.07),
        borderRadius: BorderRadius.circular(12),
      ),
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                MonoLabel('UPDATES', color: scheme.primary),
                const SizedBox(height: 2),
                for (final update in updates.take(4))
                  Text(
                    [
                      update.summary,
                      if (update.currentVersion != null && update.availableVersion != null)
                        '${update.currentVersion} → ${update.availableVersion}',
                      if (update.due) 'due',
                    ].join(' · '),
                    style: AppTextStyle.caption1.of(context),
                  ),
                if (available.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(top: 2),
                    child: Text(
                      '${available.length} of ${updates.length} have an update.',
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
              ],
            ),
          ),
          if (available.isNotEmpty)
            TextButton(
              onPressed: busy ? null : onApply,
              child: const Text('Update'),
            ),
        ],
      ),
    );
  }
}

/// Searches the instance's catalog and starts a consented install through the
/// core daemon, because `content install` is declared long-running. Returns
/// true when an install was started.
Future<bool> showAddModDialog(
  BuildContext context,
  LauncherController controller,
  ContentProfile profile,
) async {
  final started = await showSheet<bool>(
    context: context,
    props: SheetProps(backgroundColor: context.colorScheme.surface),
    builder: (context) => _AddModSheet(controller: controller, profile: profile),
  );
  return started ?? false;
}

class _AddModSheet extends StatefulWidget {
  const _AddModSheet({required this.controller, required this.profile});

  final LauncherController controller;
  final ContentProfile profile;

  @override
  State<_AddModSheet> createState() => _AddModSheetState();
}

class _AddModSheetState extends State<_AddModSheet> {
  final _query = TextEditingController();
  var _searching = false;
  var _installing = false;
  var _planning = false;
  String? _error;
  List<ContentPackage> _results = const [];
  ContentResolution? _resolution;
  ContentPackage? _plannedPackage;
  var _searched = false;

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  Future<void> _search() async {
    final text = _query.text.trim();
    if (text.isEmpty || _searching) return;
    setState(() {
      _searching = true;
      _error = null;
    });
    final result = await widget.controller.runCommand([
      'content',
      'search',
      text,
      '--instance',
      widget.profile.instanceId,
      '--game',
      widget.profile.gameId,
      '--limit',
      '25',
    ]);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    final packages = payload == null
        ? const <ContentPackage>[]
        : LauncherContentPackageList.fromJson(payload).packages;
    setState(() {
      _searching = false;
      _searched = true;
      _results = packages;
      _resolution = null;
      _plannedPackage = null;
      if (!result.succeeded) _error = result.error;
      if (result.succeeded && packages.isEmpty) {
        _error = 'No compatible result. The catalog may be unavailable for '
            'this game version or loader.';
      }
    });
  }

  /// Resolves the complete package closure before any byte is downloaded. The
  /// install command has no plan-hash flag, so this preview is advisory; the
  /// deployment engine still refuses a file plan that changed underneath it.
  Future<void> _plan(ContentPackage package) async {
    if (_planning || _installing) return;
    setState(() {
      _planning = true;
      _error = null;
      _resolution = null;
      _plannedPackage = package;
    });
    final result = await widget.controller.runCommand([
      'content',
      'plan',
      package.id,
      '--instance',
      widget.profile.instanceId,
      '--game',
      widget.profile.gameId,
    ]);
    if (!mounted) return;
    final payload = result.succeeded ? commandPayload(result) : null;
    setState(() {
      _planning = false;
      if (payload == null) {
        _plannedPackage = null;
        _error = result.error.isEmpty
            ? 'The launcher core could not resolve this package.'
            : result.error;
        return;
      }
      _resolution = ContentResolution.fromJson(payload);
    });
  }

  Future<void> _install() async {
    final package = _plannedPackage;
    final resolution = _resolution;
    if (_installing ||
        package == null ||
        resolution == null ||
        !resolution.canApply) {
      return;
    }
    _installing = true;
    final argv = [
      'content',
      'install',
      package.id,
      '--instance',
      widget.profile.instanceId,
      '--game',
      widget.profile.gameId,
      '--allow-download',
      '--yes',
    ];
    await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
    if (!mounted) return;
    Navigator.of(context).pop(true);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 560, maxHeight: 560),
        child: Padding(
          padding: const EdgeInsets.all(18),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            mainAxisSize: MainAxisSize.min,
            children: [
              Text(
                'Add content to ${widget.profile.displayName}',
                style: AppTextStyle.headline.of(context, emphasized: true),
              ),
              const SizedBox(height: 4),
              Text(
                'Search the catalog this game exposes for '
                '${widget.profile.gameVersion ?? 'this instance'}.',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
              ),
              const SizedBox(height: 12),
              Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: _query,
                      autofocus: true,
                      decoration: const InputDecoration(
                        hintText: 'Search mods',
                        isDense: true,
                      ),
                      onSubmitted: (_) => _search(),
                    ),
                  ),
                  const SizedBox(width: 8),
                  TextButton(
                    onPressed: _searching ? null : _search,
                    child: Text(_searching ? 'Searching…' : 'Search'),
                  ),
                ],
              ),
              if (_error != null) ...[
                const SizedBox(height: 10),
                Text(
                  _error!,
                  style: AppTextStyle.caption1.of(context).copyWith(color: scheme.error),
                ),
              ],
              if (_resolution case final resolution?) ...[
                const SizedBox(height: 10),
                _ResolutionReview(
                  resolution: resolution,
                  selector: _plannedPackage?.id ?? '',
                  busy: _planning || _installing,
                  onInstall: _install,
                ),
              ],
              const SizedBox(height: 8),
              Flexible(
                child: _results.isEmpty
                    ? Align(
                        alignment: Alignment.topLeft,
                        child: Text(
                          _searched ? 'Nothing to install.' : 'Results appear here.',
                          style: AppTextStyle.footnote
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                      )
                    : ListView.separated(
                        shrinkWrap: true,
                        itemCount: _results.length,
                        separatorBuilder: (_, _) => const SizedBox(height: 6),
                        itemBuilder: (context, index) {
                          final package = _results[index];
                          return Container(
                            padding: const EdgeInsets.fromLTRB(10, 8, 8, 8),
                            decoration: BoxDecoration(
                              color: scheme.surfaceContainerHighest,
                              borderRadius: BorderRadius.circular(12),
                            ),
                            child: Row(
                              children: [
                                Expanded(
                                  child: Column(
                                    crossAxisAlignment: CrossAxisAlignment.start,
                                    children: [
                                      Text(
                                        package.name.isEmpty
                                            ? package.id
                                            : package.name,
                                        maxLines: 1,
                                        overflow: TextOverflow.ellipsis,
                                        style: AppTextStyle.footnote.of(
                                          context,
                                          emphasized: true,
                                        ),
                                      ),
                                      Text(
                                        [
                                          package.id,
                                          if (package.version != null)
                                            'v${package.version}',
                                          if (package.source != null)
                                            package.source!,
                                        ].join(' · '),
                                        maxLines: 1,
                                        overflow: TextOverflow.ellipsis,
                                        style: AppTextStyle.caption1.of(context).copyWith(
                                          color: scheme.onSurfaceVariant,
                                        ),
                                      ),
                                    ],
                                  ),
                                ),
                                const SizedBox(width: 8),
                                TextButton(
                                  onPressed: _installing || _planning
                                      ? null
                                      : () => _plan(package),
                                  child: Text(
                                    _plannedPackage?.id == package.id
                                        ? 'Plan'
                                        : 'Review',
                                  ),
                                ),
                              ],
                            ),
                          );
                        },
                      ),
              ),
              const SizedBox(height: 10),
              Row(
                mainAxisAlignment: MainAxisAlignment.end,
                children: [
                  TextButton(
                    onPressed: _installing
                        ? null
                        : () => Navigator.of(context).pop(false),
                    child: const Text('Close'),
                  ),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _ResolutionReview extends StatelessWidget {
  const _ResolutionReview({
    required this.resolution,
    required this.selector,
    required this.busy,
    required this.onInstall,
  });

  final ContentResolution resolution;
  final String selector;
  final bool busy;
  final VoidCallback onInstall;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Container(
      padding: const EdgeInsets.all(10),
      decoration: BoxDecoration(
        color: scheme.surfaceContainerHighest,
        borderRadius: BorderRadius.circular(12),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  resolution.canApply
                      ? 'Plan · ${resolution.packages.length} package(s)'
                      : 'Plan blocked · ${resolution.conflicts.length} conflict(s)',
                  style: AppTextStyle.footnote.of(context, emphasized: true),
                ),
              ),
              StatusPill(
                label: resolution.canApply ? 'CAN APPLY' : 'BLOCKED',
                color: resolution.canApply ? scheme.primary : scheme.error,
              ),
            ],
          ),
          const SizedBox(height: 4),
          Text(
            'Resolved from $selector. Install re-resolves this advisory plan; '
            'the file deployment engine still previews and pins its own plan.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          for (final package in resolution.packages.take(8))
            Padding(
              padding: const EdgeInsets.only(top: 3),
              child: Text(
                '${package.name.isEmpty ? package.id : package.name}'
                '${package.version == null ? '' : ' · ${package.version}'}',
                style: AppTextStyle.caption1.of(context),
              ),
            ),
          if (resolution.packages.length > 8)
            Text(
              '… ${resolution.packages.length - 8} more package(s)',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          for (final conflict in resolution.conflicts.take(4))
            Padding(
              padding: const EdgeInsets.only(top: 3),
              child: Text(
                '${conflict.kind} · ${conflict.message}',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.error),
              ),
            ),
          for (final warning in resolution.warnings.take(4))
            Padding(
              padding: const EdgeInsets.only(top: 3),
              child: Text(
                warning,
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.tertiary),
              ),
            ),
          const SizedBox(height: 6),
          Align(
            alignment: Alignment.centerRight,
            child: FilledButton(
              onPressed: !busy && resolution.canApply ? onInstall : null,
              child: Text(
                resolution.canApply
                    ? 'Install ${resolution.packages.length} package(s)'
                    : 'Resolve conflicts first',
              ),
            ),
          ),
        ],
      ),
    );
  }
}

/// Moves [draggedId] in front of [beforeId], or to the end when [beforeId] is
/// null. The result keeps every other id in place, so a surface sends exactly
/// the sequence it shows.
@visibleForTesting
List<String> orderWith(List<String> ids, String draggedId, String? beforeId) {
  final next = [...ids];
  if (!next.remove(draggedId)) return next;
  final index = beforeId == null ? next.length : next.indexOf(beforeId);
  next.insert(index < 0 ? next.length : index, draggedId);
  return next;
}
