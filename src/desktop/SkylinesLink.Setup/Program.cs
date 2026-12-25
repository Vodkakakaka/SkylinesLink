using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using SkylinesLink.Deployment;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Setup;
using SkylinesLink.Shared.Installation;

if (args.Length == 0 && OperatingSystem.IsWindows()) return PlayerSetup.Run(AppContext.BaseDirectory);

Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
bool locatingGame = args.Length is 1 or 3 && args[0] == "locate-game";
bool installingGame = args.Length is 2 or 4 && args[0] == "install-game";
bool uninstallingLocal = args.Length is 1 or 3 && args[0] == "uninstall-local-mod";
bool removingCore = args.Length == 3 && args[0] == "remove-prepared-core";
if (!(locatingGame || installingGame || uninstallingLocal || removingCore || (args.Length == 2 && (args[0] == "verify-core" || args[0] == "active-core")) ||
    (args.Length == 3 && (args[0] is "prepare-core" or "activate-core" or "install-launcher" or "launcher-status" or "initialize-core"))))
{
    Console.Error.WriteLine("支持 verify-core <核心制品目录>、prepare-core/activate-core/install-launcher/launcher-status/initialize-core <核心制品目录> <环境标识> 或 active-core <环境标识>；initialize-core仅初始化缺失或核验相同活动核心。");
    Console.Error.WriteLine("locate-game [<游戏程序目录> <游戏用户数据目录>] 只读核对安装目标。");
    Console.Error.WriteLine("install-game <核心制品目录> [<游戏程序目录> <游戏用户数据目录>] 安装或更新本地游戏模组。");
    Console.Error.WriteLine("uninstall-local-mod [<游戏程序目录> <游戏用户数据目录>] 卸载本地天际互联模组并保留连接记录。");
    Console.Error.WriteLine("remove-prepared-core <版本仓之外的完整核心目录> <环境标识> 回收指定未使用的核心。");
    return 2;
}
bool activationReturned = false;
bool launcherReturned = false;
try
{
    if (locatingGame)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("游戏安装目标识别当前适用于 Windows。");

        IReadOnlyList<GameInstallTarget> targets = args.Length == 1 ? GameInstallTargets.Discover() :
            GameInstallTargets.Select(args[1], args[2]) is { } selected ? [selected] : [];
        WriteGameTargets(targets);
        return 0;
    }

    if (installingGame || uninstallingLocal)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("本地游戏安装当前适用于 Windows。");
        IReadOnlyList<GameInstallTarget> targets = args.Length >= 3
            ? GameInstallTargets.Select(args[^2], args[^1]) is { } selected ? [selected] : []
            : GameInstallTargets.Discover();
        if (targets.Count != 1)
        {
            WriteGameTargets(targets);
            Console.Error.WriteLine("无法确定唯一安装目标。请核对游戏程序目录和原生游戏用户数据目录。");
            return 1;
        }
        var target = targets[0];
        string status, modDirectory;
        string? coreStatus = null;
        if (installingGame)
        {
            var installed = LocalModInstallation.Install(args[1], target, "default");
            status = installed.Status;
            modDirectory = installed.ModDirectory;
            coreStatus = installed.CoreStatus;
        }
        else
        {
            var removed = LocalModInstallation.Uninstall(target, "default");
            status = removed.Status;
            modDirectory = removed.ModDirectory;
        }
        using var result = new Utf8JsonWriter(Console.OpenStandardOutput());
        result.WriteStartObject();
        result.WriteString("status", status);
        if (coreStatus != null) result.WriteString("coreStatus", coreStatus);
        result.WriteString("modDirectory", modDirectory);
        result.WriteEndObject();
        return 0;
    }

    if (args[0] == "initialize-core")
    {
        var initialized = CoreInitialization.Initialize(args[1], args[2]);
        launcherReturned = initialized.LauncherPublicationAttempted;
        activationReturned = initialized.ActivationPublicationAttempted;
        Console.WriteLine(initialized.Status);
        Console.WriteLine("完整核心与固定入口已核验；许可与源码保留在同环境版本目录。连接授权与游戏可用性须分别核验。");
        return 0;
    }
    if (args[0] == "install-launcher")
    {
        var installed = LauncherInstallation.Install(args[1], args[2]);
        launcherReturned = installed == "installed";
        Console.WriteLine(installed);
        Console.WriteLine("稳定入口已核验；对应许可与源码保留在同环境的版本目录。核心激活与连接授权须分别核验。");
        return 0;
    }
    if (args[0] == "launcher-status")
    {
        Console.WriteLine(LauncherInstallation.Inspect(args[1], args[2]));
        return 0;
    }
    if (args[0] == "activate-core")
    {
        var activated = CoreActivation.Activate(args[1], args[2]);
        activationReturned = activated == "activated";
        Console.WriteLine(activated);
        Console.WriteLine("活动核心已核验；连接配置、游戏部署与实际可用性须分别核验。");
        return 0;
    }
    if (args[0] == "active-core")
    {
        using var active = CorePackage.OpenActive(args[1]);
        active.RequireCompletePayload();
        using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
        DeploymentContract.WriteActivationRecord(output, active.CreateActivationRecord());
        return 0;
    }
    if (args[0] == "prepare-core")
    {
        Console.WriteLine(CorePreparation.Prepare(args[1], args[2]));
        Console.WriteLine("核心文件已准备，尚未激活；来源、平台许可及游戏可用性须分别核验。");
        return 0;
    }
    if (removingCore)
    {
        Console.WriteLine(CoreRemoval.Remove(args[1], args[2]));
        return 0;
    }
    using var package = CorePackage.Open(args[1]);
    Console.WriteLine($"核心清单与 {package.Manifest.Files.Count} 个文件校验一致；此结果不代表来源、平台许可或游戏验收通过。");
    return 0;
}
catch (Exception error)
{
    var step = error switch
    {
        PreparationException preparation => preparation.Step,
        ActivationException activation => activation.Step,
        LauncherInstallationException launcher => launcher.Step,
        InitializationException initialization => initialization.Step,
        LocalModInstallException localMod => localMod.Step,
        _ => args[0]
    };
    var cause = error.InnerException ?? error;
    bool creatingDirectory = cause is PreparationDirectoryException;
    if (creatingDirectory && cause.InnerException is { } directoryError) cause = directoryError;
    var code = cause is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : cause.HResult;
    var localInstall = error as LocalModInstallException;
    var initializationFailure = error as InitializationException;
    bool entryAttempted = launcherReturned || localInstall?.LauncherAttempted == true || initializationFailure?.LauncherPublicationAttempted == true;
    bool coreAttempted = activationReturned || localInstall?.ActivationAttempted == true || initializationFailure?.ActivationPublicationAttempted == true;
    string result;
    if (locatingGame)
        result = "请核对游戏程序目录和原生游戏用户数据目录。";
    else if (installingGame)
    {
        result = $"固定入口发布尝试：{(localInstall?.LauncherAttempted == true ? "是" : "否")}。" +
            $"Core 激活尝试：{(localInstall?.ActivationAttempted == true ? "是" : "否")}。" +
            $"游戏模组目录发布尝试：{(localInstall?.ModAttempted == true ? "是" : "否")}。";
    }
    else if (uninstallingLocal)
        result = "请核对本地模组和卸载状态；需要时用相同目标重试卸载。";
    else if (removingCore)
        result = "请核对版本仓的清单及占用情况，释放后用同一原包续做。";
    else if (args[0] == "initialize-core")
    {
        result = (entryAttempted ? "固定入口发布已尝试；" : "本次未尝试发布固定入口；") +
            (coreAttempted ? "核心激活发布已尝试。" : "本次未尝试发布核心激活记录。") +
            "请分别用launcher-status与active-core核实际结果，不依据失败回执回退或重放。";
    }
    else if (args[0] == "install-launcher")
        result = launcherReturned || error is LauncherInstallationException { PublicationAttempted: true }
            ? "稳定入口发布已尝试，请用launcher-status核实际结果；核心激活记录未由此命令改变。"
            : "本次未发布稳定入口，核心激活记录未由此命令改变。";
    else if (args[0] is "launcher-status" or "active-core" or "verify-core")
        result = "本次只读核查未修改稳定入口或核心激活记录。";
    else
        result = activationReturned || error is ActivationException { PublicationAttempted: true }
            ? "发布已尝试，请用active-core核当前活动值，不能据失败回执假定未切换。" : "本次未发布激活记录。";
    bool setupLockBusy = step == "open-setup-lock" && cause is System.ComponentModel.Win32Exception { NativeErrorCode: 32 };
    bool accessDenied = cause is UnauthorizedAccessException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 } or
        IOException { HResult: unchecked((int)0x80070005) };
    string detail = setupLockBusy
        ? "安装锁正在被占用，请等当前安装操作结束后重试。"
        : LauncherInstallation.IsPublicationBlocked(step, cause)
        ? "请确认固定启动器和使用它的客户端已退出，并检查安装目录的替换权限。"
        : installingGame || uninstallingLocal || removingCore || (args[0] == "active-core" && cause is InvalidDataException)
        ? cause.Message + " " : accessDenied
        ? "当前进程访问被拒绝。请检查安装来源和当前用户安装目录的访问权限。"
        : "请检查内容冲突、文件占用及路径边界。";
    string operation = creatingDirectory ? "创建安装目录失败。" : "";
    Console.Error.WriteLine($"核心制品操作失败（{step}/{cause.GetType().Name}/{code:X8}）。{operation}{detail}{result}");
    if (locatingGame || installingGame || uninstallingLocal || args[0] is "prepare-core" or "initialize-core")
    {
        string errorCode = cause switch
        {
            GameNotStoppedException => "GAME_RUNNING",
            PlatformNotSupportedException => "PLATFORM_UNSUPPORTED",
            _ when setupLockBusy => "INSTALL_LOCK_BUSY",
            _ when accessDenied => "ACCESS_DENIED",
            _ when args[0] is "prepare-core" or "initialize-core" => "CORE_SETUP_FAILED",
            _ => "GAME_SETUP_FAILED"
        };
        using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
        output.WriteStartObject();
        output.WriteString("status", "failed");
        output.WriteString("code", errorCode);
        output.WriteString("step", step);
        output.WriteString("systemCode", code.ToString("X8"));
        if (creatingDirectory) output.WriteString("operation", "create-directory");
        output.WriteBoolean("launcherPublicationAttempted", entryAttempted);
        output.WriteBoolean("activationPublicationAttempted", coreAttempted);
        output.WriteBoolean("modPublicationAttempted", localInstall?.ModAttempted == true);
        output.WriteEndObject();
    }
    if (initializationFailure != null)
    {
        if (setupLockBusy) return (int)SetupInitializationExitCode.InstallLockBusy;
        if (accessDenied && step != "verify-source" && !entryAttempted && !coreAttempted)
            return (int)SetupInitializationExitCode.InstallAccessDenied;
    }
    return 1;
}

static void WriteGameTargets(IReadOnlyList<GameInstallTarget> targets)
{
    using var output = new Utf8JsonWriter(Console.OpenStandardOutput());
    output.WriteStartObject();
    output.WriteString("status", targets.Count switch { 0 => "not-found", 1 => "found", _ => "choice-required" });
    output.WriteStartArray("targets");
    foreach (var target in targets)
    {
        output.WriteStartObject();
        output.WriteString("gameDirectory", target.GameDirectory);
        output.WriteString("userDataDirectory", target.UserDataDirectory);
        output.WriteString("modsDirectory", target.ModsDirectory);
        output.WriteEndObject();
    }
    output.WriteEndArray();
    output.WriteEndObject();
}
