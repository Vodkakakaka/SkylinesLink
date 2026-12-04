using System;
using System.Globalization;
using System.Threading.Tasks;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;

namespace SkylinesLink.Application.Simulation
{
    public enum LoadSubmission { Busy, Stopped, NotStarted, Submitted, Unknown }
    public enum NativeLoadTaskState { NotStarted, Running, RanToCompletion, Faulted, Cancelled, Unknown }
    public enum LoadTargetMatch { Unknown, Different, IdentityOnly, Exact }
    public enum LoadObservationEnd { Open, Expired, Interrupted, OwnerStopped }

    /// <summary>实际 Load Task 结束后的普通值；Task 正常结束与它返回的 bool 分别保留。</summary>
    public sealed class NativeLoadCompletion
    {
        public NativeLoadCompletion(NativeLoadTaskState physicalTaskState, bool? loadReturnValue)
        {
            if (physicalTaskState != NativeLoadTaskState.RanToCompletion && physicalTaskState != NativeLoadTaskState.Faulted && physicalTaskState != NativeLoadTaskState.Cancelled)
                throw new ArgumentException("A physical terminal state is required.");
            CheckReturnValue(physicalTaskState, loadReturnValue);
            PhysicalTaskState = physicalTaskState; LoadReturnValue = loadReturnValue;
        }
        public NativeLoadTaskState PhysicalTaskState { get; }
        public bool? LoadReturnValue { get; }
        internal static void CheckReturnValue(NativeLoadTaskState state, bool? value)
        {
            if (!Enum.IsDefined(typeof(NativeLoadTaskState), state) || (state == NativeLoadTaskState.RanToCompletion) != value.HasValue)
                throw new ArgumentException("Load return value does not match physical Task state.");
        }
    }

    /// <summary>稳定加载来源与可核验的内容版本。新建配置属于原始意图。</summary>
    public sealed class LoadTarget : OperationTarget
    {
        private const string CloudPrefix = "cloud:";
        public const string ReferenceProviderId = "reference";
        public LoadTarget(string providerId, string assetId, string? contentVersion)
            : this(providerId, assetId, contentVersion, null) { }

        private LoadTarget(string providerId, string assetId, string? contentVersion, NewGameConfiguration? newGame)
        {
            CheckIdentity(providerId); CheckIdentity(assetId);
            if (contentVersion != null) CheckIdentity(contentVersion);
            ProviderId = providerId; AssetId = assetId; ContentVersion = contentVersion;
            NewGame = newGame;
        }
        public string ProviderId { get; }
        public string AssetId { get; }
        public string? ContentVersion { get; }
        public NewGameConfiguration? NewGame { get; }
        public bool IsNativeContinue => ProviderId == "native-continue";
        public bool IsNativeNewGame => ProviderId == "native-new-game";
        public bool IsCloudSave => ProviderId.StartsWith(CloudPrefix, StringComparison.Ordinal);
        public bool IsReferenceSave => ProviderId == ReferenceProviderId;
        public string? CloudStorage => IsCloudSave ? ProviderId.Substring(CloudPrefix.Length) : null;

        public static LoadTarget NativeNewGame(string metadataAssetId, string dataAssetId, NewGameConfiguration configuration)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            SaveArtifactProof.ValidateAssetId(dataAssetId);
            return new LoadTarget("native-new-game", metadataAssetId, dataAssetId,
                configuration ?? throw new ArgumentNullException(nameof(configuration)));
        }

