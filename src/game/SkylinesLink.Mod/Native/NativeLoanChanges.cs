using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Colossal.Entities;
using Game;
using Game.City;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Context;
using SkylinesLink.Application.Operations;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal sealed class NativeLoanChanges
    {
        private readonly UpdateSystem update;
        private Attempt? active;

        internal NativeLoanChanges(UpdateSystem update) => this.update = update;

        internal Task<EconomyLoanFinished> SetAsync(string id, WorldContextSnapshot scope, EconomyLoanTarget target,
            Action<Action> applyIfCurrent)
        {
            if (active != null) return Reject("LOAN_CHANGE_BUSY");
            if (NativeMenuBindings.ReadCityMutationContext(update, scope, out var world, out _) is { } blocked)
                return Reject(blocked);
            if (!NativeEconomyLoan.TrySource(world, true, out var loans, out var city) || !loans.Enabled)
                return Reject("LOAN_SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var readers = entities.CreateEntityQuery(ComponentType.ReadOnly<Loan>(), ComponentType.ReadOnly<Creditworthiness>(),
                ComponentType.ReadOnly<PlayerMoney>(), ComponentType.ReadOnly<CityModifier>());
            bool invoked = false;
            try
            {
                var writers = readers.GetDependency();
                if (!writers.IsCompleted) return Reject("LOAN_SOURCE_BUSY");
                writers.Complete();
                if (!entities.TryGetComponent<Loan>(city, out var before)) return Reject("LOAN_SOURCE_UNAVAILABLE");
                if (before.m_Amount != target.ExpectedPrincipal) return Reject("LOAN_PRINCIPAL_CHANGED");
                if (target.ExpectedPrincipal == target.DesiredPrincipal)
                    return Task.FromResult(new EconomyLoanFinished(id, SubmissionKnowledge.NotSubmitted, "LOAN_PRINCIPAL_UNCHANGED", before.m_Amount));
                if (loans.RequestLoanOffer(target.DesiredPrincipal).m_Amount != target.DesiredPrincipal)
                    return Reject("LOAN_TARGET_NOT_AVAILABLE");

                var attempt = new Attempt(id, scope, world, loans, city, readers, target.DesiredPrincipal);
                applyIfCurrent(() =>
                {
                    invoked = true;
                    loans.ChangeLoan(target.DesiredPrincipal);
                });
                if (!invoked) return Reject("LOAN_COMMIT_REJECTED");
                active = attempt;
                return attempt.Completion.Task;
            }
            catch (Exception)
            {
                return invoked ? Task.FromResult(new EconomyLoanFinished(id, SubmissionKnowledge.Unknown, "LOAN_CHANGE_UNCONFIRMED"))
                    : Reject("LOAN_SOURCE_UNAVAILABLE");
            }
            finally { if (active == null) readers.Dispose(); }

            Task<EconomyLoanFinished> Reject(string reason) => Task.FromResult(new EconomyLoanFinished(id, SubmissionKnowledge.NotSubmitted, reason));
        }

        internal void Observe(WorldContextTracker? context)
        {
            if (active is not { } attempt) return;
            var scope = context?.Read();
            if (scope == null || scope.InstanceId != attempt.Scope.InstanceId || scope.Generation != attempt.Scope.Generation ||
                NativeMenuBindings.ReadyManager(scope) == null || !attempt.World.IsCreated ||
                !ReferenceEquals(attempt.World.GetExistingSystemManaged<LoanSystem>(), attempt.Owner) ||
                attempt.World.GetExistingSystemManaged<CitySystem>()?.City != attempt.City)
            {
                Stop();
                return;
            }

            try
            {
                var writers = attempt.Readers.GetDependency();
                if (writers.IsCompleted)
                {
                    writers.Complete();
                    if (attempt.World.EntityManager.TryGetComponent<Loan>(attempt.City, out var observed) &&
                        observed.m_Amount == attempt.DesiredPrincipal)
                    {
                        Finish(attempt, new EconomyLoanFinished(attempt.Id, SubmissionKnowledge.Submitted,
                            "LOAN_PRINCIPAL_OBSERVED", observed.m_Amount));
                        return;
                    }
                }
                if (Stopwatch.GetTimestamp() - attempt.StartedAt >= 2 * Stopwatch.Frequency) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Stop()
        {
            if (active is { } attempt)
                Finish(attempt, new EconomyLoanFinished(attempt.Id, SubmissionKnowledge.Submitted, "LOAN_CHANGE_UNCONFIRMED"));
        }

        private void Finish(Attempt attempt, EconomyLoanFinished result)
        {
            active = null;
            try { if (attempt.World.IsCreated) attempt.Readers.Dispose(); }
            finally { attempt.Completion.TrySetResult(result); }
        }

        private sealed class Attempt
        {
            internal Attempt(string id, WorldContextSnapshot scope, World world, LoanSystem owner, Entity city,
                EntityQuery readers, int desiredPrincipal)
            {
                (Id, Scope, World, Owner, City, Readers, DesiredPrincipal) = (id, scope, world, owner, city, readers, desiredPrincipal);
                StartedAt = Stopwatch.GetTimestamp();
            }

            internal readonly string Id;
            internal readonly WorldContextSnapshot Scope;
            internal readonly World World;
            internal readonly LoanSystem Owner;
            internal readonly Entity City;
            internal readonly EntityQuery Readers;
            internal readonly int DesiredPrincipal;
            internal readonly long StartedAt;
            internal readonly TaskCompletionSource<EconomyLoanFinished> Completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
