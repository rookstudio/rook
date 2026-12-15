import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/domain/payloads.g.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/path_picker.dart';

/// Convenience view helpers over the generated share profile payload.
extension _ShareProfileViewX on LauncherShareProfileView {
  /// The profile's name, falling back to its legacy profile name then id.
  String get displayName {
    if (name.isNotEmpty) return name;
    if (profileName.isNotEmpty) return profileName;
    return profileId;
  }

  String get reference => displayName;
  bool get owned =>
      role.toLowerCase() == 'owner' || role.toLowerCase() == 'owned';

  LauncherShareRevisionView? get previousRevision {
    for (var index = history.length - 1; index >= 0; index--) {
      final entry = history[index];
      if (entry.hasSnapshot && entry.revisionId != revisionId) return entry;
    }
    return null;
  }

  String get localTargetText => localTarget ?? '';
  String get feedText => feed ?? '';
  String get descriptionText => description ?? '';
  String get lastErrorText => lastError ?? '';
  String get publishedPathText => publishedPath ?? '';
}

/// Convenience label over the generated local target payload.
extension _ShareTargetViewX on LauncherShareTargetView {
  String get label {
    final versionText = version ?? '';
    return versionText.isEmpty ? name : '$name · $versionText';
  }
}

/// Null-safe feed text for the generated preview payload.
extension _SharePreviewViewX on LauncherSharePreviewView {
  String get feedText => feed ?? '';
}

/// Null-safe file row strings for the generated preview file payload.
extension _ShareFileViewX on LauncherShareFileView {
  String get versionText => version ?? '';
  String get reasonText => reason ?? '';
}

class SharingPage extends StatefulWidget {
  const SharingPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<SharingPage> createState() => _SharingPageState();
}

class _SharingPageState extends State<SharingPage> {
  final _code = TextEditingController();
  final _name = TextEditingController();
  final _description = TextEditingController();

  List<LauncherShareProfileView> _profiles = const [];
  List<LauncherShareTargetView> _targets = const [];
  List<String> _targetErrors = const [];
  List<LauncherShareSyncItemView> _sync = const [];
  LauncherShareTargetView? _target;
  LauncherSharePreviewView? _preview;
  String? _previewedCode;
  final Set<String> _skipped = {};
  bool _follow = false;
  bool _autoApply = false;
  String? _previewError;
  String? _listError;
  String? _syncError;
  String? _actionMessage;
  LauncherShareProfileView? _createdProfile;
  String? _createdCode;
  bool _loading = true;
  bool _busy = false;
  bool _previewing = false;
  bool _creating = false;
  bool _syncing = false;
  bool _awaitingImport = false;
  bool _includeUserFiles = false;
  int? _seenCommand;

