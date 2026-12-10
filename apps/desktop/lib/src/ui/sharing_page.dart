import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';
import 'package:rook_desktop/src/ui/path_picker.dart';

/// One durable share record as the profile list renders it.
class _ShareProfile {
  const _ShareProfile({
    required this.id,
    required this.name,
    required this.gameName,
    required this.revision,
    required this.revisionId,
    required this.role,
    required this.policy,
    required this.autoApply,
    required this.localTarget,
    required this.feed,
    required this.sourceKind,
    required this.approximateBytes,
    required this.description,
    required this.lastError,
    required this.publishedPath,
    required this.history,
  });

  factory _ShareProfile.fromJson(Map<String, dynamic> json) => _ShareProfile(
    id: text(json['profileId']),
    name: text(json['name']).isEmpty
        ? text(json['profileName'])
        : text(json['name']),
    gameName: text(json['gameName']),
    revision: integer(json['revision']),
    revisionId: text(json['revisionId']),
    role: text(json['role']),
    policy: text(json['policy']),
    autoApply: boolean(json['autoApply']),
    localTarget: text(json['localTarget']),
    feed: text(json['feed']),
    sourceKind: text(json['sourceKind']),
    approximateBytes: integer(json['approximateBytes']),
    description: text(json['description']),
    lastError: text(json['lastError']),
    publishedPath: text(json['publishedPath']),
    history: [
      for (final item in objectList(json['history']))
        _ShareRevision(
          revision: integer(item['revision']),
          revisionId: text(item['revisionId']),
          hasSnapshot: boolean(item['hasSnapshot']),
        ),
    ],
  );

  final String id;
  final String name;
  final String gameName;
  final int revision;
  final String revisionId;
  final String role;
  final String policy;
  final bool autoApply;
  final String localTarget;
  final String feed;
  final String sourceKind;
  final int approximateBytes;
  final String description;
  final String lastError;
  final String publishedPath;
  final List<_ShareRevision> history;

  String get reference => name.isNotEmpty ? name : id;
  bool get owned =>
      role.toLowerCase() == 'owner' || role.toLowerCase() == 'owned';

  _ShareRevision? get previousRevision {
    for (var index = history.length - 1; index >= 0; index--) {
      final entry = history[index];
      if (entry.hasSnapshot && entry.revisionId != revisionId) return entry;
    }
    return null;
  }
}

class _ShareRevision {
  const _ShareRevision({
    required this.revision,
    required this.revisionId,
    required this.hasSnapshot,
  });

  final int revision;
  final String revisionId;
  final bool hasSnapshot;
}

class _ShareTarget {
  const _ShareTarget({
    required this.gameId,
    required this.gameName,
    required this.id,
    required this.name,
    required this.version,
    required this.detail,
    required this.contentCount,
  });

  factory _ShareTarget.fromJson(Map<String, dynamic> json) => _ShareTarget(
    gameId: text(json['gameId']),
    gameName: text(json['gameName']),
    id: text(json['id']),
    name: text(json['name']),
    version: text(json['version']),
    detail: text(json['detail']),
    contentCount: integer(json['contentCount']),
  );

  final String gameId;
  final String gameName;
  final String id;
  final String name;
  final String version;
  final String detail;
  final int contentCount;

  String get label => version.isEmpty ? name : '$name · $version';
}

class _ShareSource {
  const _ShareSource({
    required this.kind,
    required this.prefix,
    required this.purpose,
  });

  final String kind;
  final String prefix;
  final String purpose;
}

class _ShareFile {
  const _ShareFile({
    required this.id,
    required this.change,
    required this.name,
    required this.version,
    required this.size,
    required this.required,
    required this.trusted,
    required this.reason,
  });

  factory _ShareFile.fromJson(Map<String, dynamic> json) => _ShareFile(
    id: text(json['id']),
    change: text(json['change']),
    name: text(json['name']),
    version: text(json['version']),
    size: integer(json['size']),
    required: boolean(json['required']),
    trusted: boolean(json['trusted']),
    reason: text(json['reason']),
  );

