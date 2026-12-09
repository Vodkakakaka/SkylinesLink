using System.Collections.Generic;
using Game.Simulation;
using SkylinesLink.Application.Observation;
using SkylinesLink.Contracts;
using Unity.Entities;
using Demographics = SkylinesLink.Contracts.CityDemographicsResultDemographics;
using Residents = SkylinesLink.Contracts.CityDemographicsResultDemographicsResidents;
using Housing = SkylinesLink.Contracts.CityDemographicsResultDemographicsHousing;
using Jobs = SkylinesLink.Contracts.CityDemographicsResultDemographicsJobsByEducationItem;

namespace SkylinesLink.Mod.Native
{
    internal static class NativeCityDemographics
    {
        internal static CityDemographicsResult Capture(World world, EntityReadQuery query, uint frame)
        {
            var residents = ReadResidents(world.GetExistingSystemManaged<CountHouseholdDataSystem>());
            var housing = ReadHousing(world.GetExistingSystemManaged<CountResidentialPropertySystem>());
            var jobs = ReadJobs(world.GetExistingSystemManaged<CountWorkplacesSystem>());
            if (residents == null && housing == null && jobs == null) return Unavailable("SOURCE_UNAVAILABLE");
            return new Demographics {
                Kind = "demographics", Scope = new() { InstanceId = query.InstanceId, Generation = query.Generation },
                SimulationFrame = frame, Residents = residents, Housing = housing, JobsByEducation = jobs
            };
        }

        private static Residents? ReadResidents(CountHouseholdDataSystem? source)
        {
            if (source == null || source.IsCountDataNotReady()) return null;
            var data = source.GetHouseholdCountData();
            return new Residents {
                MovedInHouseholds = data.m_MovedInHouseholdCount, MovedInResidents = data.m_MovedInCitizenCount,
                HomelessHouseholds = data.m_HomelessHouseholdCount, HomelessResidents = data.m_HomelessCitizenCount,
                Children = data.m_ChildrenCount, Teens = data.m_TeenCount, Adults = data.m_AdultCount,
                Seniors = data.m_SeniorCount, Students = data.m_StudentCount,
                ByEducation = new(5) {
                    data.m_UneducatedCount, data.m_PoorlyEducatedCount, data.m_EducatedCount,
                    data.m_WellEducatedCount, data.m_HighlyEducatedCount
                },
                WorkableResidents = data.m_WorkableCitizenCount, WorkersWithLocalJob = data.m_CityWorkerCount,
                UnemploymentPercent = source.UnemploymentRate
            };
        }

        private static Housing? ReadHousing(CountResidentialPropertySystem? source)
        {
            if (source == null) return null;
            var data = source.GetResidentialPropertyData();
            var total = data.m_TotalProperties;
            var market = data.m_FreeProperties;
            return new Housing {
                Low = new() { TotalDwellings = total.x, MarketVacancyBalance = market.x },
                Medium = new() { TotalDwellings = total.y, MarketVacancyBalance = market.y },
                High = new() { TotalDwellings = total.z, MarketVacancyBalance = market.z }
            };
        }

        private static List<Jobs>? ReadJobs(CountWorkplacesSystem? source)
        {
            if (source == null) return null;
            const int educationLevels = 5;
            var total = source.GetTotalWorkplaces();
            var available = source.GetFreeWorkplaces();
            var levels = new List<Jobs>(educationLevels);
            for (int level = 0; level < educationLevels; level++)
                levels.Add(new Jobs { Total = total[level], Available = available[level] });
            return levels;
        }

        internal static CityDemographicsResultUnavailable Unavailable(string reason) => new() { Kind = "unavailable", Reason = reason };
    }
}
