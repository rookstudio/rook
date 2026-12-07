import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/state/command_data.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// One netplay session reported by `rl party status`.
class _NetplaySession {
  const _NetplaySession({
    required this.sessionId,
    required this.role,
    required this.gameId,
    required this.operationId,
    required this.code,
    required this.address,
    required this.port,
    required this.udpPort,
    required this.expiresAt,
    required this.status,
    required this.error,
    required this.rttMs,
    required this.path,
    required this.relay,
    required this.sentBytes,
    required this.receivedBytes,
    required this.lostPackets,
    required this.connections,
    required this.telemetryAt,
  });

  factory _NetplaySession.fromJson(Map<String, dynamic> json) => _NetplaySession(
    sessionId: text(json['sessionId']),
    role: text(json['role']),
    gameId: text(json['gameId']),
    operationId: text(json['operationId']),
    code: text(json['code']),
    address: text(json['address']),
    port: json['port'] is num ? (json['port'] as num).toInt() : 0,
    udpPort: json['udpPort'] is num ? (json['udpPort'] as num).toInt() : null,
    expiresAt: text(json['expiresAt']),
    status: text(json['status']),
    error: text(json['error']),
    rttMs: _number(json['rttMs']),
    path: text(json['path']),
    relay: text(json['relay']),
    sentBytes: _number(json['sentBytes']),
    receivedBytes: _number(json['receivedBytes']),
    lostPackets: _number(json['lostPackets']),
    connections: _number(json['connections']),
    telemetryAt: text(json['telemetryAt']),
  );

  static int? _number(Object? value) =>
      value is num ? value.toInt() : int.tryParse(value is String ? value : '');

  final String sessionId;
  final String role;
  final String gameId;
  final String operationId;
  final String code;
  final String address;
  final int port;
  final int? udpPort;
  final String expiresAt;
  final String status;
  final String error;
  final int? rttMs;
  final String path;
  final String relay;
  final int? sentBytes;
  final int? receivedBytes;
  final int? lostPackets;
  final int? connections;
  final String telemetryAt;

  bool get running => status == 'running';
  String get endpoint => code.isNotEmpty ? code : address;

  /// A single compact line for the session row; missing fields are omitted so an older
  /// daemon payload still renders the plain session row.
  String get telemetry {
    final parts = <String>[
      if (path.isNotEmpty) path,
      if (rttMs != null) '$rttMs ms',
      if (connections != null)
        connections == 1 ? '1 peer' : '$connections peers',
    ];
    final sent = sentBytes == null ? null : _bytes(sentBytes!);
    final received = receivedBytes == null ? null : _bytes(receivedBytes!);
    if (sent != null && received != null) {
      parts.add('$sent ↑ / $received ↓');
    } else if (sent != null) {
      parts.add('$sent ↑');
    } else if (received != null) {
      parts.add('$received ↓');
    }
    if (lostPackets != null) parts.add('$lostPackets lost');
    return parts.join(' · ');
  }

  /// Relay and sample time are detail, not headline: they stay out of the compact line.
  String get telemetryDetail => [
    if (relay.isNotEmpty) relay,
    if (telemetryAt.isNotEmpty) 'sampled $telemetryAt',
  ].join(' · ');

  static String _bytes(int value) {
    if (value < 1024) return '$value B';
    const units = ['KB', 'MB', 'GB', 'TB'];
    var size = value / 1024;
    var unit = 0;
    while (size >= 1024 && unit < units.length - 1) {
      size /= 1024;
      unit++;
    }
    return '${size.toStringAsFixed(size >= 100 ? 0 : 1)} ${units[unit]}';
  }
}

/// The desktop Play together surface. It is deliberately command-catalog-only: host, join,
/// status and leave are the same product commands the CLI exposes, so a future adapter or
/// transport is visible here without adding a second desktop RPC.
class PartyPage extends StatefulWidget {
  const PartyPage({super.key, required this.controller});

  final LauncherController controller;

  @override
  State<PartyPage> createState() => _PartyPageState();
}

class _PartyPageState extends State<PartyPage> {
  final _hostGame = TextEditingController(text: 'minecraft');
  final _hostPort = TextEditingController();
  final _hostUdp = TextEditingController();
  final _hostTtl = TextEditingController(text: '7200');
  final _code = TextEditingController();
  final _joinPort = TextEditingController();
  final _joinUdp = TextEditingController();
  final _joinTtl = TextEditingController(text: '7200');