  final String id;
  final String change;
  final String name;
  final String version;
  final int size;
  final bool required;
  final bool trusted;
  final String reason;
}

class _SharePreview {
  const _SharePreview({
    required this.name,
    required this.gameName,
    required this.revision,
    required this.canApply,
    required this.summary,
    required this.steps,
    required this.sources,
    required this.downloadBytes,
    required this.conflicts,
    required this.warnings,
    required this.sourceKind,
    required this.feed,
    required this.planId,
    required this.files,
  });

  factory _SharePreview.fromJson(Map<String, dynamic> json) => _SharePreview(
    name: text(json['name']),
    gameName: text(json['gameName']),
    revision: integer(json['revision']),
    canApply: boolean(json['canApply']),
    summary: text(json['summary']),
    steps: _strings(json['steps']),
    sources: [
      for (final source in objectList(json['sources']))
        _ShareSource(
          kind: text(source['kind']),
          prefix: text(source['prefix']),
          purpose: text(source['purpose']),
        ),
    ],
    downloadBytes: integer(json['downloadBytes']),
    conflicts: _strings(json['conflicts']),
    warnings: _strings(json['warnings']),
    sourceKind: text(json['sourceKind']),
    feed: text(json['feed']),
    planId: text(json['planId']),
    files: [
      for (final file in objectList(json['files'])) _ShareFile.fromJson(file),
    ],
  );

  final String name;
  final String gameName;
  final int revision;
  final bool canApply;
  final String summary;
  final List<String> steps;
  final List<_ShareSource> sources;
  final int downloadBytes;
  final List<String> conflicts;
  final List<String> warnings;
  final String sourceKind;
  final String feed;
  final String planId;
  final List<_ShareFile> files;
}

class _SyncItem {
  const _SyncItem({
    required this.name,
    required this.status,
    required this.revision,
    required this.detail,
  });

  final String name;
  final String status;
  final int revision;
  final String detail;
}

