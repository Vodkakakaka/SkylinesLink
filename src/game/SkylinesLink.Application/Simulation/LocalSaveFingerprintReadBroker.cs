using System;
using System.Globalization;
using Newtonsoft.Json.Linq;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Simulation
{
    public sealed class LocalSaveFingerprintCapture
    {
        public LocalSaveFingerprintCapture(WorldContextSnapshot scope, string metadataAssetId, long maximumBytes,
            Func<Action, (long Bytes, string Sha256)> readPackage)
        {
            Scope = scope;
            MetadataAssetId = metadataAssetId;
            MaximumBytes = maximumBytes;
            ReadPackage = readPackage ?? throw new ArgumentNullException(nameof(readPackage));
        }

        public WorldContextSnapshot Scope { get; }
        internal string MetadataAssetId { get; }
        internal long MaximumBytes { get; }
        internal Func<Action, (long Bytes, string Sha256)> ReadPackage { get; }
    }

    public sealed class LocalSaveFingerprintReadBroker : ScopedReadBroker<LocalSaveFingerprintQuery, LocalSaveFingerprintCapture>
    {
        public LocalSaveFingerprintReadBroker(WorldContextTracker context) : base(context, null, allowMenu: true) { }

        public ReadLease Capture(LocalSaveFingerprintQuery query) => Request(query);

        public static JToken UnavailableResult(string reason) => ContractCodec.EncodeLocalSaveFingerprintResult(
            new LocalSaveFingerprintResultUnavailable { Kind = "unavailable", Reason = reason });

        private protected override bool SameQuery(LocalSaveFingerprintQuery current, LocalSaveFingerprintQuery requested) =>
            current.MetadataAssetId == requested.MetadataAssetId && current.MaximumBytes == requested.MaximumBytes;
        private protected override bool MatchesCapture(LocalSaveFingerprintQuery query, LocalSaveFingerprintCapture capture) =>
            query.MetadataAssetId == capture.MetadataAssetId && query.MaximumBytes == capture.MaximumBytes;
        private protected override WorldContextSnapshot ScopeOf(LocalSaveFingerprintCapture capture) => capture.Scope;
        private protected override bool HasResultScope(JToken result) => (string?)result["kind"] == "found";
        private protected override JToken Unavailable(string reason) => UnavailableResult(reason);

        private protected override JToken Encode(LocalSaveFingerprintCapture capture, CaptureWork work)
        {
            // The scoped publisher owns the single IO read and shares the resulting value.
            var identity = capture.ReadPackage(() => RequirePublicationNeeded(work));
            if (identity.Bytes <= 0 || identity.Bytes > capture.MaximumBytes)
                throw new InvalidOperationException("The save package exceeds the requested read budget.");
            AuthorizationState.ValidateHex(identity.Sha256);
            return ContractCodec.EncodeLocalSaveFingerprintResult(new LocalSaveFingerprintResultFound
            {
                Kind = "found",
                MetadataAssetId = capture.MetadataAssetId,
                Fingerprint = new LocalSaveFingerprintResultFoundFingerprint { Bytes = identity.Bytes, Sha256 = identity.Sha256 },
                Scope = new LocalSaveFingerprintResultFoundScope { InstanceId = capture.Scope.InstanceId,
                    Generation = capture.Scope.Generation.ToString(CultureInfo.InvariantCulture), GameState = capture.Scope.State }
            });
        }
    }
}