  bool get _locked => _busy || widget.controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_loadAll);
  }

  @override
  void dispose() {
    _code.dispose();
    _name.dispose();
    _description.dispose();
    super.dispose();
  }

  Future<void> _loadAll() async {
    await _loadList(showLoading: true);
    await _loadTargets();
    await _checkFeeds();
  }

  Future<void> _loadList({bool showLoading = false}) async {
    if (showLoading && mounted) setState(() => _loading = true);
    final result = await widget.controller.runCommand(['share', 'list']);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _listError = result.error.isEmpty
            ? 'The launcher core refused to list shared profiles.'
            : result.error;
        _loading = false;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      setState(() {
        if (payload is LauncherShareProfileList) {
          _profiles = payload.profiles;
          _listError = null;
        } else {
          _listError =
              'The launcher core returned an unexpected shared-profile list '
              'payload.';
        }
        _loading = false;
      });
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _listError = exception.toString();
        _loading = false;
      });
    }
  }

  Future<void> _loadTargets() async {
    final result = await widget.controller.runCommand(['share', 'targets']);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _targetErrors = [
          result.error.isEmpty
              ? 'The launcher core could not list local targets.'
              : result.error,
        ];
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      setState(() {
        if (payload is LauncherShareTargetList) {
          _targets = payload.targets;
          _targetErrors = payload.errors;
          _target ??= _targets.isEmpty ? null : _targets.first;
        } else {
          _targetErrors = [
            'The launcher core returned an unexpected local-target payload.',
          ];
        }
      });
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _targetErrors = [exception.toString()];
      });
    }
  }

  Future<void> _checkFeeds() async {
    final result = await widget.controller.runCommand([
      'share',
      'sync',
      '--check',
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _syncError = result.error.isEmpty
            ? 'The launcher core could not check shared-profile feeds.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      setState(() {
        if (payload is LauncherShareSyncView) {
          _sync = payload.items;
          _syncError = null;
        } else {
          _sync = const [];
          _syncError =
              'The launcher core returned an unexpected feed-check payload.';
        }
      });
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _syncError = exception.toString();
      });
    }
  }

  Future<void> _reload() async {
    if (mounted) setState(() => _syncing = false);
    await _loadList();
    await _loadTargets();
    await _checkFeeds();
  }

  void _maybeReloadAfterCommand() {
    final marker = widget.controller.lastCommand?.hashCode;
    if (marker == null || marker == _seenCommand) return;
    if (widget.controller.operationRunning) return;
    _seenCommand = marker;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) _reload();
    });
  }

  Future<void> _copyCode(LauncherShareProfileView profile) async {
    setState(() => _busy = true);
    final result = await widget.controller.runCommand([
      'share',
      'code',
      profile.reference,
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core could not produce a code.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      final code = payload is LauncherShareCodeView ? payload.code : '';
      if (code.isEmpty) {
        setState(() {
          _busy = false;
          _actionMessage = 'The launcher core could not produce a code.';
        });
        return;
      }
      await Clipboard.setData(ClipboardData(text: code));
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage =
            'Code for ${profile.displayName} copied to the clipboard.';
      });
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage = exception.toString();
      });
    }
  }

  Future<void> _publish(LauncherShareProfileView profile) async {
    final destination = await showSheet<String>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => const _PublishSheet(),
    );
    if (!mounted || destination == null || destination.trim().isEmpty) return;
    setState(() => _busy = true);
    final result = await widget.controller.runCommand([
      'share',
      'publish',
      profile.reference,
      '--to',
      destination.trim(),
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core refused to publish ${profile.displayName}.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      final published = payload is LauncherSharePublishView ? payload : null;
      final revision = published?.profile.revision ?? profile.revision;
      final path = published != null && published.path.isNotEmpty
          ? published.path
          : destination.trim();
      final refreshed = published?.refreshed ?? false;
      setState(() {
        _busy = false;
        _actionMessage =
            'Published ${profile.displayName} to $path '
            '(revision $revision${refreshed ? ', refreshed from the local target' : ''}).';
      });
      await _loadList();
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage = exception.toString();
      });
    }
  }

  Future<void> _checkUpdate(LauncherShareProfileView profile) async {
    setState(() {
      _busy = true;
      _actionMessage = null;
    });
    final result = await widget.controller.runCommand([
      'share',
      'update',
      profile.reference,
      '--check',
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core could not check ${profile.displayName}.'
            : result.error;
      });
      return;
    }
    var status = '';
    var remote = 0;
    try {
      final payload = typedCommandPayload(result);
      if (payload is LauncherShareCheckView) {
        status = payload.status;
        remote = payload.remoteRevision;
      }
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage = exception.toString();
      });
      return;
    }
    if (!mounted) return;
    if (status == 'update-available') {
      setState(() => _busy = false);
      final approved = await showSheet<bool>(
        context: context,
        props: SheetProps(backgroundColor: context.colorScheme.surface),
        builder: (context) => _UpdateSheet(profile: profile, revision: remote),
      );
      if (!mounted || approved != true) {
        setState(() {
          _actionMessage =
              'Revision $remote is available for ${profile.displayName}; not applied.';
        });
        return;
      }
      await widget.controller.startCommand([
        'share',
        'update',
        profile.reference,
      ], label: 'rl share update ${profile.reference}');
      return;
    }
    setState(() {
      _busy = false;
      _actionMessage = remote > 0
          ? '${profile.displayName}: ${_statusLabel(status)} (revision $remote).'
          : '${profile.displayName}: ${_statusLabel(status)}.';
    });
  }

  Future<void> _setAutoApply(
    LauncherShareProfileView profile,
    bool enabled,
  ) async {
    setState(() {
      _busy = true;
      _actionMessage = null;
    });
    final result = await widget.controller.runCommand([
      'share',
      'policy',
      profile.reference,
      enabled ? '--auto-apply' : '--no-auto-apply',
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _actionMessage = result.succeeded
          ? enabled
                ? 'Auto-apply is on for ${profile.displayName}; newer revisions can be applied '
                      'by the background check.'
                : 'Auto-apply is off for ${profile.displayName}; the background check will only '
                      'report newer revisions.'
          : (result.error.isEmpty
                ? 'The launcher core refused the policy change for ${profile.displayName}.'
                : result.error);
    });
    if (result.succeeded) await _loadList();
  }

  Future<void> _rollback(LauncherShareProfileView profile) async {
    final target = profile.previousRevision;
    if (target == null) return;
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _RollbackSheet(profile: profile, target: target),
    );
    if (!mounted || approved != true) return;
    setState(() {
      _busy = true;
      _actionMessage = null;
    });
    final result = await widget.controller.runCommand([
      'share',
      'rollback',
      profile.reference,
      '--revision',
      '${target.revision}',
      '--yes',
    ]);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core refused to roll back ${profile.displayName}.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      final toRevision = payload is LauncherShareRollbackView
          ? payload.toRevision
          : target.revision;
      setState(() {
        _busy = false;
        _actionMessage =
            'Rolled ${profile.displayName} back to revision $toRevision. '
            'Auto-apply is off; the next check will only report newer revisions.';
      });
      await _loadList();
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage = exception.toString();
      });
    }
  }

  Future<void> _remove(LauncherShareProfileView profile) async {
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _RemoveSheet(profile: profile),
    );
    if (!mounted || approved != true) return;
    setState(() => _busy = true);
    final removed = await widget.controller.runCommand([
      'share',
      'remove',
      profile.reference,
      '--yes',
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      _actionMessage = removed.succeeded
          ? 'Forgot the local share record for ${profile.displayName}.'
          : (removed.error.isEmpty
                ? 'The launcher core refused to remove ${profile.displayName}.'
                : removed.error);
    });
    if (removed.succeeded) await _loadList();
  }

  Future<void> _syncNow() async {
    setState(() {
      _syncing = true;
      _actionMessage = null;
    });
    await widget.controller.startCommand([
      'share',
      'sync',
    ], label: 'rl share sync');
    if (!mounted || widget.controller.operationRunning) return;
    setState(() => _syncing = false);
  }

  Future<void> _previewCode() async {
    final value = _code.text.trim();
    if (value.isEmpty) {
      setState(() {
        _preview = null;
        _skipped.clear();
        _follow = false;
        _autoApply = false;
        _previewError =
            'Paste a share code, a .rlshare path or an http(s) URL.';
      });
      return;
    }
    setState(() {
      _previewing = true;
      _previewError = null;
    });
    final skipped = _skipped.toList()..sort();
    final argv = ['share', 'preview', value];
    if (skipped.isNotEmpty) argv.addAll(['--skip', skipped.join(',')]);
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _previewing = false;
        _preview = null;
        _previewedCode = null;
        _skipped.clear();
        _follow = false;
        _autoApply = false;
        _previewError = result.error.isEmpty
            ? 'The launcher core could not preview this profile.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      setState(() {
        _previewing = false;
        if (payload is LauncherSharePreviewView) {
          final preview = payload;
          _preview = preview;
          _skipped.removeWhere(
            (id) =>
                !preview.files.any((file) => file.id == id && !file.required),
          );
          _previewedCode = value;
          _follow = false;
          _autoApply = false;
        } else {
          _preview = null;
          _previewedCode = null;
          _skipped.clear();
          _follow = false;
          _autoApply = false;
          _previewError = 'The launcher core could not preview this profile.';
        }
      });
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _previewing = false;
        _preview = null;
        _previewedCode = null;
        _skipped.clear();
        _follow = false;
        _autoApply = false;
        _previewError = exception.toString();
      });
    }
  }

  void _toggleFile(LauncherShareFileView file, bool included) {
    if (file.required || _locked || _previewing) return;
    setState(() {
      if (included) {
        _skipped.remove(file.id);
      } else {
        _skipped.add(file.id);
      }
    });
    _previewCode();
  }

  Future<void> _join() async {
    final preview = _preview;
    final value = _code.text.trim();
    if (preview == null || _previewedCode != value) {
      setState(() {
        _previewError = 'Preview this code again before joining.';
      });
      return;
    }
    final argv = ['share', 'import', value, '--yes'];
    if (preview.planId.isNotEmpty) {
      argv.addAll(['--expect-plan', preview.planId]);
    }
    if (preview.sources.isNotEmpty) {
      argv.addAll([
        '--allow-sources',
        preview.sources.map((source) => source.prefix).join(','),
      ]);
    }
    final canFollow = !_isBareCode(value) && preview.feedText.isNotEmpty;
    if (_follow && canFollow) {
      argv.add('--follow');
      if (_autoApply) argv.add('--auto-apply');
    }
    final skipped = _skipped.toList()..sort();
    if (skipped.isNotEmpty) {
      argv.addAll(['--skip', skipped.join(',')]);
    }
    setState(() {
      _awaitingImport = true;
      _previewError = null;
    });
    await widget.controller.startCommand(argv, label: 'rl share import');
  }

  Future<void> _create() async {
    final target = _target;
    final name = _name.text.trim();
    if (target == null || name.isEmpty) return;
    final argv = [
      'share',
      'create',
      target.id,
      '--game',
      target.gameId,
      '--name',
      name,
    ];
    final description = _description.text.trim();
    if (description.isNotEmpty) argv.addAll(['--description', description]);
    if (_includeUserFiles) argv.add('--include-user-files');
    setState(() {
      _creating = true;
      _actionMessage = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    if (!result.succeeded) {
      setState(() {
        _creating = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core refused to create this profile.'
            : result.error;
      });
      return;
    }
    try {
      final payload = typedCommandPayload(result);
      if (!mounted) return;
      if (payload is! LauncherShareProfileView) {
        setState(() {
          _creating = false;
          _actionMessage = 'The launcher core returned an unexpected created-profile payload.';
        });
        return;
      }
      final profileName = payload.name;
      String? code;
      if (profileName.isNotEmpty) {
        final codeResult = await widget.controller.runCommand([
          'share',
          'code',
          profileName,
        ]);
        if (!mounted) return;
        if (codeResult.succeeded) {
          try {
            final codePayload = typedCommandPayload(codeResult);
            if (codePayload is LauncherShareCodeView &&
                codePayload.code.isNotEmpty) {
              code = codePayload.code;
            }
          } on PayloadContractException catch (exception) {
            if (!mounted) return;
            setState(() {
              _creating = false;
              _createdProfile = payload;
              _createdCode = null;
              _actionMessage = exception.toString();
            });
            return;
          }
        }
      }
      if (!mounted) return;
      setState(() {
        _creating = false;
        _createdProfile = payload;
        _createdCode = code;
        _actionMessage = code == null
            ? 'Created $profileName. Run "share code" to get its transfer code.'
            : null;
      });
      await _loadList();
    } on PayloadContractException catch (exception) {
      if (!mounted) return;
      setState(() {
        _creating = false;
        _actionMessage = exception.toString();
      });
    }
  }

  Future<void> _chooseTarget() async {
    if (_targets.isEmpty) return;
    final index = await showSheet<int>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _TargetSheet(targets: _targets),
    );
    if (!mounted || index == null || index < 0 || index >= _targets.length) {
      return;
    }
    setState(() => _target = _targets[index]);
  }

  @override
  Widget build(BuildContext context) {
    _maybeReloadAfterCommand();
    final scheme = context.colorScheme;
    final error = widget.controller.error;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 1080;
        final left = _profilesColumn(context);
        final right = Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            _joinPanel(context),
            const SizedBox(height: 16),
            _createPanel(context),
          ],
        );
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'ROOK // SHARED PROFILES',
                title: 'Shared profiles',
                subtitle:
                    'Portable game builds you own, import, publish and follow. '
                    'Codes are self-contained; feeds are plain files or URLs.',
                trailing: wide
                    ? StatusPill(
                        label: '${_profiles.length} PROFILES',
                        color: scheme.primary,
                        icon: LauncherGlyphs.library,
                      )
                    : null,
              ),
              if (error != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: error,
                  onDismiss: widget.controller.dismissError,
                ),
              ],
              if (_listError != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: _listError!,
                  onDismiss: () => setState(() => _listError = null),
                ),
              ],
              if (_actionMessage != null) ...[
                const SizedBox(height: 16),
                _NoticeCard(
                  message: _actionMessage!,
                  onDismiss: () => setState(() => _actionMessage = null),
                ),
              ],
              if (_awaitingImport && !widget.controller.operationRunning)
                _importResultCard(context),
              const SizedBox(height: 22),
              if (wide)
                Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Expanded(flex: 5, child: left),
                    const SizedBox(width: 18),
                    Expanded(flex: 4, child: right),
                  ],
                )
              else ...[
                left,
                const SizedBox(height: 20),
                right,
              ],
            ],
          ),
        );
      },
    );
  }

  Widget _profilesColumn(BuildContext context) {
    final scheme = context.colorScheme;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        SectionHeader(
          title: 'Your profiles',
          caption:
              'Owned profiles are captured from a local target. Followed profiles '
              'check a feed; auto-apply and rollback are explicit per profile.',
          trailing: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              if (_syncing)
                Padding(
                  padding: const EdgeInsets.only(right: 10),
                  child: MonoLabel('SYNCING…', size: 9),
                ),
              TextButton.icon(
                onPressed: _locked ? null : _syncNow,
                icon: GlyphIcon(LauncherGlyphs.refresh, size: 15),
                label: const Text('Sync now'),
              ),
            ],
          ),
        ),
        const SizedBox(height: 10),
        if (_sync.isNotEmpty || _syncError != null) ...[
          _syncCard(context),
          const SizedBox(height: 10),
        ],
        if (_loading)
          const Padding(
            padding: EdgeInsets.symmetric(vertical: 16),
            child: LinearProgressIndicator(minHeight: 3),
          )
        else if (_profiles.isEmpty)
          EmptyState(
            title: 'No shared profiles yet',
            body:
                'Create one from a local target below, or join someone else\'s '
                'profile with a code, file or URL.',
            icon: LauncherGlyphs.library,
            action: _loading
                ? null
                : OutlinedButton.icon(
                    onPressed: _locked ? null : _loadAll,
                    icon: GlyphIcon(LauncherGlyphs.refresh, size: 15),
                    label: const Text('Reload'),
                  ),
          )
        else
          for (final profile in _profiles) ...[
            _ProfileCard(
              profile: profile,
              busy: _locked,
              onCopy: () => _copyCode(profile),
              onPublish: () => _publish(profile),
              onCheck: () => _checkUpdate(profile),
              onAutoApply: (value) => _setAutoApply(profile, value),
              onRollback: () => _rollback(profile),
              onRemove: () => _remove(profile),
            ),
            const SizedBox(height: 10),
          ],
        if (_profiles.isNotEmpty && !_loading)
          Align(
            alignment: Alignment.centerLeft,
            child: Text(
              'Status colours come from each profile\'s last recorded check.',
              style: AppTextStyle.caption2
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ),
      ],
    );
  }

  Widget _syncCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 20,
      padding: const EdgeInsets.all(14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              GlyphIcon(
                LauncherGlyphs.activity,
                size: 15,
                color: scheme.secondary,
              ),
              const SizedBox(width: 7),
              Text(
                'Feed check',
                style: AppTextStyle.subheadline.of(context, emphasized: true),
              ),
              const Spacer(),
              Text(
                '${_sync.length} TRACKED',
                style: AppTextStyle.caption2
                    .of(context)
                    .copyWith(
                      color: scheme.onSurfaceVariant,
                      fontFamily: 'monospace',
                    ),
              ),
            ],
          ),
          const SizedBox(height: 8),
          if (_syncError != null) ...[
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                GlyphIcon(LauncherGlyphs.info, size: 14, color: scheme.error),
                const SizedBox(width: 6),
                Expanded(
                  child: Text(
                    _syncError!,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.error),
                  ),
                ),
              ],
            ),
            if (_sync.isNotEmpty) const SizedBox(height: 6),
          ],
          for (final item in _sync)
            Padding(
              padding: const EdgeInsets.only(bottom: 5),
              child: Row(
                children: [
                  Expanded(
                    child: Text(
                      item.name.isEmpty ? (item.detail ?? '') : item.name,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.caption1.of(context),
                    ),
                  ),
                  const SizedBox(width: 8),
                  Text(
                    _statusLabel(item.status),
                    style: AppTextStyle.caption2
                        .of(context, emphasized: true)
                        .copyWith(color: _statusColor(context, item.status)),
                  ),
                ],
              ),
            ),
        ],
      ),
    );
  }

  Widget _joinPanel(BuildContext context) {
    final scheme = context.colorScheme;
    final preview = _preview;
    final previewedCode = _previewedCode ?? _code.text.trim();
    final followAvailable =
        preview != null &&
        preview.feedText.isNotEmpty &&
        !_isBareCode(previewedCode);
    final canJoin =
        preview != null &&
        preview.canApply &&
        _previewedCode == _code.text.trim() &&
        !_locked;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Join a profile',
            caption:
                'Preview first: it lists every source and byte before anything is '
                'downloaded or written.',
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _code,
            minLines: 3,
            maxLines: 6,
            onChanged: (_) => setState(() {
              if (_code.text.trim() != _previewedCode) _skipped.clear();
            }),
            decoration: const InputDecoration(
              hintText: 'RLSHARE1:…, /path/to/coop.rlshare or https://…',
            ),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              OutlinedButton.icon(
                onPressed: _locked || _previewing ? null : _previewCode,
                icon: GlyphIcon(
                  _previewing ? LauncherGlyphs.activity : LauncherGlyphs.info,
                  size: 15,
                ),
                label: Text(_previewing ? 'Previewing…' : 'Preview'),
              ),
              const SizedBox(width: 10),
              FilledButton.icon(
                onPressed: canJoin ? _join : null,
                icon: GlyphIcon(LauncherGlyphs.download, size: 15),
                label: const Text('Join'),
              ),
            ],
          ),
          if (_previewError != null) ...[
            const SizedBox(height: 10),
            Text(
              _previewError!,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          ],
          if (preview != null) ...[
            const SizedBox(height: 14),
            _previewBody(context, preview),
            if (followAvailable) ...[
              const SizedBox(height: 10),
              Row(
                children: [
                  Expanded(
                    child: Text(
                      'Follow this feed. Rook checks the folder or URL while it '
                      'runs and reports newer revisions without writing them.',
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
                  Switch(
                    key: const ValueKey('sharing-follow-switch'),
                    value: _follow,
                    onChanged: _locked
                        ? null
                        : (value) => setState(() {
                            _follow = value;
                            if (!value) _autoApply = false;
                          }),
                  ),
                ],
              ),
              const SizedBox(height: 6),
              Row(
                children: [
                  Expanded(
                    child: Text(
                      _follow
                          ? 'Auto-apply newer revisions. Local edits still stop '
                                'an automatic apply.'
                          : 'Turn on following to enable auto-apply. Local edits '
                                'still stop an automatic apply.',
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
                  Switch(
                    key: const ValueKey('sharing-auto-apply-switch'),
                    value: _autoApply,
                    onChanged: _locked || !_follow
                        ? null
                        : (value) => setState(() => _autoApply = value),
                  ),
                ],
              ),
            ],
          ],
        ],
      ),
    );
  }

  Widget _previewBody(BuildContext context, LauncherSharePreviewView preview) {
    final scheme = context.colorScheme;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          children: [
            Expanded(
              child: Text(
                preview.name.isEmpty ? 'Shared profile' : preview.name,
                style: AppTextStyle.headline.of(context, emphasized: true),
              ),
            ),
            StatusPill(
              label: preview.canApply ? 'CAN APPLY' : 'BLOCKED',
              color: preview.canApply ? scheme.primary : scheme.error,
            ),
          ],
        ),
        const SizedBox(height: 4),
        Text(
          '${preview.gameName} · revision ${preview.revision}'
          '${preview.sourceKind.isEmpty ? '' : ' · ${preview.sourceKind}'}',
          style: AppTextStyle.caption1
              .of(context)
              .copyWith(color: scheme.onSurfaceVariant),
        ),
        if (preview.summary.isNotEmpty) ...[
          const SizedBox(height: 8),
          Text(preview.summary, style: AppTextStyle.footnote.of(context)),
        ],
        if (preview.files.isNotEmpty) ...[
          const SizedBox(height: 10),
          _fileReview(context, preview),
        ],
        if (preview.steps.isNotEmpty) ...[
          const SizedBox(height: 10),
          _BulletList(title: 'Steps', items: preview.steps),
        ],
        if (preview.sources.isNotEmpty) ...[
          const SizedBox(height: 10),
          Text(
            'Sources (${formatBytes(preview.downloadBytes)} declared)',
            style: AppTextStyle.caption1
                .of(context, emphasized: true)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          const SizedBox(height: 5),
          for (final source in preview.sources)
            Padding(
              padding: const EdgeInsets.only(bottom: 4),
              child: Text(
                '${source.kind} · ${source.prefix}'
                '${source.purpose.isEmpty ? '' : ' — ${source.purpose}'}',
                style: AppTextStyle.caption2
                    .of(context)
                    .copyWith(
                      color: scheme.onSurfaceVariant,
                      fontFamily: 'monospace',
                    ),
              ),
            ),
        ],
        if (preview.conflicts.isNotEmpty) ...[
          const SizedBox(height: 10),
          _BulletList(
            title: 'Conflicts',
            items: preview.conflicts,
            color: scheme.error,
          ),
        ],
        if (preview.warnings.isNotEmpty) ...[
          const SizedBox(height: 10),
          _BulletList(
            title: 'Warnings',
            items: preview.warnings,
            color: scheme.tertiary,
          ),
        ],
        if (preview.sources.isNotEmpty) ...[
          const SizedBox(height: 10),
          Text(
            'Joining grants only the exact prefixes listed above. A later '
            'revision that adds a host needs a new approval.',
            style: AppTextStyle.caption2
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
        ],
        if (preview.canApply) ...[
          const SizedBox(height: 6),
          Text(
            'Before writing a followed target, Rook records a platform checkpoint. '
            'A failed apply restores it; a first import into a new target removes the '
            'staged target instead.',
            style: AppTextStyle.caption2
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
        ],
      ],
    );
  }

  Widget _fileReview(BuildContext context, LauncherSharePreviewView preview) {
    final scheme = context.colorScheme;
    final selected = preview.files
        .where((file) => file.required || !_skipped.contains(file.id))
        .length;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Row(
          children: [
            Text(
              'Files',
              style: AppTextStyle.caption1
                  .of(context, emphasized: true)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
            const Spacer(),
            Text(
              '$selected of ${preview.files.length} included',
              style: AppTextStyle.caption2
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
        ),
        const SizedBox(height: 5),
        for (final file in preview.files) _fileRow(context, file),
        const SizedBox(height: 2),
        Text(
          'Required entries stay included. Optional entries you clear are passed as '
          '--skip and recorded for later updates.',
          style: AppTextStyle.caption2
              .of(context)
              .copyWith(color: scheme.onSurfaceVariant),
        ),
      ],
    );
  }

  Widget _fileRow(BuildContext context, LauncherShareFileView file) {
    final scheme = context.colorScheme;
    final included = file.required || !_skipped.contains(file.id);
    final tone = switch (file.change) {
      'add' => scheme.primary,
      'update' => scheme.secondary,
      'remove' => scheme.error,
      'keep' => scheme.onSurfaceVariant,
      _ => scheme.onSurfaceVariant,
    };
    final details = [
      if (file.versionText.isNotEmpty) file.versionText,
      if (file.size > 0) formatBytes(file.size),
      if (file.required) 'required',
      file.trusted ? 'hash verified' : 'unverified',
      if (file.reasonText.isNotEmpty) file.reasonText,
    ].join(' · ');
    return GestureDetector(
      onTap: file.required || _locked || _previewing
          ? null
          : () => _toggleFile(file, !included),
      child: Padding(
        padding: const EdgeInsets.only(bottom: 5),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Container(
              width: 18,
              height: 18,
              margin: const EdgeInsets.only(top: 1),
              alignment: Alignment.center,
              decoration: ShapeDecoration(
                color: included ? tone.withValues(alpha: 0.16) : null,
                shape: RoundedRectangleBorder(
                  borderRadius: BorderRadius.circular(5),
                  side: BorderSide(
                    color: file.required
                        ? tone.withValues(alpha: 0.7)
                        : scheme.outlineVariant,
                  ),
                ),
              ),
              child: included
                  ? Text(
                      '✓',
                      style: TextStyle(
                        color: tone,
                        fontSize: 12,
                        fontWeight: FontWeight.w700,
                      ),
                    )
                  : null,
            ),
            const SizedBox(width: 8),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Expanded(
                        child: Text(
                          file.name.isEmpty ? file.id : file.name,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: AppTextStyle.caption1.of(
                            context,
                            emphasized: included,
                          ),
                        ),
                      ),
                      const SizedBox(width: 6),
                      Text(
                        file.change.toUpperCase(),
                        style: AppTextStyle.caption2
                            .of(context, emphasized: true)
                            .copyWith(color: tone, fontFamily: 'monospace'),
                      ),
                    ],
                  ),
                  if (details.isNotEmpty)
                    Text(
                      details,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _createPanel(BuildContext context) {
    final scheme = context.colorScheme;
    final target = _target;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Create a profile',
            caption:
                'Capture one local instance, mod profile or load order. Nothing is '
                'uploaded; publish the code yourself afterwards.',
          ),
          const SizedBox(height: 12),
          Card(
            fill: scheme.surfaceContainerHigh,
            radius: 16,
            padding: const EdgeInsets.fromLTRB(14, 10, 8, 10),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      MonoLabel(
                        target == null ? 'NO TARGET SELECTED' : target.gameName,
                        size: 9.5,
                        color: scheme.primary,
                      ),
                      const SizedBox(height: 3),
                      Text(
                        target == null
                            ? 'Choose a local target'
                            : '${target.label} · ${target.contentCount} items',
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.footnote.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                      if (target != null && target.detail.isNotEmpty)
                        Text(
                          target.detail,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: AppTextStyle.caption2
                              .of(context)
                              .copyWith(color: scheme.onSurfaceVariant),
                        ),
                    ],
                  ),
                ),
                const SizedBox(width: 8),
                TextButton(
                  onPressed: _targets.isEmpty || _locked ? null : _chooseTarget,
                  child: Text(target == null ? 'Select' : 'Change'),
                ),
              ],
            ),
          ),
          if (_targets.isEmpty) ...[
            const SizedBox(height: 6),
            Text(
              'No installed game adapter reports an exportable target.',
              style: AppTextStyle.caption2
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ],
          if (_targetErrors.isNotEmpty) ...[
            const SizedBox(height: 6),
            for (final message in _targetErrors)
              Text(
                message,
                style: AppTextStyle.caption2
                    .of(context)
                    .copyWith(color: scheme.tertiary),
              ),
          ],
          const SizedBox(height: 10),
          TextField(
            controller: _name,
            textInputAction: TextInputAction.next,
            onChanged: (_) => setState(() {}),
            decoration: const InputDecoration(hintText: 'Profile name'),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _description,
            minLines: 1,
            maxLines: 3,
            decoration: const InputDecoration(
              hintText: 'Short description (optional)',
            ),
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Include user files',
                      style: AppTextStyle.footnote.of(
                        context,
                        emphasized: true,
                      ),
                    ),
                    Text(
                      'User-owned configs are never exported silently.',
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              Switch(
                value: _includeUserFiles,
                onChanged: _locked
                    ? null
                    : (value) => setState(() => _includeUserFiles = value),
              ),
            ],
          ),
          const SizedBox(height: 10),
          FilledButton.icon(
            onPressed:
                _locked ||
                    _creating ||
                    target == null ||
                    _name.text.trim().isEmpty
                ? null
                : _create,
            icon: GlyphIcon(
              _creating ? LauncherGlyphs.activity : LauncherGlyphs.sparkle,
              size: 15,
            ),
            label: const Text('Create profile'),
          ),
          if (_createdProfile != null) ...[
            const SizedBox(height: 12),
            _createdCard(context),
          ],
        ],
      ),
    );
  }

  Widget _createdCard(BuildContext context) {
    final scheme = context.colorScheme;
    final profile = _createdProfile!;
    final code = _createdCode;
    return Card(
      fill: scheme.primary.withValues(alpha: 0.08),
      radius: 18,
      padding: const EdgeInsets.all(14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              GlyphIcon(
                LauncherGlyphs.checkCircle,
                size: 16,
                color: scheme.primary,
              ),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  'Created ${profile.name.isEmpty ? 'profile' : profile.name}',
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
              ),
              if (code != null)
                IconButton(
                  onPressed: () async {
                    await Clipboard.setData(ClipboardData(text: code));
                    if (!mounted) return;
                    setState(() {
                      _actionMessage =
                          'New profile code copied to the clipboard.';
                    });
                  },
                  icon: GlyphIcon(Glyphs.copy, size: 16),
                  tooltip: 'Copy code',
                ),
            ],
          ),
          if (code == null)
            Text(
              'The profile exists but its code could not be read. '
              'Use "share code" from Tools.',
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            )
          else ...[
            const SizedBox(height: 8),
            SelectableText(
              code,
              maxLines: 4,
              style: AppTextStyle.caption2
                  .of(context)
                  .copyWith(fontFamily: 'monospace'),
            ),
          ],
        ],
      ),
    );
  }

  Widget _importResultCard(BuildContext context) {
    final scheme = context.colorScheme;
    final last = widget.controller.lastCommand;
    if (last == null) return const SizedBox.shrink();
    LauncherShareImportView? payload;
    String? contractError;
    try {
      final decoded = typedCommandPayload(last);
      if (decoded is LauncherShareImportView) payload = decoded;
    } on PayloadContractException catch (exception) {
      contractError = exception.toString();
    }
    if (contractError != null) {
      return Padding(
        padding: const EdgeInsets.only(top: 16),
        child: Card(
          fill: scheme.surfaceContainerHigh,
          radius: 20,
          padding: const EdgeInsets.all(14),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              GlyphIcon(LauncherGlyphs.info, size: 16, color: scheme.error),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  contractError,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.error),
                ),
              ),
              IconButton(
                onPressed: () => setState(() => _awaitingImport = false),
                icon: GlyphIcon(Glyphs.close, size: 14),
                tooltip: 'Dismiss',
              ),
            ],
          ),
        ),
      );
    }
    if (payload == null) return const SizedBox.shrink();
    final applied = payload.applied;
    final warnings = payload.warnings;
    final updated = payload.updated;
    return Padding(
      padding: const EdgeInsets.only(top: 16),
      child: Card(
        fill: scheme.surfaceContainerHigh,
        radius: 20,
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                GlyphIcon(
                  LauncherGlyphs.checkCircle,
                  size: 16,
                  color: scheme.primary,
                ),
                const SizedBox(width: 8),
                Text(
                  updated ? 'Profile updated' : 'Profile joined',
                  style: AppTextStyle.subheadline.of(context, emphasized: true),
                ),
                const Spacer(),
                IconButton(
                  onPressed: () => setState(() => _awaitingImport = false),
                  icon: GlyphIcon(Glyphs.close, size: 14),
                  tooltip: 'Dismiss',
                ),
              ],
            ),
            if (applied.isNotEmpty)
              for (final line in applied.take(6))
                Text(
                  '• $line',
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
            for (final warning in warnings)
              Text(
                '! $warning',
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.tertiary),
              ),
          ],
        ),
      ),
    );
  }

  String _statusLabel(String status) => switch (status) {
    'current' => 'Current',
    'update-available' => 'Update available',
    'updated' => 'Updated',
    'rolled-back' => 'Rolled back',
    'pinned' => 'Pinned',
    'check-only' => 'Check only',
    'local-changes' => 'Local edits',
    'feed-older' => 'Feed older',
    'revision-conflict' => 'Revision conflict',
    'consent-required' => 'New sources need consent',
    'failed' => 'Failed',
    _ => status.isEmpty ? 'Unknown' : status,
  };

  Color _statusColor(BuildContext context, String status) {
    final scheme = context.colorScheme;
    return switch (status) {
      'current' || 'updated' || 'rolled-back' || 'check-only' => scheme.primary,
      'update-available' => scheme.secondary,
      'local-changes' ||
      'feed-older' ||
      'revision-conflict' ||
      'consent-required' ||
      'failed' => scheme.error,
      _ => scheme.onSurfaceVariant,
    };
  }
}

