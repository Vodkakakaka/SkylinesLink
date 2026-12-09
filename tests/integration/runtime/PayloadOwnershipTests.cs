using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Operations;
using SkylinesLink.Mod.Connection;

namespace SkylinesLink.RuntimeProbe
{
    internal static class PayloadOwnershipTests
    {
        internal static async Task<int> RunAsync()
        {
            int checks = 0;
            void Check(bool value, string name) { Program.Assert(value, name); checks++; }
            Program.Stage = "payload ownership and capacity";
            var budget = new CapacityBudget(2, 16);
            using (var first = budget.TryReserve(8)!)
            using (var second = budget.TryReserve(8)!)
            {
                Check(budget.TryReserve(1) == null, "capacity gate rejects without waiter");
                first.Dispose(); first.Dispose();
                Check(budget.Read().Count == 1 && budget.Read().Capacity == 8, "reservation releases once");
            }
            Check(budget.Read().Count == 0 && budget.Read().PeakCapacity == 16, "capacity peak survives release");
            using (var shared = budget.TryReserve(5)!)
            using (var remaining = budget.TryReserve(7)!)
            {
                await Program.MustComplete(Task.WhenAll(Task.Run(shared.Dispose), Task.Run(shared.Dispose)));
                var usage = budget.Read();
                Check(usage.Count == 1 && usage.Capacity == 7, "concurrent disposal releases only the original reservation");
            }
            Check(budget.TryReserve(17) == null && budget.Read().Capacity == 0, "single oversized payload refused without a charge");

            var limits = Program.Limits();
            var frameBudget = new CapacityBudget(1, limits.MaximumPayloadBytes);
            using (var destination = new DelayedWriteStream())
            using (var cancellation = new CancellationTokenSource())
            {
                Task send = FrameCodec.WriteAsync(destination, new JObject { ["value"] = "失败🚆" }, limits, cancellation.Token, frameBudget);
                await Program.MustComplete(destination.Entered.Task);
                Check(frameBudget.Read().Count == 1 && frameBudget.Read().Capacity > 0, "the actual send owns one shared capacity reservation");
                cancellation.Cancel();
                Check(!send.IsCompleted && frameBudget.Read().Count == 1 && destination.FirstByte == (byte)'{',
                    "cancellation retains the actual in-flight buffer until the write returns");
                using (var other = new MemoryStream())
                {
                    try { await FrameCodec.WriteAsync(other, new JObject { ["value"] = "other" }, limits, CancellationToken.None, frameBudget); throw new InvalidOperationException("Expected shared capacity denial."); }
                    catch (PipeProtocolException error) when (error.Code == "PAYLOAD_BUDGET") { checks++; }
                    Check(other.Length == 0, "shared denial writes no frame prefix");
                }
                destination.Complete(); await Program.MustComplete(send);
                Check(frameBudget.Read().Count == 0 && frameBudget.Read().Capacity == 0 && destination.FirstByte == 0,
                    "actual send completion clears the buffer and releases capacity");
            }
            using (var failed = new DelayedWriteStream())
            {
                Task send = FrameCodec.WriteAsync(failed, new JObject { ["value"] = "data" }, limits, CancellationToken.None, frameBudget);
                await Program.MustComplete(failed.Entered.Task);
                failed.Fail();
                try { await Program.MustComplete(send); throw new InvalidOperationException("Expected failed send."); }
                catch (IOException) { checks++; }
                Check(frameBudget.Read().Count == 0 && failed.FirstByte == 0, "failed actual send clears the buffer and drains capacity");
            }
            using (var wire = new MemoryStream())
            {
                await FrameCodec.WriteAsync(wire, new JObject { ["value"] = "data" }, limits, CancellationToken.None);
                wire.Position = 0;
                using (var held = frameBudget.TryReserve(1)!)
                {
                    try { await FrameCodec.ReadAsync(wire, limits, limits.FrameTimeout, CancellationToken.None, frameBudget); throw new InvalidOperationException("Expected shared read denial."); }
                    catch (PipeProtocolException error) when (error.Code == "PAYLOAD_BUDGET") { checks++; }
                    Check(wire.Position == FrameCodec.HeaderLength, "read gate runs after bounded header before payload consumption");
                }
                wire.SetLength(wire.Length - 1);
                wire.Position = 0;
                try { await FrameCodec.ReadAsync(wire, limits, limits.FrameTimeout, CancellationToken.None, frameBudget); throw new InvalidOperationException("Expected truncated source."); }
                catch (PipeProtocolException error) when (error.Code == "TRUNCATED_FRAME") { checks++; }
                Check(frameBudget.Read().Capacity == 0, "truncated payload releases reserved capacity");
            }
            Check(frameBudget.Read().Count == 0, "all payload fixture ownership released");
            return checks;
        }

        private sealed class DelayedWriteStream : Stream
        {
            private readonly TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private int writes;
            private byte[]? observed;
            internal readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal byte FirstByte => observed![0];
            internal void Complete() => done.TrySetResult(true);
            internal void Fail() => done.TrySetException(new IOException("Synthetic send failed."));
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellation)
            {
                if (++writes == 1) return Task.CompletedTask;
                observed = buffer; Entered.TrySetResult(true); return done.Task;
            }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken cancellation) => Task.CompletedTask;
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
