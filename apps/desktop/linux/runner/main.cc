#include <cstdio>
#include <cstring>
#include <limits.h>
#include <string>
#include <unistd.h>

#include "my_application.h"

namespace {
std::string executable_directory() {
  char path[PATH_MAX];
  const auto length = readlink("/proc/self/exe", path, sizeof(path) - 1);
  if (length <= 0) return {};
  path[length] = '\0';
  std::string full(path);
  const auto slash = full.find_last_of('/');
  return slash == std::string::npos ? std::string() : full.substr(0, slash);
}

std::string packaged_version() {
  const auto directory = executable_directory();
  if (directory.empty()) return "dev";
  const auto file = directory + "/VERSION";
  FILE* stream = fopen(file.c_str(), "r");
  if (stream == nullptr) return "dev";
  char value[128];
  const auto read = fgets(value, sizeof(value), stream);
  fclose(stream);
  if (read == nullptr) return "dev";
  std::string version(value);
  while (!version.empty() && (version.back() == '\n' || version.back() == '\r'))
    version.pop_back();
  return version.empty() ? "dev" : version;
}
}  // namespace

int main(int argc, char** argv) {
  for (int index = 1; index < argc; ++index) {
    if (strcmp(argv[index], "--version") == 0) {
      std::printf("ReLauncher %s\n", packaged_version().c_str());
      return 0;
    }
    if (strcmp(argv[index], "--help") == 0 || strcmp(argv[index], "-h") == 0) {
      std::printf("ReLauncher %s\nUsage: relauncher_desktop\n", packaged_version().c_str());
      return 0;
    }
  }

  g_autoptr(MyApplication) app = my_application_new();
  return g_application_run(G_APPLICATION(app), argc, argv);
}
