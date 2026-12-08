using UnityEngine;

namespace KeepDriving
{
    [DisallowMultipleComponent]
    public sealed class BatteryItemEntity : ItemEntity
    {
        [SerializeField, Range(0f, 1f)] private float chargeFraction = 1f;

        internal override void ApplyPlacement(YanorraMap.Point point)
        {
            base.ApplyPlacement(point);
            if (Settings.TryGetValue("startingChargePercent", out YanorraMap.Values charge) &&
                charge.GetNumber() is double percent && percent >= 0 && percent <= 100)
            {
                chargeFraction = (float)(percent / 100);
            }
        }

        public float CapacityWattHours => Definition ? Definition.CapacityWattHours : 0f;
        public float ChargeWattHours => CapacityWattHours * Mathf.Clamp01(chargeFraction);
        public override string Details => $"{base.Details}\n\nCharge  {ChargeWattHours:N0} / {CapacityWattHours:N0} Wh";
    }
}