List<String> _strings(Object? value) => [
  for (final item in value is List ? value : const [])
    if (item != null) item.toString(),
];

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

  List<_ShareProfile> _profiles = const [];
  List<_ShareTarget> _targets = const [];
  List<String> _targetErrors = const [];
  List<_SyncItem> _sync = const [];
  _ShareTarget? _target;
  _SharePreview? _preview;
  String? _previewedCode;
  final Set<String> _skipped = {};
  bool _follow = false;
  String? _previewError;
  String? _listError;
  String? _actionMessage;
  Map<String, dynamic>? _createdProfile;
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
    final payload = commandPayload(result);
    setState(() {
      if (result.succeeded) {
        _profiles = [
          for (final profile in objectList(payload?['profiles']))
            _ShareProfile.fromJson(profile),
        ];
        _listError = null;
      } else {
        _listError = result.error.isEmpty
            ? 'The launcher core refused to list shared profiles.'
            : result.error;
      }
      _loading = false;
    });
  }

  Future<void> _loadTargets() async {
    final result = await widget.controller.runCommand(['share', 'targets']);
    if (!mounted) return;
    final payload = commandPayload(result);
    setState(() {
      if (result.succeeded) {
        _targets = [
          for (final target in objectList(payload?['targets']))
            _ShareTarget.fromJson(target),
        ];
        _targetErrors = _strings(payload?['errors']);
        _target ??= _targets.isEmpty ? null : _targets.first;
      } else {
        _targetErrors = [
          result.error.isEmpty
              ? 'The launcher core could not list local targets.'
              : result.error,
        ];
      }
    });
  }

  Future<void> _checkFeeds() async {
    final result = await widget.controller.runCommand([
      'share',
      'sync',
      '--check',
    ]);
    if (!mounted) return;
    final payload = commandPayload(result);
    if (!result.succeeded) return;
    setState(() {
      _sync = [
        for (final item in objectList(payload?['items']))
          _SyncItem(
            name: text(item['name']),
            status: text(item['status']),
            revision: integer(item['revision']),
            detail: text(item['detail']),
          ),
      ];
    });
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

  Future<void> _copyCode(_ShareProfile profile) async {
    setState(() => _busy = true);
    final result = await widget.controller.runCommand([
      'share',
      'code',
      profile.reference,
    ]);
    final payload = commandPayload(result);
    final code = text(payload?['code']);
    if (!mounted) return;
    if (result.succeeded && code.isNotEmpty) {
      await Clipboard.setData(ClipboardData(text: code));
      if (!mounted) return;
      setState(() {
        _busy = false;
        _actionMessage = 'Code for ${profile.name} copied to the clipboard.';
      });
    } else {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core could not produce a code.'
            : result.error;
      });
    }
  }

  Future<void> _publish(_ShareProfile profile) async {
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
    final payload = commandPayload(result);
    final profileJson = payload?['profile'];
    final revision = profileJson is Map<String, dynamic>
        ? integer(profileJson['revision'])
        : profile.revision;
    final refreshed = boolean(payload?['refreshed']);
    setState(() {
      _busy = false;
      _actionMessage = result.succeeded
          ? 'Published ${profile.name} to ${text(payload?['path'], destination.trim())} '
                '(revision $revision${refreshed ? ', refreshed from the local target' : ''}).'
          : (result.error.isEmpty
                ? 'The launcher core refused to publish ${profile.name}.'
                : result.error);
    });
    if (result.succeeded) await _loadList();
  }

  Future<void> _checkUpdate(_ShareProfile profile) async {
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
    final payload = commandPayload(result);
    final status = text(payload?['status']);
    final remote = integer(payload?['remoteRevision']);
    if (!result.succeeded) {
      setState(() {
        _busy = false;
        _actionMessage = result.error.isEmpty
            ? 'The launcher core could not check ${profile.name}.'
            : result.error;
      });
      return;
    }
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
              'Revision $remote is available for ${profile.name}; not applied.';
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
          ? '${profile.name}: ${_statusLabel(status)} (revision $remote).'
          : '${profile.name}: ${_statusLabel(status)}.';
    });
  }

  Future<void> _setAutoApply(_ShareProfile profile, bool enabled) async {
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
                ? 'Auto-apply is on for ${profile.name}; newer revisions can be applied '
                      'by the background check.'
                : 'Auto-apply is off for ${profile.name}; the background check will only '
                      'report newer revisions.'
          : (result.error.isEmpty
                ? 'The launcher core refused the policy change for ${profile.name}.'
                : result.error);
    });
    if (result.succeeded) await _loadList();
  }

  Future<void> _rollback(_ShareProfile profile) async {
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
    final payload = commandPayload(result);
    final toRevision = integer(payload?['toRevision'], target.revision);
    setState(() {
      _busy = false;
      _actionMessage = result.succeeded
          ? 'Rolled ${profile.name} back to revision $toRevision. Auto-apply is off; '
                'the next check will only report newer revisions.'
          : (result.error.isEmpty
                ? 'The launcher core refused to roll back ${profile.name}.'
                : result.error);
    });
    if (result.succeeded) await _loadList();
  }

  Future<void> _remove(_ShareProfile profile) async {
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
          ? 'Forgot the local share record for ${profile.name}.'
          : (removed.error.isEmpty
                ? 'The launcher core refused to remove ${profile.name}.'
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
    final payload = commandPayload(result);
    setState(() {
      _previewing = false;
      if (result.succeeded && payload != null) {
        final preview = _SharePreview.fromJson(payload);
        _preview = preview;
        _skipped.removeWhere(
          (id) => !preview.files.any((file) => file.id == id && !file.required),
        );
        _previewedCode = value;
        _follow = false;
      } else {
        _preview = null;
        _previewedCode = null;
        _skipped.clear();
        _follow = false;
        _previewError = result.error.isEmpty
            ? 'The launcher core could not preview this profile.'
            : result.error;
      }
    });
  }

  void _toggleFile(_ShareFile file, bool included) {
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
    if (_follow && !_isBareCode(value)) {
      argv.add('--follow');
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
    final payload = commandPayload(result);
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
    final profileName = text(payload?['name']);
    String? code;
    if (profileName.isNotEmpty) {
      final codeResult = await widget.controller.runCommand([
        'share',
        'code',
        profileName,
      ]);
      code = text(commandPayload(codeResult)?['code']);
      if (code.isEmpty) code = null;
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
        if (_sync.isNotEmpty) ...[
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
          for (final item in _sync)
            Padding(
              padding: const EdgeInsets.only(bottom: 5),
              child: Row(
                children: [
                  Expanded(
                    child: Text(
                      item.name.isEmpty ? item.detail : item.name,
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
            if (preview.feed.isNotEmpty) ...[
              const SizedBox(height: 10),
              Row(
                children: [
                  Expanded(
                    child: Text(
                      'Keep this build updated. The launcher will check the '
                      'folder or URL while it runs and apply newer revisions '
                      'under the consent you grant now.',
                      style: AppTextStyle.caption2
                          .of(context)
                          .copyWith(color: scheme.onSurfaceVariant),
                    ),
                  ),
                  Switch(
                    value: _follow,
                    onChanged: _locked
                        ? null
                        : (value) => setState(() => _follow = value),
                  ),
                ],
              ),
            ],
          ],
        ],
      ),
    );
  }

  Widget _previewBody(BuildContext context, _SharePreview preview) {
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

  Widget _fileReview(BuildContext context, _SharePreview preview) {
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

  Widget _fileRow(BuildContext context, _ShareFile file) {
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
      if (file.version.isNotEmpty) file.version,
      if (file.size > 0) formatBytes(file.size),
      if (file.required) 'required',
      file.trusted ? 'hash verified' : 'unverified',
      if (file.reason.isNotEmpty) file.reason,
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
                  'Created ${text(profile['name'], 'profile')}',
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
    final payload = widget.controller.lastCommandPayload;
    if (payload == null || !payload.containsKey('applied')) {
      return const SizedBox.shrink();
    }
    final applied = _strings(payload['applied']);
    final warnings = _strings(payload['warnings']);
    final updated = boolean(payload['updated']);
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

  final _ShareProfile profile;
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
    final tone = profile.lastError.isEmpty ? scheme.primary : scheme.error;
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
                      profile.name.isEmpty ? profile.id : profile.name,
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
          if (profile.description.isNotEmpty) ...[
            const SizedBox(height: 8),
            Text(
              profile.description,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.footnote.of(context),
            ),
          ],
          const SizedBox(height: 10),
          _fact(context, 'Target', profile.localTarget, fallback: 'none'),
          _fact(context, 'Feed', profile.feed, fallback: 'not following'),
          if (profile.publishedPath.isNotEmpty)
            _fact(context, 'Published', profile.publishedPath),
          if (profile.approximateBytes > 0)
            _fact(context, 'Content', formatBytes(profile.approximateBytes)),
          if (profile.lastError.isNotEmpty)
            Text(
              profile.lastError,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.caption1
                  .of(context)
                  .copyWith(color: scheme.error),
            ),
          if (!profile.owned && profile.feed.isNotEmpty) ...[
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
                onPressed: busy || profile.owned || profile.feed.isEmpty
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

  final List<_ShareTarget> targets;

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

  final _ShareProfile profile;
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
            'Update ${profile.name}?',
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

  final _ShareProfile profile;
  final _ShareRevision target;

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
            'Roll back ${profile.name}?',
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

  final _ShareProfile profile;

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
            'Forget ${profile.name}?',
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
