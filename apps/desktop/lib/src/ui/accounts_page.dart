import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/command_panel.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

class AccountsPage extends StatefulWidget {
  const AccountsPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<AccountsPage> createState() => _AccountsPageState();
}

class _AccountEntry {
  const _AccountEntry({
    required this.id,
    required this.provider,
    required this.username,
    required this.offline,
    required this.selected,
    this.expiresAt,
  });

  final String id;
  final String provider;
  final String username;
  final bool offline;
  final bool selected;
  final String? expiresAt;
}

class _ProviderEntry {
  const _ProviderEntry({required this.id, required this.displayName});

  final String id;
  final String displayName;
}

class _AccountsPageState extends State<AccountsPage> {
  final _name = TextEditingController(text: 'Player');
  List<_AccountEntry> _accounts = const [];
  List<_ProviderEntry> _providers = const [];
  Map<String, String> _bindings = const {};
  bool _loading = true;
  int? _seenCommand;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_load);
  }

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final list = await widget.controller.runCommand(['account', 'list']);
    final payload = commandPayload(list);
    final bindings = await widget.controller.runCommand([
      'account',
      'bindings',
    ]);
    if (!mounted) return;
    final bindingsPayload = commandPayload(bindings);
    final accounts = objectList(payload?['accounts'])
        .map(
          (account) => _AccountEntry(
            id: text(account['id']),
            provider: text(account['provider']),
            username: text(account['username']),
            offline: boolean(account['offline']),
            selected: boolean(account['selected']),
            expiresAt: account['expiresAt'] is String
                ? account['expiresAt'] as String
                : null,
          ),
        )
        .toList();
    final providers = [
      for (final provider in objectList(payload?['providers']))
        if (text(provider['id']).isNotEmpty)
          _ProviderEntry(
            id: text(provider['id']),
            displayName: text(provider['displayName']),
          ),
    ];
    setState(() {
      _accounts = accounts;
      _providers = providers;
      _bindings = {
        for (final binding in objectList(bindingsPayload?['bindings']))
          text(binding['consumer']):
              binding['accountId'] is String ? binding['accountId'] as String : 'none',
      };
      _loading = false;
    });
  }

  Future<bool> _change(List<String> argv, {bool start = false}) async {
    if (start) {
      await widget.controller.startCommand(argv, label: 'rl ${argv.join(' ')}');
      return true;
    }
    final result = await widget.controller.runCommand(
      argv,
      reportFailure: true,
    );
    if (result.succeeded) {
      await _load();
      await widget.controller.refresh();
    }
    return result.succeeded;
  }

  Future<void> _createOffline() async {
    final name = _name.text.trim();
    if (name.isEmpty) return;
    await _change(['account', 'login', 'offline', '--name', name]);
  }

  Future<void> _login(String provider) async {
    await _change(['account', 'login', provider], start: true);
  }

  List<String> get _consumers {
    final seen = <String>{};
    for (final game in widget.controller.overview?.games ?? const []) {
      final root = commandRootForGame(game.id);
      if (root.isNotEmpty) seen.add(root);
    }
    return seen.toList()..sort();
  }

  Future<void> _confirmLogout(_AccountEntry account) async {
    final approved = await showSheet<bool>(
      context: context,
      props: SheetProps(backgroundColor: context.colorScheme.surface),
      builder: (context) => _LogoutReview(account: account),
    );
    if (approved == true) {
      await _change(['account', 'logout', account.id]);
    }
  }

  @override
  Widget build(BuildContext context) {
    final marker = widget.controller.lastCommand?.hashCode;
    if (marker != null &&
        marker != _seenCommand &&
        !widget.controller.operationRunning) {
      _seenCommand = marker;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _load();
      });
    }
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
                eyebrow: 'ROOK // ACCOUNTS',
                title: 'Accounts',
                subtitle:
                    'Offline identities and optional online providers. Tokens stay in the '
                    'operating-system vault; this window only sees safe account metadata.',
                trailing: wide
                    ? StatusPill(
                        label: '${_accounts.length} ACCOUNTS',
                        color: scheme.primary,
                        icon: LauncherGlyphs.person,
                      )
                    : null,
              ),
              if (widget.controller.error != null) ...[
                const SizedBox(height: 18),
                ErrorBanner(
                  message: widget.controller.error!,
                  onDismiss: widget.controller.dismissError,
                ),
              ],
              const SizedBox(height: 22),
              _offlineCard(context),
              const SizedBox(height: 14),
              _onlineCard(context),
              const SizedBox(height: 24),
              const SectionHeader(
                title: 'Saved accounts',
                caption:
                    'The selected account is the launcher-wide fallback. A game binding '
                    'overrides it for one ecosystem.',
              ),
              const SizedBox(height: 10),
              if (_loading)
                const LinearProgressIndicator(minHeight: 3)
              else if (_accounts.isEmpty)
                const EmptyState(
                  title: 'No accounts yet',
                  body: 'Create an offline player above, or sign in with an installed provider.',
                  icon: LauncherGlyphs.person,
                )
              else
                for (final account in _accounts) ...[
                  _AccountCard(
                    account: account,
                    bindings: _bindings,
                    consumers: _consumers,
                    busy: widget.controller.operationRunning,
                    onUse: () => _change(['account', 'use', account.id]),
                    onBind: (consumer) => _change([
                      'account',
                      'use',
                      account.id,
                      '--for',
                      consumer,
                    ]),
                    onRefresh: () =>
                        _change(['account', 'refresh', account.id]),
                    onLogout: () => _confirmLogout(account),
                  ),
                  const SizedBox(height: 10),
                ],
              const SizedBox(height: 24),
              const SectionHeader(
                title: 'Per-game bindings',
                caption:
                    'Each ecosystem asks the shared broker for a compatible session. '
                    'Set a different account per game here.',
              ),
              const SizedBox(height: 10),
              _BindingsCard(bindings: _bindings),
              const SizedBox(height: 24),
              CommandFeed(
                controller: widget.controller,
                empty: 'Streamed sign-in instructions and command results appear here.',
              ),
            ],
          ),
        );
      },
    );
  }

  Widget _offlineCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 40,
            height: 40,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.primary.withValues(alpha: 0.12),
              shape: AppShape.md,
            ),
            child: GlyphIcon(
              LauncherGlyphs.person,
              size: 19,
              color: scheme.primary,
            ),
          ),
          const SizedBox(width: 13),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Create an offline player',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
                const SizedBox(height: 3),
                Text(
                  '3-16 ASCII letters, digits or underscores. No password, no network.',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
                const SizedBox(height: 12),
                Row(
                  children: [
                    Expanded(
                      child: TextField(
                        controller: _name,
                        textInputAction: TextInputAction.done,
                        onSubmitted: (_) => _createOffline(),
                        decoration: const InputDecoration(
                          hintText: 'Player name',
                        ),
                      ),
                    ),
                    const SizedBox(width: 10),
                    FilledButton(
                      onPressed: widget.controller.operationRunning
                          ? null
                          : _createOffline,
                      child: const Text('Create'),
                    ),
                  ],
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }

  Widget _onlineCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 40,
            height: 40,
            alignment: Alignment.center,
            decoration: ShapeDecoration(
              color: scheme.secondary.withValues(alpha: 0.12),
              shape: AppShape.md,
            ),
            child: GlyphIcon(
              LauncherGlyphs.checkCircle,
              size: 19,
              color: scheme.secondary,
            ),
          ),
          const SizedBox(width: 13),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Sign in with an online provider',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
                const SizedBox(height: 3),
                Text(
                  'The provider shows a device code in the feed below while it waits. '
                  'Tokens go to the OS credential vault, never to the product database.',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
                ),
                const SizedBox(height: 12),
                if (_providers.isEmpty)
                  Text(
                    'No online account providers are installed.',
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(color: scheme.onSurfaceVariant),
                  )
                else
                  Wrap(
                    spacing: 8,
                    runSpacing: 8,
                    children: [
                      for (var index = 0; index < _providers.length; index++)
                        if (index == 0)
                          FilledButton.icon(
                            onPressed: widget.controller.operationRunning
                                ? null
                                : () => _login(_providers[index].id),
                            icon: GlyphIcon(LauncherGlyphs.person, size: 15),
                            label: Text(
                              _providers[index].displayName.isEmpty
                                  ? _providers[index].id
                                  : _providers[index].displayName,
                            ),
                          )
                        else
                          OutlinedButton.icon(
                            onPressed: widget.controller.operationRunning
                                ? null
                                : () => _login(_providers[index].id),
                            icon: GlyphIcon(LauncherGlyphs.person, size: 15),
                            label: Text(
                              _providers[index].displayName.isEmpty
                                  ? _providers[index].id
                                  : _providers[index].displayName,
                            ),
                          ),
                    ],
                  ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _AccountCard extends StatelessWidget {
  const _AccountCard({
    required this.account,
    required this.bindings,
    required this.consumers,
    required this.busy,
    required this.onUse,
    required this.onBind,
    required this.onRefresh,
    required this.onLogout,
  });

  final _AccountEntry account;
  final Map<String, String> bindings;
  final List<String> consumers;
  final bool busy;
  final VoidCallback onUse;
  final ValueChanged<String> onBind;
  final VoidCallback onRefresh;
  final VoidCallback onLogout;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final bound = [
      for (final entry in bindings.entries)
        if (entry.value == account.id && entry.key != 'default') entry.key,
    ];
    return Card(
      fill: scheme.surfaceContainer,
      radius: 22,
      padding: const EdgeInsets.all(16),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          AccountAvatar(name: account.username, size: 42),
          const SizedBox(width: 13),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(
                      child: Text(
                        account.username,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: AppTextStyle.headline.of(
                          context,
                          emphasized: true,
                        ),
                      ),
                    ),
                    const SizedBox(width: 8),
                    if (account.selected)
                      StatusPill(label: 'DEFAULT', color: scheme.primary),
                    if (bound.isNotEmpty) ...[
                      const SizedBox(width: 6),
                      StatusPill(
                        label: bound.join(', ').toUpperCase(),
                        color: scheme.secondary,
                      ),
                    ],
                  ],
                ),
                const SizedBox(height: 3),
                Text(
                  '${account.provider}${account.offline ? ' · local only' : ''}'
                  '${account.expiresAt == null ? '' : ' · expires ${account.expiresAt}'}',
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant),
                ),
                const SizedBox(height: 10),
                Wrap(
                  spacing: 4,
                  runSpacing: 4,
                  children: [
                    if (!account.selected)
                      TextButton(
                        onPressed: busy ? null : onUse,
                        child: const Text('Make default'),
                      ),
                    for (final consumer in consumers)
                      TextButton(
                        onPressed: busy ? null : () => onBind(consumer),
                        child: Text('Bind $consumer'),
                      ),
                    if (!account.offline)
                      TextButton(
                        onPressed: busy ? null : onRefresh,
                        child: const Text('Refresh'),
                      ),
                    TextButton(
                      onPressed: busy ? null : onLogout,
                      child: const Text('Sign out'),
                    ),
                  ],
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _BindingsCard extends StatelessWidget {
  const _BindingsCard({required this.bindings});

  final Map<String, String> bindings;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    if (bindings.isEmpty) {
      return Text(
        'No per-game binding is set; each game uses the default account.',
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
        children: [
          for (final entry in bindings.entries)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 4),
              child: Row(
                children: [
                  GameMark(gameId: entry.key, size: 30),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Text(
                      entry.key == 'default'
                          ? 'default (launcher-wide)'
                          : entry.key,
                      style: AppTextStyle.footnote.of(
                        context,
                        emphasized: true,
                      ),
                    ),
                  ),
                  Text(
                    entry.value,
                    style: AppTextStyle.caption1
                        .of(context)
                        .copyWith(
                          color: scheme.onSurfaceVariant,
                          fontFamily: 'monospace',
                        ),
                  ),
                ],
              ),
            ),
        ],
      ),
    );
  }
}

class _LogoutReview extends StatelessWidget {
  const _LogoutReview({required this.account});

  final _AccountEntry account;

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
            'Sign out ${account.username}?',
            style: AppTextStyle.title2.of(context, emphasized: true),
          ),
          const SizedBox(height: 8),
          Text(
            'This removes the account and any provider-owned credential. '
            'An offline account only loses its local identity.',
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
                  child: const Text('Sign out'),
                ),
              ),
            ],
          ),
        ],
      ),
    );
  }
}
