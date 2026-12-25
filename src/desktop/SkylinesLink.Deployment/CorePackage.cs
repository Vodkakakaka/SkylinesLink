using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SkylinesLink.Deployment.Generated;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Deployment;

/// <summary>只读取和核验既有核心制品；不下载、不安装、不写授权。</summary>
public sealed class CorePackage : IDisposable
{
    internal const int MaximumManifestBytes = 1024 * 1024;
    internal const string PreparationManifestName = "preparation-manifest.json";
    internal const string PreparationSlotName = "preparation-manifest.next";
    private const long MaximumCoreBytes = 1024L * 1024 * 1024;
    private readonly Dictionary<string, (FileStream File, string Sha256)> filePins = new(StringComparer.OrdinalIgnoreCase);
    private FileStream? manifestPin;
    private bool ownsManifest;
    public string Root { get; }
    public CoreManifest Manifest { get; private set; } = null!;
    public string ManifestSha256 { get; private set; } = null!;

    private CorePackage(string root) => Root = Path.GetFullPath(root);

    public static CorePackage Open(string directory, string? expectedManifestHash = null) => OpenVerified(directory, expectedManifestHash, null);

    /// <summary>Setup 借出其固定准备清单的已核句柄。调用方持有至返回包 Dispose 以后；本方法不关闭借用句柄。</summary>
    public static CorePackage OpenPreparing(string directory, FileStream preparationManifest, string expectedManifestHash)
        => OpenVerified(directory, expectedManifestHash, preparationManifest);

