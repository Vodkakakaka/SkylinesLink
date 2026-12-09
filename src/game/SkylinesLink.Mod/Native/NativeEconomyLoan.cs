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
            if (!TrySource(world, query.TargetPrincipal.HasValue, out var loans, out _))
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

        internal static bool TrySource(World world, bool needsMoney, out LoanSystem loans, out Entity city)
        {
            loans = world.GetExistingSystemManaged<LoanSystem>()!;
            city = world.GetExistingSystemManaged<CitySystem>()?.City ?? Entity.Null;
            if (loans == null) return false;
            var entities = world.EntityManager;
            return NativeEntityRead.Published(entities, city) && entities.HasComponent<Creditworthiness>(city) &&
                entities.HasBuffer<CityModifier>(city) && (!needsMoney || entities.HasComponent<PlayerMoney>(city));
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static EconomyLoanResultUnavailable Unavailable(string reason) =>
            new() { Kind = "unavailable", Reason = reason };
    }
}
