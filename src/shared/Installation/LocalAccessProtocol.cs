using System;
using System.IO;
using System.Text;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Shared.Installation
{
    // Only the fixed Launcher and the current game use this channel. No MCP arguments or credentials.
    internal enum AccessAction : byte { FirstRead = 1, FirstControl, Read, Control, Revoke, Reconnect }
    internal enum AccessResult : byte { Applied = 1, AlreadyConfigured, NotConnected, Busy, Unconfirmed, Denied, ProfileLimit }

    internal static class LocalAccessProtocol
    {
        private const byte Version = 1;
        internal const int RequestSize = 2 + 64;
        internal static string PipeName(string environment, int processId) =>
            "skylineslink-access-" + processId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + environment;

        internal static bool IsFirstUse(this AccessAction action) =>
            action is AccessAction.FirstRead or AccessAction.FirstControl;

        internal static GrantScope? RequestedScope(this AccessAction action) => action switch
        {
            AccessAction.FirstRead or AccessAction.Read => GrantScope.Read,
            AccessAction.FirstControl or AccessAction.Control => AuthorizationState.LocalControl,
            AccessAction.Revoke => GrantScope.None,
            AccessAction.Reconnect => null,
            _ => throw new InvalidDataException("Unknown connection request.")
        };

        // Profile identifiers have already passed the same 1..64 ASCII rule at both endpoints.
        internal static byte[] Encode(AccessAction action, string profile)
        {
            var request = new byte[RequestSize];
            request[0] = Version;
            request[1] = (byte)action;
            Encoding.ASCII.GetBytes(profile, 0, profile.Length, request, 2);
            return request;
        }

        internal static (AccessAction Action, string Profile) Decode(byte[] request)
        {
            if (request.Length != RequestSize || request[0] != Version ||
                request[1] < (byte)AccessAction.FirstRead || request[1] > (byte)AccessAction.Reconnect)
                throw new InvalidDataException("Unknown connection request.");
            for (int i = 2; i < request.Length; i++)
                if (request[i] > 127) throw new InvalidDataException("Invalid profile encoding.");
            return ((AccessAction)request[1], Encoding.ASCII.GetString(request, 2, RequestSize - 2).TrimEnd('\0'));
        }
    }
}
