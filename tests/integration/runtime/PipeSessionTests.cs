using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Contracts;
using SkylinesLink.Mod.Connection;

namespace SkylinesLink.RuntimeProbe
{
    internal static partial class RuntimeSelfTests
    {
        internal static async Task<int> CheckPipeSessionLifetimeAsync()
        {
            int before = checks;
            const int deadline = 800;
            var clientLimits = Program.Limits(3000);
            using (var fixture = new Fixture())
            {
                var owner = (await Open(fixture, deadline))!;
                try
                {
                    using (var client = new NamedPipeClientStream(".", owner.Discovery.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                    {
                        Program.Stage = "authenticated pipe survives normal idle between queries";
                        await client.ConnectAsync(3000);
                        await FinishHandshake(client, await BeginHandshake(client, owner, clientLimits), fixture.Token, clientLimits);
                        await QueryAndReadContext(client, "before-idle", clientLimits);
                        await Task.Delay(deadline * 3);
                        Check(owner.Server.AuthenticatedCount == 1 && owner.Server.ConnectedCount == 1,
                            "idle authenticated session retains its bounded connection slot");
                        Check(owner.Server.IngressPayloadUsage.Count == 0 && owner.Server.EgressPayloadUsage.Count == 0,
                            "idle session retains no frame payload");
                        await QueryAndReadContext(client, "after-idle", clientLimits);
                        Program.Stage = "close joins an idle authenticated receiver";
                        var close = owner.CloseAsync();
                        Check(await Task.WhenAny(close, Task.Delay(5000)) == close,
                            "owner close finishes with a client waiting for its next request");
                        await close;
                        Check(owner.Server.ConnectedCount == 0 && owner.Server.AuthenticatedCount == 0,
                            "idle shutdown joins real pipe IO and returns all slots");
                    }
                }
                finally { await owner.CloseAsync(); }
            }

            foreach (bool body in new[] { false, true })
            using (var fixture = new Fixture())
            {
                var owner = (await Open(fixture, deadline))!;
                try
                {
                    using (var client = new NamedPipeClientStream(".", owner.Discovery.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                    using (var frame = new MemoryStream())
                    {
                        Program.Stage = body ? "authenticated half body closes and returns payload" : "authenticated half header closes";
                        await client.ConnectAsync(3000);
                        await FinishHandshake(client, await BeginHandshake(client, owner, clientLimits), fixture.Token, clientLimits);
                        await Query(frame, "partial", clientLimits);
                        byte[] bytes = frame.ToArray();
                        await client.WriteAsync(bytes, 0, body ? FrameCodec.HeaderLength + 1 : 1);
                        await CheckPeerClosed(client);
                        await WaitCount(owner.Server, 0);
                        Check(owner.Server.ConnectedCount == 0 && owner.Server.AuthenticatedCount == 0 &&
                            owner.Server.IngressPayloadUsage.Count == 0 && owner.Server.EgressPayloadUsage.Count == 0,
                            body ? "half body deadline drains real payload and connection" : "first byte starts the incomplete header deadline");
                    }
                }
                finally { await owner.CloseAsync(); }
            }

            using (var fixture = new Fixture())
            {
                var owner = (await Open(fixture, deadline))!;
                try
                {
                    Program.Stage = "zero byte handshake remains bounded";
                    using (var client = new NamedPipeClientStream(".", owner.Discovery.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                    {
                        await client.ConnectAsync(3000);
                        await CheckPeerClosed(client);
                        await WaitCount(owner.Server, 0);
                        Check(owner.Server.ConnectedCount == 0 && owner.Server.AuthenticatedCount == 0,
                            "unauthenticated silence cannot retain a connection slot indefinitely");
                    }
                }
                finally { await owner.CloseAsync(); }
            }
            return checks - before;
        }

        private static async Task QueryAndReadContext(Stream client, string id, PipeLimits limits)
        {
            await Query(client, id, limits);
            var result = await ReadValidatedFrame(client, limits, SchemaIds.WireResult, new RegisteredBinding("system.context", "6"));
            Check((string?)result["requestId"] == id && (string?)result["result"]?["gameState"] == "menu",
                "same authenticated connection returns the actual context for " + id);
        }

        private static async Task CheckPeerClosed(Stream stream)
        {
            var read = stream.ReadAsync(new byte[1], 0, 1);
            if (await Task.WhenAny(read, Task.Delay(3000)) != read)
            {
                stream.Dispose();
                try { await read; } catch (IOException) { } catch (ObjectDisposedException) { }
                throw new InvalidOperationException("Incomplete frame or handshake retained its connection.");
            }
            try { Check(await read == 0, "peer closed without a fabricated response"); }
            catch (IOException) { Check(true, "peer closed the actual pipe"); }
        }
    }
}
