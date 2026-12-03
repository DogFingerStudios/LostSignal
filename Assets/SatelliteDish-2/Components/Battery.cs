using System;

[Serializable]
public class Battery : NodeComponent
{
    public float CapacityWattHours = 2000.0f;
    public double CurrentChargeWattHours = 2000.0;
    public float Voltage = 24.0f;

    public int CycleCount = 0;

    public bool IsConnected = true;

    public double AvailableChargeWattHours => IsConnected
        ? Math.Max(0.0, CurrentChargeWattHours)
        : 0.0;

    public double RemainingCapacityWattHours => IsConnected
        ? Math.Max(0.0, CapacityWattHours - CurrentChargeWattHours)
        : 0.0;

    public double Charge(double requestedWattHours)
    {
        double acceptedWattHours = Math.Min(RemainingCapacityWattHours, Math.Max(0.0, requestedWattHours));
        CurrentChargeWattHours += acceptedWattHours;
        return acceptedWattHours;
    }

    public double Discharge(double requestedWattHours)
    {
        double deliveredWattHours = Math.Min(AvailableChargeWattHours, Math.Max(0.0, requestedWattHours));
        CurrentChargeWattHours -= deliveredWattHours;
        return deliveredWattHours;
    }
}