  List<_NetplaySession> _sessions = const [];
  bool _loading = true;
  bool _busy = false;
  bool _launch = false;
  String? _error;
  String? _notice;
  String? _actionCode;
  String? _actionAddress;

  bool get _locked => _busy || widget.controller.operationRunning;

  @override
  void initState() {
    super.initState();
    Future<void>.microtask(_refresh);
  }

  @override
  void dispose() {
    _hostGame.dispose();
    _hostPort.dispose();
    _hostUdp.dispose();
    _hostTtl.dispose();
    _code.dispose();
    _joinPort.dispose();
    _joinUdp.dispose();
    _joinTtl.dispose();
    super.dispose();
  }

  Future<void> _refresh() async {
    if (!mounted) return;
    final result = await widget.controller.runCommand(['party', 'status']);
    if (!mounted) return;
    setState(() {
      _loading = false;
      if (result.succeeded) {
        final payload = commandPayload(result);
        _sessions = [
          for (final item in objectList(payload?['sessions']))
            _NetplaySession.fromJson(item),
        ];
        _error = null;
      } else {
        _error = result.error.isEmpty
            ? 'The netplay module is not available in this profile.'
            : result.error;
      }
    });
  }

  Future<void> _host() async {
    if (_locked) return;
    final game = _hostGame.text.trim();
    if (game.isEmpty) {
      setState(() => _error = 'Choose a game id before hosting.');
      return;
    }
    final argv = <String>['party', 'host'];
    final port = int.tryParse(_hostPort.text.trim());
    if (port != null && port > 0) argv.add('$port');
    argv.addAll(['--game', game, '--ttl', _ttl(_hostTtl)]);
    final udp = int.tryParse(_hostUdp.text.trim());
    if (udp != null && udp > 0) argv.addAll(['--udp-port', '$udp']);
    argv.addAll(['--background', '--yes']);
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
      _actionCode = null;
      _actionAddress = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    final fields = fieldMap(result.fields);
    setState(() {
      _busy = false;
      if (!result.succeeded) {
        _error = result.error.isEmpty ? 'The daemon refused the session.' : result.error;
        return;
      }
      _actionCode = fields['Code'];
      _actionAddress = fields['Address'];
      _notice = _actionCode == null
          ? 'Session started in the daemon.'
          : 'Invite created; copy the code below.';
    });
    await _refresh();
  }

