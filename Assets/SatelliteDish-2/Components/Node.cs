using UnityEngine;

public class Node : MonoBehaviour
{
    [SerializeField] 
    public string NodeName;

    [SerializeField]
    private int _batteryCount = 2;
    public int BatteryCount => _batteryCount;

    [SerializeField]
    private int _solarPanelCount = 2;

    [SerializeField]
    private float _powerDrawWatts = 100.0f;
    public float PowerDrawWatts => Mathf.Max(0.0f, _powerDrawWatts);

    [SerializeField, UnityEngine.RangeAttribute(0.0f, 1.0f)]
    private float _sunlightFactor = 1.0f;
    public float SunlightFactor
    {
        get => _sunlightFactor;
        set => _sunlightFactor = Mathf.Clamp01(value);
    }

    public bool HasPower { get; private set; }

    [SerializeField]
    private float _range = 100f;
    public float Range => _range;

    private SolarPanel[] _solarPanels;
    public SolarPanel[] SolarPanels => _solarPanels;
    
    private Battery[] _batteries;
    public Battery[] Batteries => _batteries;
    internal double? StartingChargePercent { get; set; }
    
    private RFCable[] _cables;
    public RFCable[] Cables => _cables;

    private Antenna _antenna;
    public Antenna Antenna => _antenna;

    private TimingOscillator _timingOscillator;
    public TimingOscillator TimingOscillator => _timingOscillator;

    private NodeController _nodeController;
    public NodeController NodeController => _nodeController;

    // private RadioTransmitter _transmitter;
    // public RadioTransmitter Transmitter => _transmitter;

    private float _timer;
    private const float Interval = 0.5f; // Interval for emitting signals in seconds
    private const double PowerUpdateIntervalSeconds = 1.0;
    private const double SecondsPerHour = 3600.0;
    private double _elapsedPowerSeconds;

    // the condition of the node, representing its health or operational status
    // Value ranges from 0 (completely non-functional) to 1 (fully operational)
    private float _condition;
    public float Condition => _condition = 1.0f;

    public void Init()
    {
        if (_batteries != null)
        {
            return;
        }

        _batteries = new Battery[Mathf.Max(0, _batteryCount)];

        for (int i = 0; i < _batteries.Length; i++)
        {
            var battery = new Battery();
            if (StartingChargePercent is double percent)
            {
                battery.CurrentChargeWattHours = battery.CapacityWattHours * (percent / 100.0);
            }
            _batteries[i] = battery;
        }

        _solarPanels = new SolarPanel[Mathf.Max(0, _solarPanelCount)];

        for (int i = 0; i < _solarPanels.Length; i++)
        {
            _solarPanels[i] = new SolarPanel();
        }

        UpdatePower(0.0);
        NodeManager.Instance.RegisterNode(this);
    }

    void Start()
    {
        Init();
    }

    void OnDestroy()
    {
        NodeManager.Instance.UnregisterNode(this);
    }

    // Update is called once per frame
    void Update()
    {
        float elapsedSeconds = Time.deltaTime;
        _elapsedPowerSeconds += elapsedSeconds;

        while (_elapsedPowerSeconds >= PowerUpdateIntervalSeconds)
        {
            UpdatePower(PowerUpdateIntervalSeconds);
            _elapsedPowerSeconds -= PowerUpdateIntervalSeconds;
        }

        if (!HasPower)
        {
            _timer = 0.0f;
            return;
        }

        _timer += elapsedSeconds;

        if (_timer >= Interval)
        {
            EmitSignal();
            _timer -= Interval; // Subtracts the interval instead of resetting to 0 to prevent timing drift
        }
    }

    private void UpdatePower(double elapsedSeconds)
    {
        DrainBatteries(PowerDrawWatts * elapsedSeconds / SecondsPerHour);

        HasPower = PowerDrawWatts == 0f;
        foreach (Battery battery in _batteries)
        {
            if (battery != null && battery.AvailableChargeWattHours > 0.0)
            {
                HasPower = true;
                break;
            }
        }
    }

    private void DrainBatteries(double requestedWattHours)
    {
        if (requestedWattHours <= 0.0)
        {
            return;
        }

        int availableBatteries = 0;
        foreach (Battery battery in _batteries)
        {
            if (battery != null && battery.AvailableChargeWattHours > 0.0)
            {
                availableBatteries++;
            }
        }

        if (availableBatteries == 0)
        {
            return;
        }

        double share = requestedWattHours / availableBatteries;
        double remaining = requestedWattHours;
        foreach (Battery battery in _batteries)
        {
            remaining -= battery?.Discharge(System.Math.Min(share, remaining)) ?? 0.0;
        }

        // Let the remaining batteries cover any shortfall from a depleted battery.
        foreach (Battery battery in _batteries)
        {
            if (remaining <= 0.0)
            {
                break;
            }
            remaining -= battery?.Discharge(remaining) ?? 0.0;
        }
    }

    public (double CapacityWattHours, double ChargeWattHours) GetBatteryEnergy()
    {
        if (_batteries == null || _batteries.Length == 0)
        {
            return (0.0, 0.0);
        }

        double totalCapacity = 0.0;
        double totalCharge = 0.0;

        foreach (Battery battery in _batteries)
        {
            if (battery == null)
            {
                continue;
            }

            totalCapacity += battery.CapacityWattHours;
            totalCharge += battery.CurrentChargeWattHours;
        }

        return (totalCapacity, totalCharge);
    }

    float TotalBatteryCapacityPercent()
    {
        var (capacity, charge) = GetBatteryEnergy();
        return capacity > 0.0 ? (float)(charge / capacity * 100.0) : 0.0f;
    }

    private void EmitSignal()
    {
        //float powerDbm = 10f * Mathf.Log10(
        //    _transmitter.CurrentPowerWatts * 1000f);

        //foreach (RFCable cable in _cables)
        //{
        //    powerDbm -= cable.SignalLossDb;
        //}


        //NodeSignal signal = new NodeSignal { 
        //    Node = this,
        //    FrequencyHz = _transmitter.FrequencyHz,
        //    PowerDbm = powerDbm,
        //    TransmitTimeMs = 0
        //};
        //Atmosphere.Instance.Broadcast(signal);
    }
}
