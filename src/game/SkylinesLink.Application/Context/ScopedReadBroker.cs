using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SkylinesLink.Application.Context
{
    /// <summary>当前加载范围内共享一次有界采样及其发布寿命。</summary>
    public abstract class ScopedReadBroker<TQuery, TCapture> where TCapture : class
    {
        private const int MaximumConsumers = 8;
        private readonly object sync = new object();
        private readonly WorldContextTracker context;
        private readonly Func<Action, Task> publishWorker;
        private readonly bool allowMenu;
        private volatile CaptureWork? active;
        private bool stopped;

        private protected ScopedReadBroker(WorldContextTracker context, Func<Action, Task>? publishWorker, bool allowMenu = false)
        {
            this.context = context ?? throw new ArgumentNullException(nameof(context));
            this.publishWorker = publishWorker ?? (action => Task.Run(action));
            this.allowMenu = allowMenu;
        }

        public Task WhenIdle { get { lock (sync) return active?.Ended.Task ?? Task.CompletedTask; } }

        private protected ReadLease Request(TQuery query)
        {
            lock (sync)
            {
                if (stopped || context.IsStopped) return Immediate("STOPPED");
                var scope = context.Read();
                if (!CanReadState(scope.State)) return Immediate(scope.State == "menu" ? "MENU" :
                    scope.State == "loading" ? "LOADING" : "SOURCE_UNAVAILABLE");
                if (active != null && (active.Phase == CapturePhase.Publishing || active.AddedConsumers == MaximumConsumers ||
                    !active.Scope.SameScope(scope) || !SameQuery(active.Query, query))) return Immediate("BUSY");
                if (active == null) active = new CaptureWork(this, scope, query);
                var lease = new ReadLease(this, active);
                active.Slots[active.AddedConsumers++] = lease;
                return lease;
            }
        }

        /// <summary>仅游戏线程认领；成功认领必须报告Complete或Fail，即使所有消费者已取消。</summary>
        public bool TryClaim(out CaptureWork? work) => TryClaim(null, out work);

        // Interval readers sample the first point while the request is pending,
        // so a cancelled wait never holds a native claim until the second point.
        private protected CaptureWork? PendingCapture
        {
            get
            {
                if (active == null) return null;
                lock (sync) return !stopped && active?.Phase == CapturePhase.Pending ? active : null;
            }
        }

        private protected bool TryClaim(CaptureWork? expected, out CaptureWork? work)
        {
            if (active == null) { work = null; return false; }
            CaptureWork? invalid = null;
            lock (sync)
            {
                work = active;
                if (stopped || work == null || work.Phase != CapturePhase.Pending ||
                    expected != null && !ReferenceEquals(expected, work)) { work = null; return false; }
                if (context.IsStopped || !work.Scope.SameScope(context.Read()))
                {
                    work.Failure = context.IsStopped ? "STOPPED" : "SCOPE_CHANGED";
                    work.Phase = CapturePhase.Publishing; invalid = work; work = null;
                }
                else { work.Phase = CapturePhase.Capturing; return true; }
            }
            StartPublisher(invalid!);
            return false;
        }

        public void Complete(CaptureWork work, TCapture capture)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            lock (sync)
            {
                RequireClaim(work);
                if (work.Scope.SameScope(ScopeOf(capture)) && MatchesCapture(work.Query, capture)) work.Capture = capture;
                else work.Failure = "SCOPE_CHANGED";
                work.Phase = CapturePhase.Publishing;
            }
            StartPublisher(work);
        }

        public void Fail(CaptureWork work, string reason)
        {
            lock (sync)
            {
                RequireClaim(work);
                work.Failure = reason ?? "CAPTURE_FAILED";
                work.Phase = CapturePhase.Publishing;
            }
            StartPublisher(work);
        }

        /// <summary>发送线程在冻结响应前调用；同代身份富化不使已采样事实失效。</summary>
        public JToken GetCurrentResult(JToken result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!HasResultScope(result)) return result;
            var scope = result["scope"];
            string? instance = (string?)scope?["instanceId"];
            string? generationText = (string?)scope?["generation"];
            bool parsed = long.TryParse(generationText, NumberStyles.None, CultureInfo.InvariantCulture, out long generation);
            lock (sync)
            {
                if (stopped || context.IsStopped) return Unavailable("STOPPED");
                var current = context.Read();
                if (!parsed || !CanReadState(current.State) || current.Generation != generation || current.InstanceId != instance)
                    return Unavailable("SCOPE_CHANGED");
                return result;
            }
        }

        public void Stop()
        {
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                var work = active;
                if (work == null) return;
                // Dispose only cancels each consumer. A claimed native capture or
                // scheduled publisher remains active until its real completion.
                foreach (var lease in work.Slots) lease?.Dispose();
                work.PublishingLease?.Dispose();
            }
        }

        private void StartPublisher(CaptureWork work)
        {
            lock (sync)
            {
                if (!ReferenceEquals(active, work)) return;
                if (!HasConsumers(work)) { Finish(work, null); return; }
            }
            Task publisher;
            try { publisher = publishWorker(() => Publish(work)) ?? throw new InvalidOperationException("A publisher task is required."); }
            catch { Finish(work, "CAPTURE_FAILED"); return; }
            publisher.ContinueWith(done =>
            {
                if (done.IsFaulted) _ = done.Exception;
                Finish(work, done.IsFaulted || done.IsCanceled ? "CAPTURE_FAILED" : null);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void Publish(CaptureWork work)
        {
            JToken? encoded = null;
            for (int index = 0; index < work.Slots.Length; index++)
            {
                ReadLease? lease;
                TCapture? capture;
                string? reason;
                lock (sync)
                {
                    lease = work.Slots[index]; work.Slots[index] = null;
                    if (lease == null) continue;
                    work.PublishingLease = lease;
                    capture = work.Capture;
                    reason = ScopeFailure(work) ?? work.Failure;
                }
                if (!lease.IsCancelled)
                {
                    JToken result;
                    if (reason != null) result = Unavailable(reason);
                    else
                    {
                        encoded ??= Encode(capture!, work);
                        // Each consumer owns its DOM. The final slot can take the encoded original.
                        result = index + 1 == work.AddedConsumers ? encoded : encoded.DeepClone();
                    }
                    lease.TryComplete(GetCurrentResult(result));
                }
                // Keep the current lease owned if encoding throws. Finish sees
                // it after the real publisher faults and terminates its waiter.
                lock (sync) work.PublishingLease = null;
            }
        }

        private void Finish(CaptureWork work, string? failure)
        {
            lock (sync)
            {
                if (!ReferenceEquals(active, work)) return;
                if (failure != null) failure = ScopeFailure(work) ?? failure;
                foreach (var lease in work.Slots)
                    if (lease != null && !lease.IsCancelled)
                        lease.TryComplete(Unavailable(failure ?? "CAPTURE_FAILED"));
                if (work.PublishingLease != null && !work.PublishingLease.IsCancelled)
                    work.PublishingLease.TryComplete(Unavailable(failure ?? "CAPTURE_FAILED"));
                Array.Clear(work.Slots, 0, work.Slots.Length);
                work.PublishingLease = null; work.Capture = null;
                // Observers must never see idle while the actual worker is still
                // responsible for a capture, result or consumer reference.
                work.Ended.TrySetResult(true);
                active = null;
            }
        }

        private string? ScopeFailure(CaptureWork work) => stopped || context.IsStopped ? "STOPPED" :
            work.Scope.SameScope(context.Read()) ? null : "SCOPE_CHANGED";

        // Long IO reads recheck demand on their worker while the publisher owns the slot.
        private protected void RequirePublicationNeeded(CaptureWork work)
        {
            lock (sync)
                if (ScopeFailure(work) != null || !HasConsumers(work)) throw new OperationCanceledException();
        }

        private void Cancel(CaptureWork work)
        {
            lock (sync)
            {
                if (!ReferenceEquals(active, work) || work.Phase != CapturePhase.Pending || HasConsumers(work)) return;
                Array.Clear(work.Slots, 0, work.Slots.Length);
                work.Ended.TrySetResult(true); active = null;
            }
        }

        private static bool HasConsumers(CaptureWork work)
        {
            foreach (var lease in work.Slots) if (lease != null && !lease.IsCancelled) return true;
            return work.PublishingLease != null && !work.PublishingLease.IsCancelled;
        }

        private void RequireClaim(CaptureWork work)
        {
            if (work == null || !ReferenceEquals(work.Owner, this) || !ReferenceEquals(active, work) || work.Phase != CapturePhase.Capturing)
                throw new InvalidOperationException("The claimed native capture must be reported exactly once.");
        }

        private protected virtual bool CanReadState(string state) => state == "ready" || allowMenu && state == "menu";
        private ReadLease Immediate(string reason) => ReadLease.Completed(Unavailable(reason));

        private protected virtual bool SameQuery(TQuery current, TQuery requested) => true;
        private protected virtual bool MatchesCapture(TQuery query, TCapture capture) => true;
        private protected abstract WorldContextSnapshot ScopeOf(TCapture capture);
        private protected abstract bool HasResultScope(JToken result);
        private protected abstract JToken Encode(TCapture capture, CaptureWork work);
        private protected abstract JToken Unavailable(string reason);

        internal enum CapturePhase { Pending, Capturing, Publishing }
        public sealed class CaptureWork
        {
            internal CaptureWork(ScopedReadBroker<TQuery, TCapture> owner, WorldContextSnapshot scope, TQuery query)
            { Owner = owner; Scope = scope; Query = query; }
            public WorldContextSnapshot Scope { get; }
            public TQuery Query { get; }
            internal readonly ScopedReadBroker<TQuery, TCapture> Owner;
            internal readonly TaskCompletionSource<bool> Ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly ReadLease?[] Slots = new ReadLease?[MaximumConsumers];
            internal int AddedConsumers;
            internal CapturePhase Phase;
            internal TCapture? Capture;
            internal string? Failure;
            internal ReadLease? PublishingLease;
        }

        public sealed class ReadLease : IDisposable
        {
            private readonly TaskCompletionSource<JToken> completion = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            private ScopedReadBroker<TQuery, TCapture>? owner;
            private CaptureWork? work;
            private int cancelled;
            internal ReadLease(ScopedReadBroker<TQuery, TCapture> owner, CaptureWork work) { this.owner = owner; this.work = work; }
            private ReadLease(JToken result) { completion.TrySetResult(result); }
            internal static ReadLease Completed(JToken result) => new ReadLease(result);
            public Task<JToken> Completion => completion.Task;
            internal bool IsCancelled => Volatile.Read(ref cancelled) != 0;
            internal void TryComplete(JToken result) => completion.TrySetResult(result);
            public void Dispose()
            {
                if (Interlocked.Exchange(ref cancelled, 1) != 0) return;
                completion.TrySetCanceled();
                var current = Interlocked.Exchange(ref owner, null);
                var capture = Interlocked.Exchange(ref work, null);
                if (current != null && capture != null) current.Cancel(capture);
            }
        }
    }
}
