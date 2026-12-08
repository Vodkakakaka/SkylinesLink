using System;
using System.Globalization;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Launcher;

if (args.Length > 0 && args[0] == "--run-game-worker")
    return await GameLaunchWorkerCommand.RunAsync(args);

if (args.Length > 0 && args[0] == "--observe-game-exit")
    return args.Length == 1 ? await ObserveGameExitCommand.RunAsync() : 2;

if (args.Length > 0 && args[0] == "--capture-history")
    return args.Length == 1 ? await HistoryReadCommand.RunAsync() : (int)HistoryReadCode.InvalidRequest;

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
    if (cli && i < args.Length && args[i] == "doctor")
        return InstallationDiagnosis.Run(environment, i + 1 == args.Length);

    bool firstUse = cli && i < args.Length && args[i] == "authorize-local-control";
    using var package = firstUse ? CorePackage.OpenActive(environment) : CorePackage.OpenActiveHostRuntime(environment, out _);
    if (firstUse)
    {
        package.RequireSupportedContract();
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
    var (node, host, historyReader) = package.RequireHostRuntime();
    var arguments = new[] { host, "--transport", cli ? "cli" : httpPort.HasValue ? "http" : "stdio", "--profile", profile, "--environment", environment,
        "--core-manifest-sha256", package.ManifestSha256, "--history-reader", historyReader };
    bool needsGameLaunch = !cli || i + 1 < args.Length && args[i] == "call" &&
        DeploymentContract.UsesGameLaunchBridge(args[i + 1]);
    using var gameLaunch = needsGameLaunch ? new GameLaunchBridge(environment, profile, package) : null;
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
        Console.WriteLine("{\"ok\":false,\"error\":{\"code\":\"CLI_UNAVAILABLE\",\"message\":\"Run --cli doctor for the selected environment. Use the original key to check an attempted operation.\"}}");
    // 标准错误同样可能被调用方永久堵住；由退出码报告，不引入同步日志旁路。
    return 1;
}
