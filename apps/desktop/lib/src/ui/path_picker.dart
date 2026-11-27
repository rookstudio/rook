import 'dart:io';

// ignore: deprecated_member_use
import 'package:flutter/material.dart' hide FilledButton, TextButton;
import 'package:prism_ui/prism_ui.dart';

/// A small, desktop-neutral file/directory chooser. It deliberately uses the
/// local filesystem rather than a native dialog so the generated form remains
/// testable without a display-specific plugin.
Future<String?> showPathPicker(
  BuildContext context, {
  required bool directory,
  String? initial,
}) {
  return showDialog<String>(
    context: context,
    builder: (context) => _PathPickerDialog(
      directory: directory,
      initial: initial,
    ),
  );
}

class _PathPickerDialog extends StatefulWidget {
  const _PathPickerDialog({required this.directory, this.initial});

  final bool directory;
  final String? initial;

  @override
  State<_PathPickerDialog> createState() => _PathPickerDialogState();
}

class _PathPickerDialogState extends State<_PathPickerDialog> {
  late Directory _current;
  String? _error;

  @override
  void initState() {
    super.initState();
    final initial = widget.initial?.trim() ?? '';
    final directory = initial.isEmpty
        ? Directory.current
        : (File(initial).existsSync() ? File(initial).parent : Directory(initial));
    _current = directory.existsSync() ? directory : Directory.current;
  }

  void _open(String path) {
    final target = Directory(path);
    if (!target.existsSync()) {
      setState(() => _error = 'Directory does not exist: $path');
      return;
    }
    setState(() {
      _current = target;
      _error = null;
    });
  }

  List<FileSystemEntity> get _entries {
    try {
      return _current.listSync()
        ..sort((a, b) => a.path.compareTo(b.path));
    } catch (error) {
      return const [];
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = context.colorScheme;
    final entries = _entries;
    return Dialog(
      child: SizedBox(
        width: 620,
        height: 520,
        child: Padding(
          padding: const EdgeInsets.all(18),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(
                widget.directory ? 'Choose a directory' : 'Choose a file',
                style: AppTextStyle.title3.of(context, emphasized: true),
              ),
              const SizedBox(height: 8),
              Text(
                _current.path,
                style: AppTextStyle.caption1
                    .of(context)
                    .copyWith(color: scheme.onSurfaceVariant),
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
              ),
              const SizedBox(height: 10),
              Expanded(
                child: DecoratedBox(
                  decoration: BoxDecoration(
                    color: scheme.surfaceContainer,
                    borderRadius: BorderRadius.circular(14),
                  ),
                  child: ListView(
                    children: [
                      ListTile(
                        leading: const Icon(Icons.arrow_upward),
                        title: const Text('..'),
                        onTap: () => _open(_current.parent.path),
                      ),
                      for (final entry in entries)
                        if (entry is Directory)
                          ListTile(
                            leading: const Icon(Icons.folder),
                            title: Text(entry.path.split(Platform.pathSeparator).last),
                            onTap: () => _open(entry.path),
                          )
                        else if (!widget.directory)
                          ListTile(
                            leading: const Icon(Icons.insert_drive_file),
                            title: Text(entry.path.split(Platform.pathSeparator).last),
                            onTap: () => Navigator.of(context).pop(entry.path),
                          ),
                    ],
                  ),
                ),
              ),
              if (_error != null) ...[
                const SizedBox(height: 8),
                Text(_error!, style: TextStyle(color: scheme.error)),
              ],
              const SizedBox(height: 12),
              Row(
                mainAxisAlignment: MainAxisAlignment.end,
                children: [
                  TextButton(
                    onPressed: () => Navigator.of(context).pop(),
                    child: const Text('Cancel'),
                  ),
                  if (widget.directory) ...[
                    const SizedBox(width: 8),
                    FilledButton(
                      onPressed: () => Navigator.of(context).pop(_current.path),
                      child: const Text('Use this folder'),
                    ),
                  ],
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}
