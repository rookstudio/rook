import 'package:flutter_test/flutter_test.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';

void main() {
  test('declaration long names keep their dashes exactly once', () {
    final prefixed = CatalogParam.fromJson({
      'name': 'allow-launch',
      'kind': 'Flag',
      'longName': '--allow-launch',
    })!;
    final bare = CatalogParam.fromJson({
      'name': 'username',
      'kind': 'Option',
      'longName': 'username',
    })!;
    final implicit = CatalogParam.fromJson({
      'name': 'offline',
      'kind': 'Flag',
    })!;

    expect(prefixed.flag, '--allow-launch');
    expect(bare.flag, '--username');
    expect(implicit.flag, '--offline');
  });

  test('the game root is the module id local name', () {
    expect(commandRootForGame('eco:minecraft'), 'minecraft');
    expect(commandRootForGame('eco:terraria'), 'terraria');
    expect(commandRootForGame('standalone'), 'standalone');
  });

  test('sunrise play form builds the exact gRPC argv', () {
    final command = CatalogCommand.fromJson({
      'id': 're.product/sunrise.play',
      'path': ['sunrise', 'play'],
      'summary': 'Play a Sunrise instance',
      'params': [
        {
          'name': 'instance',
          'kind': 'Argument',
          'wireType': 'String',
          'required': false,
          'position': 0,
        },
        {
          'name': 'allow-launch',
          'kind': 'Flag',
          'wireType': 'Boolean',
          'longName': '--allow-launch',
          'effect': 'process',
        },
        {
          'name': 'offline',
          'kind': 'Flag',
          'wireType': 'Boolean',
          'longName': '--offline',
        },
        {
          'name': 'username',
          'kind': 'Option',
          'wireType': 'String',
          'longName': '--username',
          'effect': 'network, write',
        },
      ],
    })!;
    final argv = buildCommandArgv(
      command,
      values: {'instance': 'sun-sun', 'username': 'Hoxiee'},
      flags: {'allow-launch': true, 'offline': true},
    );
    expect(argv, [
      'sunrise',
      'play',
      'sun-sun',
      '--allow-launch',
      '--offline',
      '--username',
      'Hoxiee',
    ]);
    expect(command.params[1].effects, ['process']);
    expect(command.params[3].effects, ['network', 'write']);
  });

  test('execution metadata normalizes and defaults to standard', () {
    final missing = CatalogCommand.fromJson({
      'path': ['module', 'list'],
    })!;
    final readOnly = CatalogCommand.fromJson({
      'path': ['module', 'list'],
      'execution': 'read-only',
    })!;
    final longRunning = CatalogCommand.fromJson({
      'path': ['module', 'install'],
      'execution': 'long-running',
    })!;
    final preflight = CatalogCommand.fromJson({
      'path': ['minecraft', 'instance', 'install'],
      'execution': 'long-running',
      'preflight': 're.product/minecraft.instance.plan',
    })!;
    final external = CatalogCommand.fromJson({
      'path': ['module', 'open'],
      'execution': 'external-handoff',
    })!;
    final unknown = CatalogCommand.fromJson({
      'path': ['module', 'other'],
      'execution': 'sideways',
    })!;

    expect(missing.execution, 'standard');
    expect(missing.isReadOnly, isFalse);
    expect(readOnly.isReadOnly, isTrue);
    expect(longRunning.isLongRunning, isTrue);
    expect(preflight.preflight, 're.product/minecraft.instance.plan');
    expect(external.isExternalHandoff, isTrue);
    expect(unknown.execution, 'standard');
  });

  catalogRequirementTests();

  test('file and directory controls are parsed', () {
    expect(
      CatalogParam.fromJson({'name': 'file', 'kind': 'Argument', 'control': 'File'})!
          .isFile,
      isTrue,
    );
    expect(
      CatalogParam.fromJson({
        'name': 'output',
        'kind': 'Option',
        'control': 'Directory',
      })!.isDirectory,
      isTrue,
    );
  });

  test('declared payload type is carried and absent means flat fields', () {
    final typed = CatalogCommand.fromJson({
      'id': 're.product/terraria.status',
      'path': ['terraria', 'status'],
      'payloadType': 'TerrariaStatus',
    })!;
    final plain = CatalogCommand.fromJson({
      'id': 're.product/terraria.play',
      'path': ['terraria', 'play'],
    })!;

    expect(typed.payloadType, 'TerrariaStatus');
    expect(plain.payloadType, isEmpty);
  });
}

void catalogRequirementTests() {
  test('flag requirements are parsed from the catalog payload', () {
    final param = CatalogParam.fromJson({
      'name': 'allow-launch',
      'kind': 'Flag',
      'wireType': 'Boolean',
      'requires': ['allow-sources'],
    });

    expect(param!.requires, ['allow-sources']);
  });
}
