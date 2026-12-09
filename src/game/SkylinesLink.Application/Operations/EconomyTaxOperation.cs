using System;
using SkylinesLink.Application.Context;
using SkylinesLink.Contracts;

namespace SkylinesLink.Application.Operations
{
    public sealed class EconomyTaxTarget : OperationTarget
    {
        public EconomyTaxTarget(string area, int? educationLevel, string? resource, int expectedPercent, int desiredPercent)
        {
            if (area is not ("city" or "residential" or "commercial" or "industrial" or "office") ||
                educationLevel.HasValue && (area != "residential" || educationLevel is < 0 or > 4) ||
                resource != null && (area is "city" or "residential" || string.IsNullOrWhiteSpace(resource) || resource.Length > 80))
                throw new ArgumentException("Invalid tax setting selector.");
            (Area, EducationLevel, Resource, ExpectedPercent, DesiredPercent) =
                (area, educationLevel, resource, expectedPercent, desiredPercent);
        }

        internal EconomyTaxTarget(EconomyTaxCommand value)
            : this(value.Area, checked((int?)value.EducationLevel), value.Resource,
                checked((int)value.ExpectedPercent), checked((int)value.DesiredPercent)) { }

        public string Area { get; }
        public int? EducationLevel { get; }
        public string? Resource { get; }
        public int ExpectedPercent { get; }
        public int DesiredPercent { get; }

        internal bool SameIntent(EconomyTaxTarget other) => Area == other.Area && EducationLevel == other.EducationLevel &&
            Resource == other.Resource && ExpectedPercent == other.ExpectedPercent && DesiredPercent == other.DesiredPercent;

        internal EconomyTaxCommand ToContract() => new() {
            Area = Area, EducationLevel = EducationLevel, Resource = Resource,
            ExpectedPercent = ExpectedPercent, DesiredPercent = DesiredPercent
        };

        internal long? ReadSelected(EconomyTaxObservation observation)
        {
            if (EducationLevel is int level)
                return observation.ResidentialByEducation.Count == 5 ? observation.ResidentialByEducation[level] : null;
            if (Resource is { } resource)
            {
                int index = observation.ResourceNames.IndexOf(resource);
                if (index < 0) return null;
                return Area switch {
                    "commercial" => observation.CommercialByResource[index],
                    "industrial" => observation.IndustrialByResource[index],
                    "office" => observation.OfficeByResource[index],
                    _ => null,
                };
            }

            return Area switch {
                "city" => observation.CityPercent,
                "residential" => observation.ResidentialPercent,
                "commercial" => observation.CommercialPercent,
                "industrial" => observation.IndustrialPercent,
                "office" => observation.OfficePercent,
                _ => null
            };
        }
    }

    public sealed class EconomyTaxFinished : NativeMutationFinished
    {
        public EconomyTaxFinished(string operationId, SubmissionKnowledge submission, string reason, EconomyTaxObservation? observed = null)
            : base(operationId, submission, reason)
        {
            if (observed != null && (submission == SubmissionKnowledge.Unknown ||
                observed.ResidentialByEducation is not { Count: 5 } || observed.ResourceNames is not { Count: <= 64 } ||
                observed.CommercialByResource?.Count != observed.ResourceNames.Count ||
                observed.IndustrialByResource?.Count != observed.ResourceNames.Count ||
                observed.OfficeByResource?.Count != observed.ResourceNames.Count))
                throw new ArgumentException("Invalid tax readback.", nameof(observed));
            Observed = observed;
        }

        public EconomyTaxObservation? Observed { get; }
        public override string State => Observed != null ? "succeeded" : MayHaveApplied ? "unknown" : "failed";

        internal override bool Matches(OperationTarget target) => target is EconomyTaxTarget tax &&
            (Submission != SubmissionKnowledge.Submitted || tax.ExpectedPercent != tax.DesiredPercent) &&
            (Observed == null || Observed.SelectedPercent == tax.DesiredPercent && tax.ReadSelected(Observed) == tax.DesiredPercent &&
                (Submission == SubmissionKnowledge.Submitted || tax.ExpectedPercent == tax.DesiredPercent));

        internal EconomyTaxReceipt ToContract() => new() {
            SubmissionKnowledge = HistoryRecordSnapshot.Lower(Submission), ReasonCode = ReasonCode, Observed = Observed
        };
    }

    public sealed class EconomyTaxHistorySnapshot
    {
        internal EconomyTaxHistorySnapshot(EconomyTaxRecord row)
            : this(row.TerminalSequence, new SubmissionKey(row.SubmissionKey.WriteContextId, row.SubmissionKey.RequestId),
                HistoryRecordSnapshot.ReadContext(row.SourceContext), new EconomyTaxTarget(row.Target),
                new EconomyTaxFinished(row.OperationId, HistoryRecordSnapshot.Parse<SubmissionKnowledge>(row.Receipt.SubmissionKnowledge),
                    row.Receipt.ReasonCode, row.Receipt.Observed)) { }

        private EconomyTaxHistorySnapshot(long sequence, SubmissionKey key, WorldContextSnapshot source,
            EconomyTaxTarget target, EconomyTaxFinished receipt)
        {
            if (source.State != "ready" || source.Generation <= 0 || !receipt.Matches(target))
                throw new ArgumentException("Invalid tax history.");
            (TerminalSequence, Key, Source, Target, Receipt) = (sequence, key, source, target, receipt);
        }

        internal long TerminalSequence { get; }
        internal string OperationId => Receipt.OperationId;
        internal SubmissionKey Key { get; }
        private WorldContextSnapshot Source { get; }
        private EconomyTaxTarget Target { get; }
        private EconomyTaxFinished Receipt { get; }

        internal EconomyTaxRecord ToContract() => new() {
            TerminalSequence = TerminalSequence, OperationId = OperationId,
            SubmissionKey = new() { WriteContextId = Key.WriteContextId, RequestId = Key.RequestId },
            SourceContext = HistoryRecordSnapshot.WriteContext(Source), Target = Target.ToContract(), Receipt = Receipt.ToContract()
        };

        internal static EconomyTaxHistorySnapshot FromOperationFacts(JournalOperationFacts facts) =>
            new(facts.FinalSequence!.Value, facts.Intent.Key, facts.Intent.Source,
                (EconomyTaxTarget)facts.Intent.Target, (EconomyTaxFinished)facts.MutationFinal!);
    }
}
