using Game.Policies;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace SkylinesLink.Mod.Native
{
    internal static class NativePolicyState
    {
        internal static (bool Active, double? Adjustment)? Read(DynamicBuffer<Policy> policies, Entity entity)
        {
            bool active = false;
            double? adjustment = null;
            foreach (var value in policies)
            {
                if (value.m_Policy != entity) continue;
                if (adjustment.HasValue || !math.isfinite(value.m_Adjustment)) return null;
                adjustment = value.m_Adjustment;
                active = (value.m_Flags & PolicyFlags.Active) != 0;
            }
            return (active, adjustment);
        }

        internal static bool ValidSlider(PolicySliderData limits) =>
            math.all(math.isfinite(new float4(limits.m_Range.min, limits.m_Range.max, limits.m_Step, limits.m_Default))) &&
            limits.m_Range.min <= limits.m_Range.max && limits.m_Step >= 0;

        internal static string? Unit(PolicySliderData slider) => (PolicySliderUnit)slider.m_Unit switch {
            PolicySliderUnit.money => "money",
            PolicySliderUnit.percentage => "percentage",
            PolicySliderUnit.integer => "integer",
            _ => null
        };
    }
}
