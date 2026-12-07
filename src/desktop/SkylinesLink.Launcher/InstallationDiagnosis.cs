using System;
using System.IO;
using System.Text;
using System.Text.Json;
using SkylinesLink.Deployment;

namespace SkylinesLink.Launcher;

internal static class InstallationDiagnosis
{
    internal static int Run(string environment, bool validArguments)
    {
        if (!validArguments)
            return Failure(2, "arguments", "INVALID_ARGUMENTS", "Use --cli [--environment NAME] doctor.");

        bool activationRead = false, runtimeVerified = false;
        string version, manifestHash;
        bool pendingUpdate;
        try
        {
            using var core = CorePackage.OpenActiveHostRuntime(environment, out activationRead);
            _ = core.RequireHostRuntime();
            runtimeVerified = true;
            version = core.Manifest.Version;
            manifestHash = core.ManifestSha256;
            pendingUpdate = CorePackage.HasPendingLocalUpdate(CorePackage.EnvironmentRoot(environment));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or FormatException or JsonException or DecoderFallbackException)
        {
            string stage = runtimeVerified ? "update" : activationRead ? "hostRuntime" : "activation";
            const string reinstall = "Run Setup for this environment from the reviewed installer.";
            var (code, recovery) = error switch
            {
                FileNotFoundException or DirectoryNotFoundException => ("FILE_MISSING", reinstall),
                UnauthorizedAccessException => ("ACCESS_DENIED", "Check the current Windows account and its access to this installation."),
                IOException io when (io.HResult & 0xffff) is 32 or 33 => ("FILE_BUSY", "Wait for the other installation operation to finish, then retry."),
                    InvalidDataException or FormatException or JsonException or DecoderFallbackException => ("INVALID_CORE", reinstall),
                _ => ("INSTALLATION_UNREADABLE", "Check access to this installation and retry."),
            };
            return Failure(1, stage, code, recovery);
        }

        if (pendingUpdate)
            return Failure(1, "update", "UPDATE_INCOMPLETE", "Resume Setup from the original installer.");

        Emit(json =>
        {
            json.WriteBoolean("ok", true);
            json.WriteStartObject("result");
            json.WriteString("status", "hostRuntimeVerified");
            json.WriteString("version", version);
            json.WriteString("coreManifestSha256", manifestHash);
            json.WriteEndObject();
        });
        return 0;
    }

    private static int Failure(int exitCode, string stage, string code, string recovery)
    {
        Emit(json =>
        {
            json.WriteBoolean("ok", false);
            json.WriteStartObject("error");
            json.WriteString("code", code);
            json.WriteString("stage", stage);
            json.WriteString("recovery", recovery);
            json.WriteEndObject();
        });
        return exitCode;
    }

    private static void Emit(Action<Utf8JsonWriter> fields)
    {
        var stdout = Console.OpenStandardOutput();
        using var json = new Utf8JsonWriter(stdout);
        json.WriteStartObject();
        fields(json);
        json.WriteEndObject();
        json.Flush();
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}