bool _isBareCode(String value) => value.startsWith('RLSHARE1:');

class _ProfileCard extends StatelessWidget {
  const _ProfileCard({
    required this.profile,
    required this.busy,
    required this.onCopy,
    required this.onPublish,
    required this.onCheck,
    required this.onAutoApply,
    required this.onRollback,
    required this.onRemove,
  });

  final LauncherShareProfileView profile;
  final bool busy;
  final VoidCallback onCopy;
  final VoidCallback onPublish;
  final VoidCallback onCheck;
  final ValueChanged<bool> onAutoApply;
  final VoidCallback onRollback;
  final VoidCallback onRemove;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final lastError = profile.lastErrorText;
    final tone = lastError.isEmpty ? scheme.primary : scheme.error;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Container(
                width: 38,
                height: 38,
                alignment: Alignment.center,
                decoration: ShapeDecoration(
                  color: tone.withValues(alpha: 0.12),
                  shape: AppShape.md,
                ),
                child: GlyphIcon(LauncherGlyphs.library, size: 18, color: tone),
              ),
              const SizedBox(width: 11),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      profile.displayName,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.headline.of(
                        context,
                        emphasized: true,
                      ),
                    ),
                    const SizedBox(height: 2),
                    Text(
                      '${profile.gameName} · revision ${profile.revision}'
                      '${profile.role.isEmpty ? '' : ' · ${profile.role}'}',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: AppTextStyle.caption1
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ],
                ),
              ),
              StatusPill(
                label: profile.role.isEmpty
                    ? 'PROFILE'
                    : profile.role.toUpperCase(),
                color: profile.owned ? scheme.primary : scheme.secondary,
              ),
            ],
          ),
          if (profile.descriptionText.isNotEmpty) ...[
            const SizedBox(height: 8),
            Text(
              profile.descriptionText,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.footnote.of(context),
            ),
          ],
          const SizedBox(height: 10),
          _fact(context, 'Target', profile.localTargetText, fallback: 'none'),
          _fact(context, 'Feed', profile.feedText, fallback: 'not following'),
          if (profile.publishedPathText.isNotEmpty)
            _fact(context, 'Published', profile.publishedPathText),
          if (profile.approximateBytes > 0)
            _fact(context, 'Content', formatBytes(profile.approximateBytes)),
          if (lastError.isNotEmpty)
            Text(
              lastError,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          if (!profile.owned && profile.feedText.isNotEmpty) ...[
            const SizedBox(height: 6),
            Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        'Auto-apply',
                        style: AppTextStyle.footnote.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                      Text(
                        profile.autoApply
                            ? 'The background check may apply newer revisions.'
                            : 'The background check only reports newer revisions.',
                        style: AppTextStyle.caption2
                            .of(context)
                            .copyWith(color: scheme.onSurfaceVariant),
                      ),
                    ],
                  ),
                ),
                Switch(
                  value: profile.autoApply,
                  onChanged: busy ? null : onAutoApply,
                ),
              ],
            ),
          ],
          const SizedBox(height: 10),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              OutlinedButton.icon(
                onPressed: busy ? null : onCopy,
                icon: GlyphIcon(Glyphs.copy, size: 14),
                label: const Text('Copy code'),
              ),
              OutlinedButton.icon(
                onPressed: busy || !profile.owned ? null : onPublish,
                icon: GlyphIcon(LauncherGlyphs.folder, size: 14),
                label: const Text('Publish'),
              ),
              OutlinedButton.icon(
                onPressed: busy || profile.owned || profile.feedText.isEmpty
                    ? null
                    : onCheck,
                icon: GlyphIcon(LauncherGlyphs.refresh, size: 14),
                label: const Text('Check for updates'),
              ),
              if (profile.previousRevision != null)
                OutlinedButton.icon(
                  onPressed: busy ? null : onRollback,
                  icon: GlyphIcon(LauncherGlyphs.refresh, size: 14),
                  label: Text(
                    'Roll back to r${profile.previousRevision!.revision}',
                  ),
                ),
              TextButton.icon(
                onPressed: busy ? null : onRemove,
                icon: GlyphIcon(LauncherGlyphs.trash, size: 14),
                label: const Text('Remove'),
              ),
            ],
          ),
        ],
      ),
    );
  }

  Widget _fact(
    BuildContext context,
    String label,
    String value, {
    String fallback = '',
  }) {
    final scheme = context.colorScheme;
    final shown = value.isEmpty ? fallback : value;
    if (shown.isEmpty) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 2),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(width: 70, child: MonoLabel(label.toUpperCase(), size: 9)),
          Expanded(
            child: Text(
              shown,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.onSurfaceVariant),
            ),
          ),
        ],
      ),
    );
  }
}

