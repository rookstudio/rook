/// The desktop package version. The packaging script passes the same value to
/// `flutter build --build-name` and writes it beside the bundle.
const appVersion = String.fromEnvironment(
  'RL_APP_VERSION',
  defaultValue: '0.1.0-pre',
);
