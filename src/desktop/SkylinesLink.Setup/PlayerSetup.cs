using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using SkylinesLink.Deployment;

namespace SkylinesLink.Setup;

[SupportedOSPlatform("windows")]
internal static class PlayerSetup
{
    private const int Install = 100, Other = 101, FirstCandidate = 200;
    private static string Text(string english, string chinese) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? chinese : english;

    internal static int Run(string setupDirectory)
    {
        try
        {
            var ownDirectory = new DirectoryInfo(setupDirectory);
            string? core = ownDirectory.Name.Equals("setup", StringComparison.OrdinalIgnoreCase)
                && ownDirectory.Parent is { } desktop && desktop.Name.Equals("desktop", StringComparison.OrdinalIgnoreCase)
                ? desktop.Parent?.FullName : null;
            if (core == null || !File.Exists(Path.Combine(core, "core-manifest.json")))
            {
                SetupDialogs.Notify(Text("Cannot find the installation manifest", "无法找到安装清单"),
                    Text("Check folder access and extract the entire package, then open Setup from its desktop/setup folder.",
                        "请检查目录访问权限，确认安装包已完整解压，再从其中的 desktop/setup 目录打开安装器。"), error: true);
                return 1;
            }

            var target = ConfirmTarget(GameInstallTargets.Discover());
            if (target == null) return 0;
            var installed = SetupDialogs.Install(Text("Installing SkylinesLink", "正在安装天际互联"),
                Text("Checking and installing the bundled files. Keep the game closed until this finishes.",
                    "正在校验并安装随包文件。请在安装完成后再打开游戏。"),
                () => LocalModInstallation.Install(core, target, "default"));
            string completed = installed.Status switch
            {
                "already-installed" => Text("Installation verified", "已核验现有安装"),
                "updated" => Text("SkylinesLink updated", "天际互联已更新"),
                _ => Text("SkylinesLink installed", "天际互联已安装")
            };
            SetupDialogs.Notify(completed, installed.Status == "updated"
                ? Text("Your existing connection settings are available when you open the game.", "打开游戏后可继续使用已有连接配置。")
                : Text("With the game closed, you can authorize your AI to set up the connection through SkylinesLink Launcher. You can also configure it in the game's SkylinesLink settings.",
                    "游戏关闭时，可以授权 AI 通过天际互联 Launcher 完成首次连接设置。也可以在游戏的天际互联设置中配置。"));
            return 0;
        }
        catch (LocalModInstallException failure)
        {
            var directoryError = failure.InnerException as PreparationDirectoryException;
            string detail = failure.InnerException is GameNotStoppedException
                ? Text("Close Cities: Skylines II before installing.", "请正常退出都市：天际线 II，再运行安装器。")
                : directoryError != null
                ? Text("Setup could not create an installation folder. Check access and any existing file at that location.",
                    "安装器无法创建所需目录。请检查该位置的访问权限及是否已有同名文件。")
                : failure.Step switch
            {
                "verify-source" => Text("The bundled files could not be verified. Extract the complete package again.",
                    "安装包校验失败。请重新解压完整安装包。"),
                "open-setup-lock" when failure.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 32 } =>
                    Text("The installation lock is in use. Wait for the current operation to finish, then retry.",
                        "安装锁正在被占用。请等当前安装操作结束后重试。"),
                _ when LauncherInstallation.IsPublicationBlocked(failure.Step, failure.InnerException) =>
                    Text("Close SkylinesLink Launcher and any clients using it. Check that you can replace the launcher, then reopen this package to verify and resume installation.",
                        "请退出天际互联启动器和使用它的客户端，检查安装目录的替换权限，再打开同一安装包核验并继续安装。"),
                "resolve-environment" or "open-environment" =>
                    Text("Setup could not access the current user's installation folder.", "安装器无法访问当前用户的安装目录。"),
                "inspect-local-conflicts" => Text("Check for an existing local copy in the selected Mods folder.",
                    "请检查所选 Mods 目录中是否已有其他本地副本。"),
                "inspect-local-target" => Text("Check the selected game folders and any existing installation.",
                    "请核对所选游戏目录和已有安装。"),
                _ => Text("Check the selected folders and close the game. Retry with the same package.",
                    "请检查目录权限和占用，退出游戏后使用同一安装包重试。")
            };
            var underlying = directoryError?.InnerException ?? failure.InnerException;
            string cause = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" && underlying != null
                ? "\n\n" + underlying.Message : "";
            SetupDialogs.Notify(Text("Installation could not finish", "安装尚未完成"),
                detail + cause, error: true);
            return 1;
        }
        catch (Exception failure)
        {
            SetupDialogs.Fatal(Text("Setup could not open.", "无法打开天际互联安装器。") + "\n" + failure.Message);
            return 1;
        }
    }

    private static GameInstallTarget? ConfirmTarget(IReadOnlyList<GameInstallTarget> candidates)
    {
        GameInstallTarget? selected = candidates.Count == 1 ? candidates[0] : null;
        while (true)
        {
            if (selected == null)
            {
                var choices = new List<(int Id, string Label)>();
                for (int i = 0; i < candidates.Count; i++)
                    choices.Add((FirstCandidate + i, candidates[i].GameDirectory + "\n" + candidates[i].ModsDirectory));
                choices.Add((Other, Text("Choose the game and data folders…", "选择游戏和数据目录…")));
                int option = SetupDialogs.Choose(Text("Choose where to install", "选择安装位置"),
                    candidates.Count == 0
                        ? Text("No installation could be verified automatically.", "未能自动确认已安装的游戏。")
                        : Text("Select the game and Mods folder you want to use.", "请选择要使用的游戏和 Mods 目录。"),
                    choices, links: true);
                if (option == SetupDialogs.Cancel) return null;
                selected = option == Other ? ChooseCustomTarget() : candidates[option - FirstCandidate];
                if (selected == null) continue;
            }

            int confirmation = SetupDialogs.Choose(Text("Install SkylinesLink?", "安装天际互联？"),
                Text("Game folder", "游戏目录") + "\n" + selected.GameDirectory + "\n\n" +
                Text("Mod installation folder", "模组安装目录") + "\n" + Path.Combine(selected.ModsDirectory, "SkylinesLink"),
                [(Install, Text("Install", "安装")), (Other, Text("Change location…", "更改位置…"))]);
            if (confirmation == Install) return selected;
            if (confirmation == SetupDialogs.Cancel) return null;
            selected = null;
        }
    }

    private static GameInstallTarget? ChooseCustomTarget()
    {
        string? game = SetupDialogs.ChooseFolder(Text("Select the folder containing Cities2.exe.", "请选择包含 Cities2.exe 的游戏目录。"));
        if (game == null) return null;
        string? data = SetupDialogs.ChooseFolder(Text("Select the user data folder. This is the folder that contains Mods.",
            "请选择游戏用户数据目录，Mods 文件夹位于该目录下。"));
        if (data == null) return null;
        var target = GameInstallTargets.Select(game, data);
        if (target == null)
            SetupDialogs.Notify(Text("These folders could not be verified", "无法确认所选目录"),
                Text("Check the game folder and the user data folder. For a custom data location, run the game once to record it.",
                    "请核对游戏程序和用户数据目录。使用非默认数据目录时，请先正常启动一次游戏以留下原生记录。"), error: true);
        return target;
    }
}