class _BulletList extends StatelessWidget {
  const _BulletList({required this.title, required this.items, this.color});

  final String title;
  final List<String> items;
  final Color? color;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final tone = color ?? scheme.onSurfaceVariant;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          title,
          style: AppTextStyle.caption1
              .of(context, emphasized: true)
              .copyWith(color: tone),
        ),
        const SizedBox(height: 3),
        for (final item in items)
          Padding(
            padding: const EdgeInsets.only(bottom: 3),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('• ', style: TextStyle(color: tone)),
                Expanded(
                  child: Text(
                    item,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  ),
                ),
              ],
            ),
          ),
      ],
    );
  }
}

class _NoticeCard extends StatelessWidget {
  const _NoticeCard({required this.message, required this.onDismiss});

  final String message;
  final VoidCallback onDismiss;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainerHigh,
      radius: 18,
      padding: const EdgeInsets.fromLTRB(14, 10, 6, 10),
      child: Row(
        children: [
          GlyphIcon(LauncherGlyphs.info, size: 16, color: scheme.primary),
          const SizedBox(width: 9),
          Expanded(
            child: Text(message, style: AppTextStyle.footnote.of(context)),
          ),
          IconButton(
            onPressed: onDismiss,
            icon: GlyphIcon(Glyphs.close, size: 14),
            tooltip: 'Dismiss',
          ),
        ],
      ),
    );
  }
}

