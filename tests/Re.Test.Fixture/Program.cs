using System.Globalization;

// A scripted process a test can spawn through a real process boundary on any platform. The test
// copies this program's apphost into its own directory under the name it needs (for example "rl"),
// writes a "fixture.script" beside it, and starts it. Each script line is one directive:
//
//   out <text>          write one stdout line
//   err <text>          write one stderr line
//   args                write "ARGS:" and every argument to stderr
//   arg <index> [text]  write <text> then the argument at <index> to stdout
//   argerr <index> [text]  the same, to stderr
//   env <name>          write "<name>=<value>" to stderr
//   cwd                 write "CWD:" and the current directory to stderr
//   read <text>         read one stdin line and write <text> plus the line to stderr
//   touch <path>        create an empty file
//   waitfile <path>     wait until the file exists (up to 120 seconds)
//   sleep <ms>          pause
//   exit <code>         stop with the exit code (default 0)
//
// The script lives beside the executable so parallel tests never share process state.

var directory = AppContext.BaseDirectory;
var scriptPath = Path.Combine(directory, "fixture.script");
if (!File.Exists(scriptPath))
{
    Console.Error.WriteLine($"fixture.script is missing beside {Environment.ProcessPath}");
    return 70;
}

int exitCode = 0;
foreach (var raw in File.ReadAllLines(scriptPath))
{
    var line = raw.TrimEnd('\r');
    if (line.Length == 0 || line.StartsWith('#'))
        continue;

    var space = line.IndexOf(' ');
    var directive = space < 0 ? line : line[..space];
    var payload = space < 0 ? string.Empty : line[(space + 1)..];

    switch (directive)
    {
        case "out":
            Console.Out.WriteLine(payload);
            break;
        case "err":
            Console.Error.WriteLine(payload);
            break;
        case "args":
            Console.Error.WriteLine("ARGS:" + string.Join(' ', Environment.GetCommandLineArgs().Skip(1)));
            break;
        case "args-join":
            Console.Out.WriteLine(string.Join(payload, Environment.GetCommandLineArgs().Skip(1)));
            break;
        case "pwd":
            Console.Out.WriteLine(Environment.CurrentDirectory);
            break;
        case "arg":
        case "argerr":
        {
            var split = payload.IndexOf(' ');
            var indexText = split < 0 ? payload : payload[..split];
            var prefix = split < 0 ? string.Empty : payload[(split + 1)..];
            if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                Console.Error.WriteLine($"fixture: bad argument index '{indexText}'");
                return 71;
            }
            var arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
            var value = index >= 0 && index < arguments.Length ? arguments[index] : string.Empty;
            var text = prefix + value;
            if (directive == "arg")
                Console.Out.WriteLine(text);
            else
                Console.Error.WriteLine(text);
            break;
        }
        case "env":
            Console.Error.WriteLine($"{payload}={Environment.GetEnvironmentVariable(payload)}");
            break;
        case "cwd":
            Console.Error.WriteLine("CWD:" + Environment.CurrentDirectory);
            break;
        case "read":
        {
            var answer = Console.In.ReadLine() ?? string.Empty;
            Console.Error.WriteLine(payload + answer);
            break;
        }
        case "touch":
            File.WriteAllText(payload, string.Empty);
            break;
        case "waitfile":
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (!File.Exists(payload))
            {
                if (DateTime.UtcNow >= deadline)
                {
                    Console.Error.WriteLine($"fixture: '{payload}' never appeared");
                    return 71;
                }
                Thread.Sleep(10);
            }
            break;
        }
        case "sleep":
            if (!int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out var millis)
                || millis < 0)
            {
                Console.Error.WriteLine($"fixture: bad sleep '{payload}'");
                return 71;
            }
            Thread.Sleep(millis);
            break;
        case "exit":
            if (!int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode))
            {
                Console.Error.WriteLine($"fixture: bad exit code '{payload}'");
                return 71;
            }
            return exitCode;
        default:
            Console.Error.WriteLine($"fixture: unknown directive '{directive}'");
            return 71;
    }
}

return exitCode;
