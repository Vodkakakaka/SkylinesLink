using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SkylinesLink.Application.Operations;
using SkylinesLink.Deployment;

namespace SkylinesLink.Launcher;

internal static class LauncherDiagnostics
{
    internal static int IncompleteUpdate() =>
        Failure(1, "update", "UPDATE_INCOMPLETE", "Resume Setup from the original installer.");

    internal static bool IsInstallationError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or JsonException or DecoderFallbackException;

    internal static bool IsAccessReadError(Exception error) =>
        error is HistoryReadException or ArgumentException or System.ComponentModel.Win32Exception || IsInstallationError(error);

    internal static int InstallationFailure(string stage, Exception error)
    {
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

    internal static int Doctor(string environment, bool validArguments)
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
        catch (Exception error) when (IsInstallationError(error))
        {
            return InstallationFailure(runtimeVerified ? "update" : activationRead ? "hostRuntime" : "activation", error);
        }

        if (pendingUpdate) return IncompleteUpdate();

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

    internal static async Task<int> ConnectionStatusAsync(CorePackage package, string environment, string profile)
    {
        LocalAccessStatus access;
        try { access = await LocalAccessSetup.InspectAsync(package, environment, profile); }
        catch (HistoryReadException error) when (error.Code == HistoryReadCode.SubjectChanged)
        {
            return Failure(1, "connection", "CONNECTION_CHANGED", "Read the selected connection status again.");
        }
        catch (Exception error) when (IsAccessReadError(error))
        {
            return Failure(1, "connection", "CONNECTION_UNAVAILABLE",
                "Preserve the existing records and check access to the connection under the original Windows account.");
        }
        Emit(json =>
        {
            json.WriteBoolean("ok", true);
            WriteAccess(json, "result", access);
        });
        return 0;
    }

    private static void WriteAccess(Utf8JsonWriter json, string field, LocalAccessStatus access)
    {
        json.WriteStartObject(field);
        json.WriteString("status", access.Status);
        json.WriteBoolean("read", (access.Scope & GrantScope.Read) != 0);
        json.WriteBoolean("write", (access.Scope & GrantScope.Write) != 0);
        json.WriteBoolean("control", (access.Scope & GrantScope.Control) != 0);
        json.WriteBoolean("httpConfigured", access.Http);
        json.WriteEndObject();
    }

    internal static int Failure(int exitCode, string stage, string code, string recovery, LocalAccessStatus? observed = null)
    {
        Emit(json =>
        {
            json.WriteBoolean("ok", false);
            json.WriteStartObject("error");
            json.WriteString("code", code);
            json.WriteString("stage", stage);
            json.WriteString("recovery", recovery);
            if (observed.HasValue) WriteAccess(json, "observed", observed.Value);
            json.WriteEndObject();
        });
        return exitCode;
    }

    internal static void Emit(Action<Utf8JsonWriter> fields)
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