  Future<void> _join() async {
    if (_locked) return;
    final code = _code.text.trim();
    if (code.isEmpty) {
      setState(() => _error = 'Paste an RLPARTY1 invite first.');
      return;
    }
    final argv = <String>[
      'party',
      'join',
      code,
      '--local-port',
      _port(_joinPort),
      '--udp-local-port',
      _port(_joinUdp),
      '--ttl',
      _ttl(_joinTtl),
      '--background',
      '--yes',
    ];
    if (_launch) argv.add('--launch');
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
      _actionCode = null;
      _actionAddress = null;
    });
    final result = await widget.controller.runCommand(argv);
    if (!mounted) return;
    final fields = fieldMap(result.fields);
    setState(() {
      _busy = false;
      if (!result.succeeded) {
        _error = result.error.isEmpty ? 'The daemon refused the join.' : result.error;
        return;
      }
      _actionAddress = fields['Address'];
      _notice = _launch
          ? 'Join started; the game adapter owns the client launch.'
          : 'Join started; enter the address below in the game.';
    });
    await _refresh();
  }

  Future<void> _leave(_NetplaySession session) async {
    if (_locked) return;
    setState(() {
      _busy = true;
      _error = null;
      _notice = null;
    });
    final result = await widget.controller.runCommand([
      'party',
      'leave',
      session.sessionId,
    ]);
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (!result.succeeded) {
        _error = result.error.isEmpty ? 'The session could not be stopped.' : result.error;
      } else {
        _notice = 'Stopped ${session.sessionId}.';
      }
    });
    await _refresh();
  }

  Future<void> _copy(String value, String label) async {
    if (value.isEmpty) return;
    await Clipboard.setData(ClipboardData(text: value));
    if (!mounted) return;
    setState(() => _notice = '$label copied to the clipboard.');
  }

  static String _port(TextEditingController value) {
    final parsed = int.tryParse(value.text.trim());
    return parsed == null || parsed < 0 ? '0' : '$parsed';
  }

  static String _ttl(TextEditingController value) {
    final parsed = int.tryParse(value.text.trim());
    return parsed == null || parsed < 60 ? '7200' : '$parsed';
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final error = _error ?? widget.controller.error;
    return LayoutBuilder(
      builder: (context, constraints) {
        final wide = constraints.maxWidth >= 1080;
        return SingleChildScrollView(
          padding: EdgeInsets.fromLTRB(wide ? 34 : 20, 22, wide ? 34 : 20, 30),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              PageIntro(
                eyebrow: 'ROOK // PLAY TOGETHER',
                title: 'Play together',
                subtitle:
                    'Host one game port through the iroh tunnel, or join a code. '
                    'The launcher owns the session in the background daemon; the invite '
                    'stays valid until you leave or the TTL expires.',
                trailing: wide
                    ? StatusPill(
                        label: '${_sessions.where((s) => s.running).length} RUNNING',
                        color: scheme.primary,
                        icon: LauncherGlyphs.gamepad,
                      )
                    : null,
              ),
              if (error != null) ...[
                const SizedBox(height: 16),
                ErrorBanner(
                  message: error,
                  onDismiss: () => setState(() => _error = null),
                ),
              ],
              if (_notice != null) ...[
                const SizedBox(height: 12),
                Card(
                  fill: scheme.surfaceContainer,
                  radius: 18,
                  padding: const EdgeInsets.all(14),
                  child: Row(
                    children: [
                      GlyphIcon(LauncherGlyphs.info, size: 16),
                      const SizedBox(width: 10),
                      Expanded(child: Text(_notice!)),
                    ],
                  ),
                ),
              ],
              if (_actionCode != null || _actionAddress != null) ...[
                const SizedBox(height: 12),
                _resultCard(context),
              ],
              const SizedBox(height: 20),
              if (wide)
                Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Expanded(child: _hostCard(context)),
                    const SizedBox(width: 18),
                    Expanded(child: _joinCard(context)),
                  ],
                )
              else ...[
                _hostCard(context),
                const SizedBox(height: 18),
                _joinCard(context),
              ],
              const SizedBox(height: 22),
              _sessionsCard(context),
            ],
          ),
        );
      },
    );
  }

  Widget _resultCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainerHigh,
      radius: 20,
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const SectionHeader(title: 'Session ready'),
          if (_actionCode != null) ...[
            const SizedBox(height: 10),
            _endpointRow(context, 'Invite', _actionCode!, 'Invite'),
          ],
          if (_actionAddress != null) ...[
            const SizedBox(height: 10),
            _endpointRow(context, 'Local address', _actionAddress!, 'Address'),
          ],
        ],
      ),
    );
  }

  Widget _hostCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Host a game',
            caption:
                'Omit the port to let an installed adapter discover a running LAN world.',
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _hostGame,
            decoration: const InputDecoration(
              hintText: 'Game id (minecraft)',
            ),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _hostPort,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(
                    hintText: 'TCP port (auto)',
                  ),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: TextField(
                  controller: _hostUdp,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(
                    hintText: 'UDP port (none)',
                  ),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: TextField(
                  controller: _hostTtl,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(hintText: 'TTL (s)'),
                ),
              ),
            ],
          ),
          const SizedBox(height: 14),
          FilledButton.icon(
            onPressed: _locked ? null : _host,
            icon: const GlyphIcon(LauncherGlyphs.gamepad, size: 16),
            label: Text(_busy ? 'Starting…' : 'Host in daemon'),
          ),
        ],
      ),
    );
  }

  Widget _joinCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Join a session',
            caption:
                'The code is the capability. The daemon binds a local proxy and, with '
                'launch, asks the game adapter to open the client.',
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _code,
            minLines: 2,
            maxLines: 4,
            decoration: const InputDecoration(hintText: 'RLPARTY1:…'),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _joinPort,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(
                    hintText: 'TCP port (auto)',
                  ),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: TextField(
                  controller: _joinUdp,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(
                    hintText: 'UDP port (auto)',
                  ),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: TextField(
                  controller: _joinTtl,
                  keyboardType: TextInputType.number,
                  decoration: const InputDecoration(hintText: 'TTL (s)'),
                ),
              ),
            ],
          ),
          Switch(
            value: _launch,
            onChanged: _locked ? null : (value) => setState(() => _launch = value),
          ),
          const Text('Launch the game adapter automatically'),
          const SizedBox(height: 8),
          FilledButton.icon(
            onPressed: _locked ? null : _join,
            icon: const GlyphIcon(LauncherGlyphs.play, size: 16),
            label: Text(_busy ? 'Starting…' : 'Join in daemon'),
          ),
        ],
      ),
    );
  }

  Widget _sessionsCard(BuildContext context) {
    final scheme = context.colorScheme;
    return Card(
      fill: scheme.surfaceContainer,
      radius: 24,
      padding: const EdgeInsets.all(18),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SectionHeader(
            title: 'Sessions',
            caption:
                'Records are local hints; status comes from the daemon operation list.',
            trailing: TextButton.icon(
              onPressed: _locked ? null : _refresh,
              icon: const GlyphIcon(LauncherGlyphs.refresh, size: 15),
              label: const Text('Refresh'),
            ),
          ),
          const SizedBox(height: 8),
          if (_loading)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 18),
              child: Text('Reading session records…'),
            )
          else if (_sessions.isEmpty)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 18),
              child: Text('No netplay sessions are remembered.'),
            )
          else
            for (final session in _sessions) ...[
              _SessionRow(
                session: session,
                onLeave: () => _leave(session),
                onCopy: () => _copy(session.endpoint, 'Endpoint'),
              ),
              if (session != _sessions.last) const SizedBox(height: 10),
            ],
        ],
      ),
    );
  }

  Widget _endpointRow(
    BuildContext context,
    String label,
    String value,
    String copyLabel,
  ) {
    final scheme = context.colorScheme;
    return Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SizedBox(
          width: 104,
          child: Text(
            label,
            style: AppTextStyle.caption1.of(context).copyWith(
              color: scheme.onSurfaceVariant,
            ),
          ),
        ),
        Expanded(
          child: Text(
            value,
            style: AppTextStyle.caption1.of(context).copyWith(
              color: scheme.primary,
              fontFamily: 'monospace',
            ),
          ),
        ),
        IconButton(
          tooltip: 'Copy $copyLabel',
          onPressed: () => _copy(value, copyLabel),
          icon: const GlyphIcon(LauncherGlyphs.library, size: 15),
        ),
      ],
    );
  }
}

