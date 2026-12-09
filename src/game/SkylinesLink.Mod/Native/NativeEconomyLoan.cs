using Game.City;
using Game.Simulation;
using Game.Tools;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeEconomyLoan
    {
        internal static EconomyLoanResult Capture(World world, EntityReadQuery query, uint frame)
        {
            if (world.GetExistingSystemManaged<LoanSystem>() is not { } loans ||
                world.GetExistingSystemManaged<CitySystem>() is not { } city)
                return Unavailable("SOURCE_UNAVAILABLE");

            var entities = world.EntityManager;
            var entity = city.City;
            if (!NativeEntityRead.Published(entities, entity) || !entities.HasComponent<Creditworthiness>(entity) ||
                !entities.HasBuffer<CityModifier>(entity) ||
                (query.TargetPrincipal.HasValue && !entities.HasComponent<PlayerMoney>(entity)))
                return Unavailable("SOURCE_UNAVAILABLE");

            var current = loans.CurrentLoan;
            int creditLimit = loans.Creditworthiness;
            if (current.m_Amount < 0 || creditLimit < 0 || !Finite(current.m_DailyInterestRate))
                return Unavailable("LOAN_TERMS_UNAVAILABLE");

            EconomyLoanResultLoanOffer? offer = null;
            if (query.TargetPrincipal is int target)
            {
                var quoted = loans.RequestLoanOffer(target);
                if (quoted.m_Amount < 0 || !Finite(quoted.m_DailyInterestRate))
                    return Unavailable("LOAN_TERMS_UNAVAILABLE");

                offer = new EconomyLoanResultLoanOffer {
                    TargetPrincipal = target,
                    Quoted = new() {
                        Principal = quoted.m_Amount,
                        InterestPercentPerSimulationDay = quoted.m_DailyInterestRate * 100.0,
                        InterestPerSimulationDay = quoted.m_DailyPayment,
                    },
                    PrincipalChange = (long)quoted.m_Amount - current.m_Amount
                };
            }

            return new EconomyLoanResultLoan {
                Kind = "loan",
                Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame,
                CreditLimit = creditLimit,
                Current = new() {
                    Principal = current.m_Amount,
                    InterestPercentPerSimulationDay = current.m_DailyInterestRate * 100.0,
                    InterestPerSimulationDay = current.m_DailyPayment,
                },
                Offer = offer
            };
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static EconomyLoanResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
