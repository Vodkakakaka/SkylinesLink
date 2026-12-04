using System;
using System.Globalization;
using SkylinesLink.Deployment;
using SkylinesLink.Launcher;

if (args.Length > 0 && args[0] == "--run-game-worker")
    return await GameLaunchWorkerCommand.RunAsync(args);

if (args.Length > 0 && args[0] == "--observe-game-exit")
    return args.Length == 1 ? await ObserveGameExitCommand.RunAsync() : 2;

if (args.Length > 0 && args[0] is "--read-history" or "--read-history-v2" or "--read-history-v3" or "--read-operation-history" or
    "--read-operation-history-v3" or "--read-operation-history-v4" or "--read-operation-history-v5" or "--read-operation-history-v6" or
    "--read-operation-history-v7" or "--read-operation-history-v8" or "--read-operation-history-v9" or "--read-operation-history-v10" or
    "--read-operation-history-v11" or "--read-operation-history-v12" or "--read-operation-history-v13" or "--read-operation-history-v14" or
    "--read-operation-history-v15" or "--read-operation-history-v16" or "--read-operation-history-v17" or "--read-operation-history-v18" or
    "--read-operation-history-v19" or "--read-operation-history-v20" or "--read-operation-history-v21" or "--read-operation-history-v22")
    return args.Length == 1 ? await HistoryReadCommand.RunAsync(args[0] switch
    { "--read-operation-history-v22" => 24, "--read-operation-history-v21" => 23, "--read-operation-history-v20" => 22, "--read-operation-history-v19" => 21, "--read-operation-history-v18" => 20, "--read-operation-history-v17" => 19, "--read-operation-history-v16" => 18, "--read-operation-history-v15" => 17, "--read-operation-history-v14" => 16, "--read-operation-history-v13" => 15, "--read-operation-history-v12" => 14, "--read-operation-history-v11" => 13, "--read-operation-history-v10" => 12, "--read-operation-history-v9" => 11,
      "--read-operation-history-v8" => 10, "--read-operation-history-v7" => 9,
      "--read-operation-history-v6" => 8, "--read-operation-history-v5" => 7, "--read-operation-history-v4" => 6, "--read-operation-history-v3" => 5,
      "--read-operation-history" => 4, "--read-history-v3" => 3, "--read-history-v2" => 2, _ => 1 }) : (int)HistoryReadCode.InvalidRequest;

bool cli = args.Length > 0 && args[0] == "--cli";
try
{
    string? profile = null;
    var environment = "default";
    var environmentSeen = false;
    int? httpPort = null;
    int i = cli ? 1 : 0;
    for (; i < args.Length; i += 2)
    {
        if (cli && args[i] is not ("--profile" or "--environment")) break;
        if (i + 1 == args.Length) throw new ArgumentException();
        if (args[i] == "--profile" && profile is null) profile = args[i + 1];
        else if (args[i] == "--environment" && !environmentSeen) { environment = args[i + 1]; environmentSeen = true; }
        else if (args[i] == "--http-port" && httpPort is null &&
            int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
            httpPort = port;
        else throw new ArgumentException();
    }
    if (cli && profile is null) profile = "local";
    if (profile is null) throw new ArgumentException();
    CorePackage.ValidateIdentifier(profile);
    environment = CorePackage.NormalizeEnvironment(environment);
    using var package = CorePackage.OpenActive(environment);
    package.RequireSupportedContract();
    if (cli && i < args.Length && args[i] == "authorize-local-control")
    {
        if (i + 1 != args.Length)
        {
            Console.WriteLine("{\"ok\":false,\"error\":{\"code\":\"INVALID_ARGUMENTS\",\"message\":\"authorize-local-control accepts only the selected profile and environment.\"}}");
            return 2;
        }
        var outcome = LocalControlSetup.Apply(package, environment, profile,
            Environment.ProcessPath ?? throw new InvalidOperationException("The fixed Launcher path is unavailable."));
        Console.WriteLine(outcome switch
        {
            LocalControlSetup.Outcome.Applied => "{\"ok\":true,\"result\":{\"status\":\"applied\",\"scope\":\"control\"}}",
            LocalControlSetup.Outcome.CoreMismatch => "{\"ok\":false,\"error\":{\"code\":\"CORE_MISMATCH\",\"message\":\"Use the fixed Launcher from the active Core release.\"}}",
            LocalControlSetup.Outcome.GameRunning => "{\"ok\":false,\"error\":{\"code\":\"GAME_ALREADY_RUNNING\",\"message\":\"Apply the first connection when the game is closed.\"}}",
            _ => "{\"ok\":false,\"error\":{\"code\":\"CONNECTION_EXISTS\",\"message\":\"First-use setup preserves existing connection storage.\"}}",
        });
        return outcome == LocalControlSetup.Outcome.Applied ? 0 : 1;
    }
    var node = package.RequireFile("runtime/node.exe");
    var host = package.RequireHostEntry();
    var historyReader = package.RequireFile("desktop/launcher/SkylinesLink.Launcher.exe");
    var arguments = new[] { host, "--transport", cli ? "cli" : httpPort.HasValue ? "http" : "stdio", "--profile", profile, "--environment", environment,
        "--core-manifest-sha256", package.ManifestSha256, "--history-reader", historyReader };
    using var gameLaunch = new GameLaunchBridge(environment, profile, package);
    if (cli)
    {
        bool readInput = args.Length - i == 3 && args[i] == "call" && args[i + 2] == "--json-stdin";
        return OwnedProcess.RunCli(node, [.. arguments, "--", .. args[i..]], Environment.CurrentDirectory, gameLaunch, readInput);
    }
    return httpPort.HasValue
        ? OwnedProcess.RunHttp(node, [.. arguments, "--http-port", httpPort.Value.ToString(CultureInfo.InvariantCulture)], package.Root, gameLaunch)
        : OwnedProcess.RunStdio(node, arguments, package.Root, gameLaunch).Code;
}
catch (Exception)
{
    if (cli)
        Console.WriteLine("{\"ok\":false,\"error\":{\"code\":\"CLI_UNAVAILABLE\",\"message\":\"Check the active Core, profile and environment. Use the original key to check an attempted operation.\"}}");
    // 标准错误同样可能被调用方永久堵住；由退出码报告，不引入同步日志旁路。
    return 1;
}