class _SessionRow extends StatelessWidget {
  const _SessionRow({
    required this.session,
    required this.onLeave,
    required this.onCopy,
  });

  final _NetplaySession session;
  final VoidCallback onLeave;
  final VoidCallback onCopy;

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final endpoint = session.endpoint;
    return Container(
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: scheme.surfaceContainerHigh,
        borderRadius: BorderRadius.circular(18),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(
                  '${session.role} · ${session.gameId}',
                  style: AppTextStyle.headline.of(context, emphasized: true),
                ),
              ),
              StatusPill(
                label: session.status.toUpperCase(),
                color: session.running ? scheme.primary : scheme.outline,
              ),
            ],
          ),
          const SizedBox(height: 6),
          Text(
            '${session.sessionId}  ·  ${session.operationId}',
            style: AppTextStyle.caption1.of(context).copyWith(
              color: scheme.onSurfaceVariant,
            ),
          ),
          if (session.telemetry.isNotEmpty) ...[
            const SizedBox(height: 4),
            Tooltip(
              message: session.telemetryDetail.isEmpty
                  ? session.telemetry
                  : session.telemetryDetail,
              child: Text(
                session.telemetry,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: AppTextStyle.caption1.of(context).copyWith(
                  color: scheme.onSurfaceVariant,
                  fontFamily: 'monospace',
                ),
              ),
            ),
          ],
          if (endpoint.isNotEmpty) ...[
            const SizedBox(height: 8),
            Text(
              endpoint,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: AppTextStyle.caption1.of(context).copyWith(
                color: scheme.primary,
                fontFamily: 'monospace',
              ),
            ),
          ],
          if (session.error.isNotEmpty) ...[
            const SizedBox(height: 6),
            Text(
              session.error,
              style: AppTextStyle.caption1.of(context).copyWith(color: scheme.error),
            ),
          ],
          const SizedBox(height: 8),
          Row(
            children: [
              if (endpoint.isNotEmpty)
                TextButton.icon(
                  onPressed: onCopy,
                  icon: const GlyphIcon(LauncherGlyphs.library, size: 14),
                  label: const Text('Copy'),
                ),
              const Spacer(),
              if (session.running)
                TextButton.icon(
                  onPressed: onLeave,
                  icon: const GlyphIcon(LauncherGlyphs.trash, size: 14),
                  label: const Text('Leave'),
                ),
            ],
          ),
        ],
      ),
    );
  }
}