class _TargetSheet extends StatelessWidget {
  const _TargetSheet({required this.targets});

  final List<LauncherShareTargetView> targets;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(22, 24, 22, 20),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Choose a local target',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 6),
          Text(
            'Only targets the installed game adapters can export appear here.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant),
          ),
          const SizedBox(height: 14),
          ConstrainedBox(
            constraints: const BoxConstraints(maxHeight: 420),
            child: SingleChildScrollView(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  for (var index = 0; index < targets.length; index++)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 8),
                      child: Card(
                        fill: scheme.surfaceContainerHigh,
                        radius: 16,
                        padding: const EdgeInsets.all(13),
                        onPressed: () => Navigator.of(context).pop(index),
                        child: Row(
                          children: [
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(
                                    targets[index].label,
                                    style: AppTextStyle.subheadline.of(
                                      context,
                                      emphasized: true,
                                    ),
                                  ),
                                  const SizedBox(height: 2),
                                  Text(
                                    '${targets[index].gameName} · '
                                    '${targets[index].contentCount} items'
                                    '${targets[index].detail.isEmpty ? '' : ' · ${targets[index].detail}'}',
                                    maxLines: 2,
                                    overflow: TextOverflow.ellipsis,
                                    style: AppTextStyle.caption2
                                        .of(context)
                                        .copyWith(
                                          color: scheme.onSurfaceVariant,
                                        ),
                                  ),
                                ],
                              ),
                            ),
                            GlyphIcon(
                              Glyphs.chevronForward,
                              size: 16,
                              color: scheme.onSurfaceVariant,
                            ),
                          ],
                        ),
                      ),
                    ),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class _PublishSheet extends StatefulWidget {
  const _PublishSheet();

  @override
  State<_PublishSheet> createState() => _PublishSheetState();
}