    private static CorePackage OpenVerified(string directory, string? expectedManifestHash, FileStream? preparationManifest,
        bool hostRuntimeOnly = false)
    {
        var package = new CorePackage(directory);
        try
        {
            RejectReparseAncestors(package.Root);
            var manifest = preparationManifest ?? OpenReadPin(ResolveCorePath(package.Root, "core-manifest.json"));
            package.manifestPin = manifest;
            package.ownsManifest = preparationManifest is null;
            if (manifest.Length > MaximumManifestBytes) throw new InvalidDataException("发行清单超出读取上限");
            manifest.Position = 0;
            var bytes = new byte[checked((int)manifest.Length)];
            manifest.ReadExactly(bytes);
            package.ManifestSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (expectedManifestHash is not null && !package.ManifestSha256.Equals(expectedManifestHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("核心清单校验失败");
            package.Manifest = DeploymentContract.ParseCoreManifest(new UTF8Encoding(false, true).GetString(bytes));
            CoreInstallationPaths.ValidateReleaseDirectory(package.Manifest.Version);
            long total = 0;
            var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in package.Manifest.Files)
            {
                total = checked(total + item.Size);
                if (total > MaximumCoreBytes) throw new InvalidDataException("核心制品超出当前验证预算");
                var firstSegment = item.Path.Split('/')[0];
                if (firstSegment.Equals("core-manifest.json", StringComparison.OrdinalIgnoreCase)
                    || firstSegment.Equals(PreparationManifestName, StringComparison.OrdinalIgnoreCase)
                    || firstSegment.Equals(PreparationSlotName, StringComparison.OrdinalIgnoreCase)
                    || !declared.Add(item.Path)) throw new InvalidDataException("清单存在重复或自引用文件");
                string path = ResolveCorePath(package.Root, item.Path);
                if (hostRuntimeOnly && !IsHostRuntimeFile(item.Path)) continue;
                var file = OpenReadPin(path);
                package.filePins.Add(item.Path, (file, item.Sha256));
                if (file.Length != item.Size) throw new InvalidDataException("核心文件大小不符");
                if (!HashMatches(file, item.Sha256)) throw new InvalidDataException("核心文件校验失败");
            }
            return package;
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public string RequireFile(string relativePath) => RequireRuntimePin(relativePath).File.Name;

    public string RequireHostEntry() => RequireFile(CorePayloadFiles.HostEntry);

    internal (string Node, string Host, string Launcher) RequireHostRuntime()
    {
        RequireSupportedContract();
        return (RequireFile("runtime/node.exe"), RequireHostEntry(),
            RequireFile(CorePayloadFiles.LauncherEntry));
    }

    public IReadOnlyList<CoreManifestFilesItem> GetWindowsGameAssets()
    {
        RequireSupportedContract();
        var assets = new List<CoreManifestFilesItem>();
        foreach (string path in CorePayloadFiles.ManagedModules)
        {
            var module = Manifest.Files.Find(item => path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
            if (module == null || module.Size == 0) throw new InvalidDataException("核心缺少游戏模块");
            assets.Add(module);
        }
        // 仅回收旧清单明确声明的 Windows Burst 库。新来源仍须通过 RequireCompletePayload。
        var burst = Manifest.Files.Find(item =>
            item.Path.Equals("mod/SkylinesLink.Mod_win_x86_64.dll", StringComparison.OrdinalIgnoreCase));
        if (burst != null) assets.Add(burst);
        return assets;
    }

    private (FileStream File, string Sha256) RequireRuntimePin(string relativePath)
    {
        ObjectDisposedException.ThrowIf(manifestPin is null, this);
        if (!filePins.TryGetValue(relativePath, out var pin)) throw new InvalidDataException("清单缺少当前版本要求的文件，请核对安装包版本。");
        RejectReparseAncestors(pin.File.Name);
        return pin;
    }

    /// <summary>核当前成套载荷的必要文件集合；不代替来源、可执行格式或实际运行验收。</summary>
    public void RequireCompletePayload()
    {
        RequireSupportedContract();
        foreach (var path in CorePayloadFiles.RequiredPaths())
            if (RequireRuntimePin(path).File.Length == 0) throw new InvalidDataException("核心必要文件为空");
        if (filePins.Count != CorePayloadFiles.FileCount)
            throw new InvalidDataException("核心清单包含玩家无需的文件");
    }

    /// <summary>稳定入口的基础ABI守卫；不代替准确发行组合的兼容性验收。</summary>
    public void RequireSupportedContract()
    {
        if (Manifest.ContractVersion != "2") throw new InvalidDataException("不支持此核心契约版本");
    }

    public ActivationRecord CreateActivationRecord() => new() {
        ProductId = Manifest.ProductId, Version = Manifest.Version, CoreManifestSha256 = ManifestSha256
    };

    public static ActivationRecord ReadActivationRecord(FileStream file)
    {
        if (file.Length is < 1 or > 4096) throw new InvalidDataException("激活记录超出读取范围");
        file.Position = 0;
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        var activation = DeploymentContract.ParseActivationRecord(new UTF8Encoding(false, true).GetString(bytes));
        CoreInstallationPaths.ValidateReleaseDirectory(activation.Version);
        foreach (var digit in activation.CoreManifestSha256)
            if (!(digit is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F'))
                throw new InvalidDataException("激活清单哈希不合法");
        return activation;
    }

    // Setup 复制的是已经核验并保持打开的源文件，不重新解析可变的源路径。
    public void CopyManifestTo(Stream destination)
    {
        ObjectDisposedException.ThrowIf(manifestPin is null, this);
        CopyPinned(manifestPin, destination);
    }

    public void CopyFileTo(string relativePath, Stream destination)
    {
        CopyPinned(RequireRuntimePin(relativePath).File, destination);
    }

    private static void CopyPinned(FileStream stream, Stream destination)
    {
        stream.Position = 0;
        stream.CopyTo(destination, 64 * 1024);
    }

    public static CorePackage OpenActive(string environment) => OpenActive(environment, hostRuntimeOnly: false, out _);

    internal static CorePackage OpenActiveHostRuntime(string environment, out bool activationRead)
        => OpenActive(environment, hostRuntimeOnly: true, out activationRead);

    private static CorePackage OpenActive(string environment, bool hostRuntimeOnly, out bool activationRead)
    {
        activationRead = false;
        var root = EnvironmentRoot(environment);
        var activationPath = Path.Combine(root, "activation.json");
        RejectReparseAncestors(activationPath);
        using var file = new FileStream(activationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var activation = ReadActivationRecord(file);
        activationRead = true;
        var package = OpenVerified(Path.Combine(root, "releases", activation.Version), activation.CoreManifestSha256, null, hostRuntimeOnly);
        if (!package.Manifest.Version.Equals(activation.Version, StringComparison.Ordinal))
        {
            package.Dispose();
            throw new InvalidDataException("激活记录与核心发行不匹配");
        }
        return package;
    }

    private static bool IsHostRuntimeFile(string path) =>
        path.Equals(CorePayloadFiles.HostEntry, StringComparison.OrdinalIgnoreCase) ||
        path.Equals("runtime/node.exe", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("desktop/launcher/", StringComparison.OrdinalIgnoreCase);

    internal FileStream HoldActivation(string root)
    {
        string path = Path.Combine(root, "activation.json");
        RejectReparseAncestors(path);
        var activation = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var active = ReadActivationRecord(activation);
            if (!StringComparer.OrdinalIgnoreCase.Equals(active.CoreManifestSha256, ManifestSha256) ||
                active.Version != Manifest.Version ||
                !StringComparer.OrdinalIgnoreCase.Equals(Root, Path.Combine(root, "releases", active.Version)))
                throw new InvalidDataException("The active Core changed before the operation.");
            return activation;
        }
        catch { activation.Dispose(); throw; }
    }

    public static string EnvironmentRoot(string environment) => CoreInstallationPaths.EnvironmentRoot(environment);

    internal const string LocalUpdateRecordName = "local-update.txt";

    internal static void RequireNoPendingLocalUpdate(string root)
    {
        if (HasPendingLocalUpdate(root)) throw new InvalidDataException("本地更新尚未结束，请从原安装包重试");
    }

    internal static bool HasPendingLocalUpdate(string root)
    {
        try { _ = File.GetAttributes(Path.Combine(root, LocalUpdateRecordName)); return true; }
        catch (FileNotFoundException) { return false; }
    }

    public static string StableLauncherPath(string environment) => CoreInstallationPaths.StableLauncherPath(environment);

    public static string NormalizeEnvironment(string environment) => CoreInstallationPaths.NormalizeEnvironment(environment);

    public static void ValidateIdentifier(string value)
    {
        if (!DeploymentIdentifier.IsValid(value)) throw new InvalidDataException("标识不合法");
    }

    public static string ResolveCorePath(string root, string path) => CoreInstallationPaths.ResolveCorePath(root, path);

    public static void RejectReparseAncestors(string path) => CoreInstallationPaths.RejectReparseAncestors(path);

    private static FileStream OpenReadPin(string checkedPath) =>
        new FileStream(checkedPath, FileMode.Open, FileAccess.Read, FileShare.Read);

    // OpenVerified holds every verified file against replacement. Only the separate
    // stable Launcher (or its staged copy) needs to be read at this point.
    internal bool MatchesLauncher(FileStream candidate)
    {
        var expected = RequireRuntimePin(CorePayloadFiles.LauncherEntry);
        return candidate.Length == expected.File.Length && HashMatches(candidate, expected.Sha256);
    }

    internal static bool HashMatches(FileStream stream, string expected)
    {
        if (expected.Length != 64) throw new InvalidDataException("文件校验值不合法");
        byte[] hash;
        try { hash = Convert.FromHexString(expected); }
        catch (FormatException) { throw new InvalidDataException("文件校验值不合法"); }
        stream.Position = 0;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), hash);
    }

    public void Dispose()
    {
        if (ownsManifest) manifestPin?.Dispose();
        manifestPin = null;
        foreach (var pin in filePins.Values) pin.File.Dispose();
        filePins.Clear();
    }
}
