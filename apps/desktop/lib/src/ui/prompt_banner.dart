import 'package:flutter/widgets.dart';
import 'package:prism_ui/icons/icons.dart';
import 'package:prism_ui/prism_ui.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';
import 'package:rook_desktop/src/state/launcher_controller.dart';
import 'package:rook_desktop/src/ui/components.dart';
import 'package:rook_desktop/src/ui/launcher_glyphs.dart';

/// A command's question, rendered above every launcher section. It is created
/// with a key per prompt id, so a new question never reuses the previous
/// keyboard focus or text.
class PromptBanner extends StatefulWidget {
  const PromptBanner({
    super.key,
    required this.controller,
    required this.prompt,
  });

  final LauncherController controller;
  final PromptRequest prompt;

  @override
  State<PromptBanner> createState() => _PromptBannerState();
}

class _PromptBannerState extends State<PromptBanner> {
  late final TextEditingController _text;
  var _busy = false;
  String? _failure;

  @override
  void initState() {
    super.initState();
    _text = TextEditingController(text: widget.prompt.defaultText);
  }

  @override
  void dispose() {
    _text.dispose();
    super.dispose();
  }

  Future<void> _answer({
    bool? confirmed,
    String? text,
    int? selectedIndex,
  }) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _failure = null;
    });
    final accepted = await widget.controller.answerPrompt(
      confirmed: confirmed,
      text: text,
      selectedIndex: selectedIndex,
    );
    if (!mounted) return;
    setState(() {
      _busy = false;
      if (!accepted) {
        _failure = 'The command is no longer waiting for this answer.';
      }
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final prompt = widget.prompt;
    return Padding(
      padding: const EdgeInsets.fromLTRB(20, 0, 20, 12),
      child: Card(
        fill: scheme.tertiary.withValues(alpha: 0.10),
        radius: 22,
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Row(
              children: [
                GlyphIcon(
                  LauncherGlyphs.info,
                  size: 18,
                  color: scheme.tertiary,
                ),
                const SizedBox(width: 9),
                Expanded(
                  child: Text(
                    prompt.kind == 'show'
                        ? 'Input required'
                        : 'Waiting for input',
                    style: AppTextStyle.subheadline.of(
                      context,
                      emphasized: true,
                    ),
                  ),
                ),
                StatusPill(label: 'PROMPT', color: scheme.tertiary),
              ],
            ),
            const SizedBox(height: 10),
            if (prompt.kind == 'show') ...[
              if (prompt.label.isNotEmpty)
                Text(prompt.label, style: AppTextStyle.caption1.of(context)),
              if (prompt.label.isNotEmpty) const SizedBox(height: 6),
              for (final line in prompt.lines)
                SelectableText(
                  line,
                  style: AppTextStyle.caption1
                      .of(context)
                      .copyWith(color: scheme.onSurfaceVariant, height: 1.4),
                ),
              const SizedBox(height: 10),
              Align(
                alignment: Alignment.centerRight,
                child: FilledButton(
                  onPressed: () => widget.controller.dismissPrompt(),
                  child: const Text('Dismiss'),
                ),
              ),
            ] else if (prompt.kind == 'confirm') ...[
              Text(prompt.label, style: AppTextStyle.body.of(context)),
              const SizedBox(height: 10),
              Row(
                mainAxisAlignment: MainAxisAlignment.end,
                children: [
                  TextButton(
                    onPressed: _busy ? null : () => _answer(confirmed: false),
                    child: const Text('No'),
                  ),
                  const SizedBox(width: 8),
                  FilledButton(
                    onPressed: _busy ? null : () => _answer(confirmed: true),
                    child: const Text('Yes'),
                  ),
                ],
              ),
            ] else if (prompt.kind == 'ask' || prompt.kind == 'secret') ...[
              Text(prompt.label, style: AppTextStyle.body.of(context)),
              const SizedBox(height: 8),
              TextField(
                controller: _text,
                enabled: !_busy,
                obscureText: prompt.kind == 'secret',
                autocorrect: prompt.kind != 'secret',
                enableSuggestions: prompt.kind != 'secret',
                onSubmitted: (_) => _answer(text: _text.text),
                decoration: InputDecoration(
                  hintText: prompt.kind == 'secret'
                      ? 'Enter secret value'
                      : prompt.defaultText.isEmpty
                      ? 'Type an answer'
                      : prompt.defaultText,
                ),
              ),
              const SizedBox(height: 10),
              Align(
                alignment: Alignment.centerRight,
                child: FilledButton(
                  onPressed: _busy ? null : () => _answer(text: _text.text),
                  child: const Text('Submit'),
                ),
              ),
            ] else if (prompt.kind == 'select') ...[
              Text(prompt.label, style: AppTextStyle.body.of(context)),
              const SizedBox(height: 8),
              for (final (index, option) in prompt.options.indexed) ...[
                OutlinedButton(
                  onPressed: _busy ? null : () => _answer(selectedIndex: index),
                  child: Align(
                    alignment: Alignment.centerLeft,
                    child: Text(
                      index == prompt.defaultIndex
                          ? '$option · recommended'
                          : option,
                    ),
                  ),
                ),
                const SizedBox(height: 6),
              ],
              Align(
                alignment: Alignment.centerRight,
                child: TextButton(
                  onPressed: _busy ? null : () => _answer(),
                  child: const Text('Cancel'),
                ),
              ),
            ] else ...[
              Text(
                'This command requested an input kind the shell does not know: '
                '${prompt.kind}',
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.error),
              ),
            ],
            if (_failure != null) ...[
              const SizedBox(height: 6),
              Text(
                _failure!,
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.error),
              ),
            ],
          ],
        ),
      ),
    );
  }
}