class _PublishSheetState extends State<_PublishSheet> {
  final _path = TextEditingController();

  @override
  void dispose() {
    _path.dispose();
    super.dispose();
  }

  Future<void> _browse() async {
    final picked = await showPathPicker(
      context,
      directory: true,
      initial: _path.text.trim(),
    );
    if (!mounted || picked == null) return;
    setState(() => _path.text = picked);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(24, 26, 24, 22),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Publish to a feed',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 6),
          Text(
            'Writes the code atomically into a folder as <name>.rlshare, or to '
            'one file. A synced folder or static web root is the transport.',
            style: AppTextStyle.caption1
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
          ),
          const SizedBox(height: 14),
          TextField(
            controller: _path,
            autofocus: true,
            textInputAction: TextInputAction.done,
            onChanged: (_) => setState(() {}),
            decoration: const InputDecoration(
              hintText: '~/Sync/rl-profiles or ~/public_html/coop.rlshare',
            ),
          ),
          const SizedBox(height: 8),
          Align(
            alignment: Alignment.centerLeft,
            child: TextButton.icon(
              onPressed: _browse,
              icon: GlyphIcon(LauncherGlyphs.folder, size: 15),
              label: const Text('Choose folder'),
            ),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: () => Navigator.of(context).pop(),
                  child: const Text('Cancel'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(
                  onPressed: _path.text.trim().isEmpty
                      ? null
                      : () => Navigator.of(context).pop(_path.text.trim()),
                  child: const Text('Publish'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _UpdateSheet extends StatelessWidget {
  const _UpdateSheet({required this.profile, required this.revision});

  final LauncherShareProfileView profile;
  final int revision;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Update ${profile.displayName}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'Revision $revision is available and will replace the managed local '
            'target. Local edits made since the last apply will stop the update.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
          ),
          const SizedBox(height: 20),
          Row(
            children: [
              Expanded(
                child: TextButton(
                  onPressed: () => Navigator.of(context).pop(false),
                  child: const Text('Not now'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Apply update'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _RollbackSheet extends StatelessWidget {
  const _RollbackSheet({required this.profile, required this.target});

  final LauncherShareProfileView profile;
  final LauncherShareRevisionView target;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Roll back ${profile.displayName}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'Restores the stored revision ${target.revision} over the local target. '
            'This does not read the feed. Auto-apply will be turned off so the next '
            'background check does not immediately undo the rollback.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
          ),
          const SizedBox(height: 20),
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
                child: FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: Text('Restore r${target.revision}'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}

class _RemoveSheet extends StatelessWidget {
  const _RemoveSheet({required this.profile});

  final LauncherShareProfileView profile;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    return Padding(
      padding: const EdgeInsets.fromLTRB(26, 28, 26, 26),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            'Forget ${profile.displayName}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'This removes the sharing record on this machine only. The game '
            'instance or profile it points at is left untouched.',
            style: AppTextStyle.body
                .of(context)
                .copyWith(color: scheme.onSurfaceVariant, height: 1.45),
          ),
          const SizedBox(height: 20),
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
                child: FilledButton(
                  onPressed: () => Navigator.of(context).pop(true),
                  child: const Text('Remove record'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