        public static LoadTarget NativeContinue(string metadataAssetId, string candidateVersion)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            AuthorizationState.ValidateHex(candidateVersion);
            return new LoadTarget("native-continue", metadataAssetId, candidateVersion);
        }
        public static LoadTarget SelectedLocalSave(string metadataAssetId)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            return new LoadTarget("local", metadataAssetId, null);
        }

        public static LoadTarget SelectedCloudSave(string metadataAssetId, string storage, string? candidateVersion = null)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            CheckIdentity(storage);
            if (candidateVersion != null) AuthorizationState.ValidateHex(candidateVersion);
            return new LoadTarget(CloudProviderId(storage), metadataAssetId, candidateVersion);
        }

        public static LoadTarget SelectedReferenceSave(string metadataAssetId, string candidateVersion)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            AuthorizationState.ValidateHex(candidateVersion);
            return new LoadTarget(ReferenceProviderId, metadataAssetId, candidateVersion);
        }

        public static string CloudProviderId(string storage) => CloudPrefix + storage;

        public static LoadTarget ExactLocalSave(string metadataAssetId, string sha256, long bytes)
        {
            SaveArtifactProof.ValidateAssetId(metadataAssetId);
            AuthorizationState.ValidateHex(sha256);
            if (bytes < 1 || bytes > AuthorizationState.MaximumCounter) throw new ArgumentOutOfRangeException(nameof(bytes));
            return new LoadTarget("local", metadataAssetId, sha256 + "." + bytes.ToString(CultureInfo.InvariantCulture));
        }

        public bool TryReadLocalSaveVersion(out string sha256, out long bytes)
        {
            sha256 = string.Empty;
            bytes = 0;
            var value = ContentVersion;
            if (ProviderId != "local" || value == null || value.Length <= 65 || value[64] != '.' || value[65] == '0' ||
                !long.TryParse(value.Substring(65), NumberStyles.None, CultureInfo.InvariantCulture, out bytes) ||
                bytes < 1 || bytes > AuthorizationState.MaximumCounter) return false;
            sha256 = value.Substring(0, 64);
            try { AuthorizationState.ValidateHex(sha256); return true; }
            catch (ArgumentException) { return false; }
        }

        public bool SameIdentity(LoadTarget other) => ProviderId == other.ProviderId && AssetId == other.AssetId;
        internal static void CheckIdentity(string value)
        {
            // 与契约 Identity 的 Unicode scalar 语义一致；空白不额外收窄合法身份，孤立代理项不是标量。
            if (string.IsNullOrEmpty(value)) throw new ArgumentException("A bounded stable identity is required.");
            int scalars = 0;
            for (int i = 0; i < value.Length; i++)
            {
                if (++scalars > 128) throw new ArgumentException("A bounded stable identity is required.");
                if (char.IsHighSurrogate(value[i]))
                { if (++i >= value.Length || !char.IsLowSurrogate(value[i])) throw new ArgumentException("A valid scalar identity is required."); }
                else if (char.IsLowSurrogate(value[i])) throw new ArgumentException("A valid scalar identity is required.");
            }
        }
    }

    public sealed class NewGameConfiguration : IEquatable<NewGameConfiguration>
    {
        public NewGameConfiguration(string? cityName, string? themeId, string modeId, bool leftHandTraffic, bool naturalDisasters)
        {
            if (cityName != null) LoadTarget.CheckIdentity(cityName);
            if (themeId != null) LoadTarget.CheckIdentity(themeId);
            LoadTarget.CheckIdentity(modeId);
            CityName = cityName; ThemeId = themeId; ModeId = modeId;
            LeftHandTraffic = leftHandTraffic; NaturalDisasters = naturalDisasters;
        }

        public string? CityName { get; }
        public string? ThemeId { get; }
        public string ModeId { get; }
        public bool LeftHandTraffic { get; }
        public bool NaturalDisasters { get; }

        public bool Equals(NewGameConfiguration? other) => other != null &&
            CityName == other.CityName && ThemeId == other.ThemeId && ModeId == other.ModeId &&
            LeftHandTraffic == other.LeftHandTraffic && NaturalDisasters == other.NaturalDisasters;
        public override bool Equals(object? value) => Equals(value as NewGameConfiguration);
        public override int GetHashCode() => (CityName, ThemeId, ModeId, LeftHandTraffic, NaturalDisasters).GetHashCode();
    }

    public sealed class LoadIntent
    {
        public LoadIntent(string transitionId, LoadTarget target, WorldContextSnapshot source)
        {
            LoadTarget.CheckIdentity(transitionId);
            TransitionId = transitionId; Target = target ?? throw new ArgumentNullException(nameof(target));
            Source = source ?? throw new ArgumentNullException(nameof(source));
        }
        public string TransitionId { get; }
        public LoadTarget Target { get; }
        public WorldContextSnapshot Source { get; }
    }

    public sealed class LoadStart
    {
        private LoadStart(LoadSubmission submission, LoadTarget? boundTarget, Task<NativeLoadCompletion>? completion)
        { Submission = submission; BoundTarget = boundTarget; NativeCompletion = completion; }
        public LoadSubmission Submission { get; }
        // 这是可信端口在提交时核实的值，不得把请求 expected version 原样当作读取证据。
        public LoadTarget? BoundTarget { get; }
        // 这是普通事实通知，不是原生句柄；实际 Task<bool> 仅由 Runtime 持有，不能被客户端取消。
        public Task<NativeLoadCompletion>? NativeCompletion { get; }
        public static LoadStart Rejected(LoadSubmission reason)
        {
            if (reason != LoadSubmission.Busy && reason != LoadSubmission.Stopped && reason != LoadSubmission.NotStarted && reason != LoadSubmission.Unknown)
                throw new ArgumentOutOfRangeException(nameof(reason));
            return new LoadStart(reason, null, null);
        }
        public static LoadStart Submitted(LoadTarget? boundTarget, Task<NativeLoadCompletion> completion) =>
            new LoadStart(LoadSubmission.Submitted, boundTarget,
                completion ?? throw new ArgumentNullException(nameof(completion)));
    }

    /// <summary>仅由正常提交阶段消费；不接收客户端取消令牌。实际线程与原生 Task 归适配器。</summary>
    public interface INativeLoadPort { LoadStart TryBegin(LoadIntent intent); }

    public sealed class LoadReadyObservation
    {
        public LoadReadyObservation(WorldContextSnapshot context, LoadTarget? actualTarget, string? correlatedTransitionId,
            LocalSaveVersion? continueSaveVersion = null)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            if (context.State != "ready") throw new ArgumentException("A verified ready observation is required.");
            if (correlatedTransitionId != null) LoadTarget.CheckIdentity(correlatedTransitionId);
            if (continueSaveVersion != null && (correlatedTransitionId == null || actualTarget?.IsNativeContinue != true ||
                continueSaveVersion.MetadataAssetId != actualTarget.AssetId || continueSaveVersion.MetadataAssetId != context.SourceSaveAssetId))
                throw new ArgumentException("The local package must belong to this correlated Continue.", nameof(continueSaveVersion));
            ActualTarget = actualTarget; CorrelatedTransitionId = correlatedTransitionId;
            this.continueSaveVersion = continueSaveVersion;
        }
        public WorldContextSnapshot Context { get; }
        public LoadTarget? ActualTarget { get; }
        private readonly LocalSaveVersion? continueSaveVersion;

        internal LocalSaveVersion? ReadLocalSaveVersion()
        {
            if (!Context.IsLocalSaveSource) return null;
            if (continueSaveVersion != null) return continueSaveVersion;
            // Selected local loads already carry the verified package in their bound target.
            if (CorrelatedTransitionId == null || ActualTarget is not { } target || Context.SourceSaveAssetId != target.AssetId ||
                !target.TryReadLocalSaveVersion(out string sha256, out long bytes)) return null;
            return new LocalSaveVersion(target.AssetId, bytes, sha256);
        }
        // 只有可信适配器具备本次调用关联证据才填写；同资产、时间先后或当前 pending 均不充分。
        public string? CorrelatedTransitionId { get; }
    }

    public sealed class LoadTransitionSnapshot
    {
        internal LoadTransitionSnapshot(LoadSubmission submission, NativeLoadTaskState physicalTaskState, bool? loadReturnValue, LoadTargetMatch targetMatch,
            bool isCurrent, LoadReadyObservation? correlatedReady, LoadObservationEnd observationEnd, WorldContextSnapshot? observationContext)
        {
            Submission = submission; PhysicalTaskState = physicalTaskState; LoadReturnValue = loadReturnValue; TargetMatch = targetMatch; IsObservationCurrent = isCurrent;
            this.correlatedReady = correlatedReady; ObservationEnd = observationEnd;
            ObservationContext = observationContext;
        }
        public LoadSubmission Submission { get; }
        public NativeLoadTaskState PhysicalTaskState { get; }
        public bool? LoadReturnValue { get; }
        public LoadTargetMatch TargetMatch { get; }
        public bool IsObservationCurrent { get; }
        public bool CurrentTargetProven => IsObservationCurrent && TargetMatch == LoadTargetMatch.Exact;
        public bool CorrelatedTargetReady => correlatedReady != null;
        public bool HistoricalCompletionProven => CompletedLoad != null;
        private readonly LoadReadyObservation? correlatedReady;
        internal WorldContextSnapshot? CorrelatedReadyContext => correlatedReady?.Context;
        internal LoadReadyObservation? CompletedLoad => LoadReturnValue == true ? correlatedReady : null;
        public LoadObservationEnd ObservationEnd { get; }
        public WorldContextSnapshot? ObservationContext { get; }
    }

    /// <summary>单次操作的有界普通值证据。没有原生对象、计时器、全局表或第二 journal。</summary>
    public sealed class LoadTransition
    {
        private readonly object sync = new object();
        private readonly LoadIntent intent;
        private bool started;
        private LoadStart start = LoadStart.Rejected(LoadSubmission.NotStarted);
        private NativeLoadTaskState physicalTaskState = NativeLoadTaskState.NotStarted;
        private bool? loadReturnValue;
        private LoadReadyObservation? latestReady;
        private LoadReadyObservation? correlatedReady;
        private LoadReadyObservation? provenReady;
        private LoadObservationEnd observationEnd;
        private readonly TaskCompletionSource<bool> nativeObservation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public LoadTransition(LoadIntent intent) { this.intent = intent ?? throw new ArgumentNullException(nameof(intent)); }

        public Task NativeObservationCompletion => nativeObservation.Task;
        public LoadTarget? BoundTarget { get { lock (sync) return start.BoundTarget; } }
        public LoadSubmission Submission { get { lock (sync) return start.Submission; } }

        // 调用者须先完成 Operations 的受理/提交守卫；本类型不复制授权或 durable intent 机制。
        public void Start(INativeLoadPort port)
        {
            if (port == null) throw new ArgumentNullException(nameof(port));
            lock (sync)
            {
                if (started) throw new InvalidOperationException("Transition has already attempted submission.");
                started = true;
                physicalTaskState = NativeLoadTaskState.Unknown;
                start = LoadStart.Rejected(LoadSubmission.Unknown);
            }
            LoadStart receipt = port.TryBegin(intent);
            lock (sync)
            {
                start = receipt;
                physicalTaskState = receipt.Submission == LoadSubmission.Submitted ? NativeLoadTaskState.Running :
                    receipt.Submission == LoadSubmission.Unknown ? NativeLoadTaskState.Unknown : NativeLoadTaskState.NotStarted;
                AccumulateProof();
            }
            if (receipt.NativeCompletion != null) _ = ObserveNativeAsync(receipt.NativeCompletion);
            else if (receipt.Submission != LoadSubmission.Unknown) nativeObservation.TrySetResult(true);
        }

        private async Task ObserveNativeAsync(Task<NativeLoadCompletion> completion)
        {
            NativeLoadCompletion? terminal;
            try { terminal = await completion.ConfigureAwait(false); }
            catch { terminal = null; }
            lock (sync)
            {
                physicalTaskState = terminal?.PhysicalTaskState ?? NativeLoadTaskState.Unknown;
                loadReturnValue = terminal?.LoadReturnValue;
                AccumulateProof();
            }
            nativeObservation.TrySetResult(true);
        }

        public bool ObserveReady(LoadReadyObservation observation)
        {
            if (observation == null) throw new ArgumentNullException(nameof(observation));
            lock (sync)
            {
                if (observationEnd != LoadObservationEnd.Open || observation.Context.InstanceId != intent.Source.InstanceId) return false;
                if (latestReady == null || observation.Context.Generation >= latestReady.Context.Generation) latestReady = observation;
                if (started && observation.Context.Generation > intent.Source.Generation && observation.CorrelatedTransitionId == intent.TransitionId &&
                    observation.ActualTarget != null && intent.Target.SameIdentity(observation.ActualTarget) &&
                    (intent.Target.ContentVersion == null || intent.Target.ContentVersion == observation.ActualTarget.ContentVersion))
                    correlatedReady = observation;
                AccumulateProof();
                return true;
            }
        }

        public void EndObservation(LoadObservationEnd reason)
        {
            if (reason != LoadObservationEnd.Expired && reason != LoadObservationEnd.Interrupted && reason != LoadObservationEnd.OwnerStopped)
                throw new ArgumentOutOfRangeException(nameof(reason));
            lock (sync) { if (observationEnd == LoadObservationEnd.Open) observationEnd = reason; }
        }

        public LoadTransitionSnapshot Read(WorldContextSnapshot current)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            lock (sync)
            {
                LoadTarget effectiveTarget = EffectiveTarget();
                LoadTargetMatch match = Match(effectiveTarget, latestReady?.ActualTarget);
                bool isCurrent = latestReady != null && current.State == "ready" && current.InstanceId == latestReady.Context.InstanceId &&
                    current.Generation == latestReady.Context.Generation;
                return new LoadTransitionSnapshot(start.Submission, physicalTaskState, loadReturnValue, match, isCurrent, provenReady,
                    observationEnd, latestReady?.Context);
            }
        }

        private LoadTarget EffectiveTarget() => intent.Target.ContentVersion == null && start.BoundTarget != null &&
            intent.Target.SameIdentity(start.BoundTarget) ? start.BoundTarget : intent.Target;

        private void AccumulateProof()
        {
            if (provenReady != null || correlatedReady == null || start.Submission != LoadSubmission.Submitted) return;
            var target = EffectiveTarget();
            if (Match(target, correlatedReady.ActualTarget) == LoadTargetMatch.Exact && Match(target, start.BoundTarget) == LoadTargetMatch.Exact)
                provenReady = correlatedReady;
        }

        private static LoadTargetMatch Match(LoadTarget expected, LoadTarget? actual)
        {
            if (actual == null) return LoadTargetMatch.Unknown;
            if (!expected.SameIdentity(actual)) return LoadTargetMatch.Different;
            if (expected.ContentVersion == null || actual.ContentVersion == null) return LoadTargetMatch.IdentityOnly;
            return expected.ContentVersion == actual.ContentVersion ? LoadTargetMatch.Exact : LoadTargetMatch.Different;
        }
    }
}
