import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_panel.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/version.dart';

class SettingsPage extends StatefulWidget {
  const SettingsPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<SettingsPage> createState() => _SettingsPageState();
}

class _SettingsPageState extends State<SettingsPage> {
  LauncherSettingsList _settings = const LauncherSettingsList();
  LauncherUpdateView? _update;
  LauncherUpdateView? _desktopUpdate;
  List<Map<String, dynamic>> _assets = const [];
  String? _appliedAssetId;
  CommandResult? _updateResult;
  CommandResult? _desktopUpdateResult;
  String? _error;
  var _loading = true;
  var _busy = false;
  var _checkingUpdate = false;
  var _applyingUpdate = false;
  var _checkingDesktopUpdate = false;
  var _stagingDesktopUpdate = false;

  LauncherController get _controller => widget.controller;
  bool get _locked => _busy || _controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final result = await _controller.runCommand(['settings', 'list']);
      if (!result.succeeded) {
        _error = result.error;
      } else {
        final payload = typedCommandPayload(result);
        if (payload is LauncherSettingsList) _settings = payload;
      }
      await _loadAssets();
    } catch (exception) {
      _error = exception.toString();
    } finally {
      if (mounted) {
        setState(() => _loading = false);
      }
    }
  }

  Future<void> _loadAssets() async {
    final result = await _controller.runCommand(['asset', 'list']);
    if (!result.succeeded) return;
    final payload = decodeJsonObject(result.payloadJson);
    final raw = payload?['assets'];
    if (raw is! List) return;
    _assets = [
      for (final entry in raw)
        if (entry is Map) Map<String, dynamic>.from(entry),
    ];
    final current = payload?['current'];
    _appliedAssetId = current is Map ? current['id'] as String? : null;
  }

  Future<void> _applyAsset(String id) async {
    setState(() => _busy = true);
    try {
      final result = await _controller.runCommand(
        ['asset', 'apply', id],
        reportFailure: true,
      );
      if (result.succeeded) {
        await _controller.loadAppearance();
        await _loadAssets();
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _edit(LauncherSettingView setting) async {
    final value = await showSheet<String>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _SettingEditor(setting: setting),
    );
    if (value == null || value == setting.value) return;
    setState(() => _busy = true);
    try {
      final result = await _controller.runCommand(
        ['settings', 'set', setting.key, value],
        reportFailure: true,
      );
      if (result.succeeded) await _load();
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _checkUpdate() async {
    setState(() {
      _checkingUpdate = true;
      _error = null;
      _updateResult = null;
    });
    try {
      final result = await _controller.runCommand(['update', 'check']);
      if (!result.succeeded) {
        _error = result.error;
      } else {
        final payload = typedCommandPayload(result);
        if (payload is LauncherUpdateView) _update = payload;
      }
    } catch (exception) {
      _error = exception.toString();
    } finally {
      if (mounted) setState(() => _checkingUpdate = false);
    }
  }

  Future<void> _applyUpdate() async {
    setState(() {
      _applyingUpdate = true;
      _error = null;
    });
    try {
      final result = await _controller.runCommand(['update', 'apply']);
      if (mounted) setState(() => _updateResult = result);
      if (result.succeeded) await _checkUpdate();
    } finally {
      if (mounted) setState(() => _applyingUpdate = false);
    }
  }

  Future<void> _checkDesktopUpdate() async {
    setState(() {
      _checkingDesktopUpdate = true;
      _error = null;
      _desktopUpdateResult = null;
    });
    try {
      final result = await _controller.runCommand(['update', 'desktop', 'check']);
      if (!result.succeeded) {
        _error = result.error;
      } else {
        final payload = typedCommandPayload(result);
        if (payload is LauncherUpdateView) _desktopUpdate = payload;
      }
    } catch (exception) {
      _error = exception.toString();
    } finally {
      if (mounted) setState(() => _checkingDesktopUpdate = false);
    }
  }

  Future<void> _stageDesktopUpdate() async {
    setState(() {
      _stagingDesktopUpdate = true;
      _error = null;
      _desktopUpdateResult = null;
    });
    try {
      final result = await _controller.runCommand([
        'update',
        'desktop',
        'apply',
        '--stage',
      ]);
      if (mounted) setState(() => _desktopUpdateResult = result);
    } finally {
      if (mounted) setState(() => _stagingDesktopUpdate = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final account = selectedAccount(_controller.overview);
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 900;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'ROOK // SETTINGS',
                title: 'Settings',
                subtitle:
                    'Durable product settings with their real source. '
                    'Environment overrides stay visible and win over stored values.',
                trailing: wide
                    ? StatusPill(
                        label: _loading ? 'LOADING' : 'DAEMON SETTINGS',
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
                title: 'Appearance packages',
                trailing: TextButton(
                  onPressed: _locked ? null : _load,
                  child: const Text('Refresh'),
                ),
                children: [
                  if (_assets.isEmpty)
                    const Padding(
                      padding: EdgeInsets.symmetric(vertical: 12),
                      child: Text(
                        'No theme or locale package is installed. '
                        'Install one with rl asset install.',
                      ),
                    )
                  else
                    for (final asset in _assets)
                      _SettingRow(
                        icon: LauncherGlyphs.settings,
                        title: asset['displayName'] as String? ?? asset['id'] as String? ?? '',
                        subtitle:
                            '${asset['kind']} · ${asset['version']} · ${asset['id']}',
                        trailing: TextButton(
                          onPressed: _locked || _appliedAssetId == asset['id']
                              ? null
                              : () => _applyAsset(asset['id'] as String),
                          child: Text(
                            _appliedAssetId == asset['id'] ? 'Applied' : 'Apply',
                          ),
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
                        'Schema ${_controller.overview?.schemaVersion ?? 1} · '
                        'handshake checked before the first overview',
                    trailing: StatusPill(
                      label: 'MATCHED',
                      color: scheme.primary,
                    ),
                  ),
                  _SettingRow(
                    icon: LauncherGlyphs.gamepad,
                    title: _controller.backendIsFake
                        ? 'Fake in-process backend'
                        : 'Real launcher daemon',
                    subtitle: _controller.backendIsFake
                        ? 'No socket, network, disk or game process is touched. '
                              'Start rookd to drive real state.'
                        : 'rookd ${_controller.daemonVersion ?? ''} · '
                              'desktop $appVersion · '
                              'every install, launch and command call drives the real rl core.',
                    trailing: StatusPill(
                      label: _controller.backendIsFake ? 'FAKE' : 'REAL',
                      color: _controller.backendIsFake
                          ? scheme.tertiary
                          : scheme.primary,
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 14),
              _SettingsCard(
                title: 'Product settings',
                trailing: TextButton(
                  onPressed: _locked ? null : _load,
                  child: const Text('Refresh'),
                ),
                children: [
                  if (_error != null)
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 10),
                      child: ErrorBanner(
                        message: _error!,
                        onDismiss: () => setState(() => _error = null),
                      ),
                    )
                  else if (_loading)
                    const Padding(
                      padding: EdgeInsets.symmetric(vertical: 18),
                      child: Text('Reading settings from the daemon…'),
                    )
                  else
                    for (final setting in _settings.settings)
                      _SettingRow(
                        icon: LauncherGlyphs.settings,
                        title: setting.key,
                        subtitle:
                            '${setting.defaultValue == setting.value ? 'Default' : setting.source}'
                            ' · ${setting.description ?? ''}'
                            '${setting.allowed.isEmpty ? '' : ' · allowed: ${setting.allowed.join(', ')}'}',
                        trailing: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            StatusPill(
                              label: setting.source.toUpperCase(),
                              color: setting.source == 'environment'
                                  ? scheme.tertiary
                                  : setting.source == 'store'
                                  ? scheme.primary
                                  : scheme.onSurfaceVariant,
                            ),
                            const SizedBox(width: 8),
                            TextButton(
                              onPressed: _locked ? null : () => _edit(setting),
                              child: Text(setting.value.isEmpty ? '(empty)' : setting.value),
                            ),
                          ],
                        ),
                      ),
                ],
              ),
              const SizedBox(height: 14),
              _SettingsCard(
                title: 'Updates',
                children: [
                  _SettingRow(
                    icon: LauncherGlyphs.download,
                    title: _update == null
                        ? 'Signed launcher updates'
                        : _update!.available
                        ? 'Update ${_update!.latestVersion} available'
                        : 'Up to date',
                    subtitle: _update == null
                        ? 'Checks the signed manifest against the release key, then verifies the archive checksum before a single file is replaced.'
                        : 'Current ${_update!.currentVersion} · channel ${_update!.channel} · '
                              '${_update!.verified ? 'manifest verified' : 'not verified'}'
                              '${_update!.notes == null || _update!.notes!.isEmpty ? '' : ' · ${_update!.notes}'}',
                    trailing: Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        TextButton(
                          onPressed: _checkingUpdate || _busy
                              ? null
                              : _checkUpdate,
                          child: Text(_checkingUpdate ? 'Checking' : 'Check'),
                        ),
                        if (_update?.available == true) ...[
                          const SizedBox(width: 6),
                          FilledButton(
                            onPressed: _applyingUpdate || _busy
                                ? null
                                : _applyUpdate,
                            child: Text(_applyingUpdate ? 'Applying' : 'Apply'),
                          ),
                        ],
                      ],
                    ),
                  ),
                  if (_updateResult != null)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 12),
                      child: CommandResultCard(
                        result: _updateResult!,
                        title: 'Update result',
                        onRunNext: _controller.runCommand,
                      ),
                    ),
                ],
              ),
              const SizedBox(height: 14),
              _SettingsCard(
                title: 'Desktop bundle',
                children: [
                  _SettingRow(
                    icon: LauncherGlyphs.download,
                    title: _desktopUpdate == null
                        ? 'Desktop shell updates'
                        : _desktopUpdate!.available
                        ? 'Desktop ${_desktopUpdate!.latestVersion} available'
                        : 'Desktop up to date',
                    subtitle: _desktopUpdate == null
                        ? 'Stages the signed desktop archive beside the app. The new shell starts on the next launch; the running window is never renamed underneath Flutter.'
                        : 'Installed ${_desktopUpdate!.currentVersion} · channel ${_desktopUpdate!.channel} · '
                              '${_desktopUpdate!.verified ? 'manifest verified' : 'not verified'}',
                    trailing: Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        TextButton(
                          onPressed: _checkingDesktopUpdate || _busy
                              ? null
                              : _checkDesktopUpdate,
                          child: Text(
                            _checkingDesktopUpdate ? 'Checking' : 'Check',
                          ),
                        ),
                        if (_desktopUpdate?.available == true) ...[
                          const SizedBox(width: 6),
                          FilledButton(
                            onPressed: _stagingDesktopUpdate || _busy
                                ? null
                                : _stageDesktopUpdate,
                            child: Text(
                              _stagingDesktopUpdate ? 'Staging' : 'Download',
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                  if (_desktopUpdateResult != null)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 12),
                      child: CommandResultCard(
                        result: _desktopUpdateResult!,
                        title: _desktopUpdateResult!.succeeded
                            ? 'Desktop update staged — quit and reopen Rook'
                            : 'Desktop update result',
                        onRunNext: _controller.runCommand,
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
                      onPressed: _controller.operationRunning
                          ? null
                          : _controller.refresh,
                      child: const Text('Refresh'),
                    ),
                  ),
                  _SettingRow(
                    icon: LauncherGlyphs.info,
                    title: 'About this build',
                    subtitle:
                        'Flutter desktop shell · protocol-first · '
                        'Linux, macOS and Windows targets',
                    trailing: MonoLabel(appVersion),
                  ),
                ],
              ),
              const SizedBox(height: 18),
              Text(
                'Settings are stored in product.db by the launcher core. '
                'The environment still wins, and the source pill says which value is effective.',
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

/// One setting editor. A closed set offers its values directly; an open value
/// (the registry URL) is free text and is validated by the command on submit.
class _SettingEditor extends StatefulWidget {
  const _SettingEditor({required this.setting});

  final LauncherSettingView setting;

  @override
  State<_SettingEditor> createState() => _SettingEditorState();
}

class _SettingEditorState extends State<_SettingEditor> {
  late final TextEditingController _value =
      TextEditingController(text: widget.setting.value);

  @override
  void dispose() {
    _value.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final setting = widget.setting;
    return SingleChildScrollView(
      padding: const EdgeInsets.fromLTRB(22, 20, 22, 26),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        mainAxisSize: MainAxisSize.min,
        children: [
          Text(
            setting.key,
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          if (setting.description != null) ...[
            const SizedBox(height: 6),
            Text(
              setting.description!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
            ),
          ],
          const SizedBox(height: 16),
          if (setting.allowed.isNotEmpty)
            for (final option in setting.allowed)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: FilledButton(
                  onPressed: () => Navigator.of(context).pop(option),
                  child: Text(option),
                ),
              )
          else ...[
            TextField(
              controller: _value,
              autofocus: true,
              decoration: const InputDecoration(
                hintText: 'https://example.invalid/index.json',
              ),
              onSubmitted: (value) => Navigator.of(context).pop(value),
            ),
            const SizedBox(height: 12),
            FilledButton(
              onPressed: () => Navigator.of(context).pop(_value.text),
              child: const Text('Save'),
            ),
          ],
          const SizedBox(height: 8),
          TextButton(
            onPressed: () => Navigator.of(context).pop(),
            child: const Text('Cancel'),
          ),
        ],
      ),
    );
  }
}

class _SettingsCard extends StatelessWidget {
  const _SettingsCard({
    required this.title,
    required this.children,
    this.trailing,
  });

  final String title;
  final List<Widget> children;
  final Widget? trailing;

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
          Row(
            children: [
              Expanded(
                child: MonoLabel(title.toUpperCase(), color: scheme.onSurfaceVariant),
              ),
              ?trailing,
            ],
          ),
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
