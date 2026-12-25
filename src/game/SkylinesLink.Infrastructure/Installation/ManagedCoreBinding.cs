using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using SkylinesLink.Contracts;
using SkylinesLink.Shared.Installation;

namespace SkylinesLink.Infrastructure.Installation
{
    /// <summary>安装与同包来源共用的字节/已载身份验证及所有文件pins。</summary>
    internal sealed class ManagedCoreBinding : IDisposable
    {
        private const int MaximumManifestBytes = 1024 * 1024;
        private const long MaximumCoreBytes = 1024L * 1024 * 1024;
        private static readonly string[] ComponentNames = {
            "SkylinesLink.Contracts", "SkylinesLink.Application", "SkylinesLink.Infrastructure", "SkylinesLink.Mod"
        };
        private readonly List<FileStream> pins = new List<FileStream>();
        private readonly Dictionary<string, (FileStream File, string Sha256)> files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LoadedManagedComponent> components = new Dictionary<string, LoadedManagedComponent>(StringComparer.Ordinal);

        internal ManagedCoreBinding(IReadOnlyCollection<LoadedManagedComponent> loaded, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (loaded == null) throw new ArgumentNullException(nameof(loaded));
            if (loaded.Count != ComponentNames.Length) throw new InvalidDataException("Loaded product component set is incomplete.");
            foreach (var item in loaded)
            {
                if (item == null || item.ModuleId == Guid.Empty || !Array.Exists(ComponentNames, name => name == item.Name) ||
                    components.ContainsKey(item.Name)) throw new InvalidDataException("Loaded product component set is invalid.");
                components.Add(item.Name, item);
            }
            if (components.Count != ComponentNames.Length) throw new InvalidDataException("Loaded product component set is incomplete.");
        }

        internal string Root { get; private set; } = "";
        internal string Version { get; private set; } = "";
        internal string ManifestSha256 { get; private set; } = "";
        internal Guid ModModuleId => components["SkylinesLink.Mod"].ModuleId;

        internal ActivationRecord ReadActivation(string path) =>
            ContractCodec.DecodeActivationRecord(ContractCatalog.ParseAndValidate(SchemaIds.ActivationRecord, ReadText(Pin(path), 4096)));

        internal void RequireMatchingBundle(ModBundleOrigin bundle, string expectedHash, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = Path.Combine(bundle.ResolveCoreRoot(ModModuleId), "core-manifest.json");
            // The fixed Launcher uses the installed payload. Check the source
            // manifest without scanning or pinning the marketplace cache.
            using var manifest = OpenPinned(path);
            if (manifest.Length < 1 || manifest.Length > MaximumManifestBytes)
                throw new InvalidDataException("Bundled Core manifest exceeds its read budget.");
            if (!Hash(manifest, cancellation).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new CoreChannelConflictException();
        }

        internal void Read(string root, CancellationToken cancellation, string? expectedVersion = null, string? expectedHash = null)
        {
            cancellation.ThrowIfCancellationRequested();
            Root = Path.GetFullPath(root);
            var manifestPin = Pin(Path.Combine(Root, "core-manifest.json"));
            var manifestBytes = ReadBytes(manifestPin, MaximumManifestBytes);
            cancellation.ThrowIfCancellationRequested();
            using (var sha = SHA256.Create()) ManifestSha256 = Hex(sha.ComputeHash(manifestBytes));
            // The activation's known hash is checked before any payload IO.
            if (expectedHash != null && !ManifestSha256.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Active Core manifest hash mismatch.");
            string manifestText = new UTF8Encoding(false, true).GetString(manifestBytes);
            var manifest = ContractCodec.DecodeCoreManifest(ContractCatalog.ParseAndValidate(SchemaIds.CoreManifest, manifestText));
            if ((expectedVersion != null && manifest.Version != expectedVersion) || manifest.ContractVersion != "2")
                throw new InvalidDataException("Core identity mismatch.");
            CoreInstallationPaths.ValidateReleaseDirectory(manifest.Version);
            Version = manifest.Version;
            int suffix = Version.IndexOf('-');
            string number = suffix < 0 ? Version : Version.Substring(0, suffix);
            if (!System.Version.TryParse(number + ".0", out var expectedAssemblyVersion)) throw new InvalidDataException("Unsupported product version.");
            string expectedInformation = Version + "+" + manifest.SourceCommit;
            long total = 0;
            var buffer = new byte[65536];
            foreach (var item in manifest.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                total = checked(total + item.Size);
                if (total > MaximumCoreBytes) throw new InvalidDataException("Core exceeds the installation read budget.");
                string first = item.Path.Split('/')[0];
                if (first.Equals("core-manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    first.Equals("preparation-manifest.json", StringComparison.OrdinalIgnoreCase) || files.ContainsKey(item.Path))
                    throw new InvalidDataException("Core file set contains duplicate or manifest entries.");
                var pin = Pin(CoreInstallationPaths.ResolveCorePath(Root, item.Path));
                if (pin.Length != item.Size || !Hash(pin, cancellation, buffer).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Core payload hash or size mismatch.");
                files.Add(item.Path, (pin, item.Sha256));
            }
            if (!files.TryGetValue("mod/managed-components.json", out var indexPin))
                throw new InvalidDataException("Core has no supported loaded-module binding metadata; update Core.");
            var index = ContractCodec.DecodeManagedComponents(ContractCatalog.ParseAndValidate(SchemaIds.ManagedComponents, ReadText(indexPin.File, 2048)));
            var moduleIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in index.Components)
            {
                if (moduleIds.ContainsKey(item.Path) || !files.ContainsKey(item.Path) ||
                    !Guid.TryParseExact(item.ModuleId, "N", out var moduleId) || moduleId == Guid.Empty)
                    throw new InvalidDataException("Core managed component binding metadata is invalid.");
                moduleIds.Add(item.Path, moduleId);
            }
            foreach (string name in ComponentNames)
            {
                cancellation.ThrowIfCancellationRequested();
                var actual = components[name];
                if (actual.AssemblyVersion != expectedAssemblyVersion || actual.InformationalVersion != expectedInformation ||
                    !moduleIds.TryGetValue("mod/" + name + ".dll", out var moduleId) || moduleId != actual.ModuleId)
                    throw new InvalidDataException("Loaded module release or identity mismatch.");
            }
        }

        internal void RequireCompletePayload()
        {
            foreach (string path in CorePayloadFiles.RequiredPaths())
                if (!files.TryGetValue(path, out var pin) || pin.File.Length == 0)
                    throw new InvalidDataException("Core is missing a required nonempty payload.");
            if (files.Count != CorePayloadFiles.FileCount)
                throw new InvalidDataException("Core declares files outside the player payload.");
        }

        internal void RequireStableLauncher(string environment, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!files.TryGetValue(CorePayloadFiles.LauncherEntry, out var expected))
                throw new InvalidDataException("Core is missing its launcher payload.");
            // Only the fixed installation entry is admitted here. Both this pin
            // and the verified Core role remain owned by the same binding.
            var launcher = Pin(CoreInstallationPaths.StableLauncherPath(environment));
            if (launcher.Length != expected.File.Length ||
                !Hash(launcher, cancellation).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Stable launcher does not match the active Core payload.");
        }

        internal string RequireFile(string relativePath)
        {
            if (pins.Count == 0) throw new ObjectDisposedException(nameof(ManagedCoreBinding));
            if (!files.ContainsKey(relativePath)) throw new InvalidDataException("Core is missing a required payload.");
            return CoreInstallationPaths.ResolveCorePath(Root, relativePath);
        }

        private FileStream Pin(string path)
        {
            var file = OpenPinned(path);
            pins.Add(file);
            return file;
        }

        private static FileStream OpenPinned(string path)
        {
            CoreInstallationPaths.RejectReparseAncestors(path);
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        private static string ReadText(FileStream file, int maximum) =>
            new UTF8Encoding(false, true).GetString(ReadBytes(file, maximum));

        private static byte[] ReadBytes(FileStream file, int maximum)
        {
            if (file.Length < 1 || file.Length > maximum) throw new InvalidDataException("Installation record exceeds its read budget.");
            var bytes = new byte[checked((int)file.Length)];
            file.Position = 0;
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = file.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return bytes;
        }

        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        private static string Hash(FileStream file, CancellationToken cancellation, byte[]? buffer = null)
        {
            file.Position = 0;
            using (var sha = SHA256.Create())
            {
                // Cancellation ends new reads only after the current actual read returns.
                buffer ??= new byte[65536];
                int count;
                while ((count = file.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                }
                cancellation.ThrowIfCancellationRequested();
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Hex(sha.Hash!);
            }
        }
        public void Dispose()
        {
            List<Exception>? failures = null;
            foreach (var file in pins)
            {
                try { file.Dispose(); }
                catch (Exception failure) { (failures ?? (failures = new List<Exception>())).Add(failure); }
            }
            if (failures != null) throw new AggregateException("Core pin close failed.", failures);
            pins.Clear(); files.Clear();
        }
    }
}
