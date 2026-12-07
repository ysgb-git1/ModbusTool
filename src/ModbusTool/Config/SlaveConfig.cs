namespace ModbusTool.Config;

public sealed class SlaveConfig
{
    public int UnitId { get; set; } = 1;
    public List<RegisterDefinitionConfig> HoldingRegisters { get; set; } = [];
    public List<RegisterDefinitionConfig> InputRegisters { get; set; } = [];
}

public sealed class RegisterDefinitionConfig
{
    public int Address { get; set; }
    public string Type { get; set; } = "uint16";
    public double Value { get; set; }
    public string Mode { get; set; } = "fixed";
    public string WordOrder { get; set; } = "ABCD";
    public double Step { get; set; } = 1;
    public double Amplitude { get; set; } = 10;
    public double Offset { get; set; } = 30;
    public int PeriodMs { get; set; } = 5000;
}

public sealed class FaultConfig
{
    public List<FaultRuleConfig> Rules { get; set; } = [];
}

public sealed class FaultRuleConfig
{
    public FaultMatchConfig Match { get; set; } = new();
    public string Action { get; set; } = "silent";
    public int DelayMs { get; set; } = 3000;
    public byte ExceptionCode { get; set; } = 2;
}

public sealed class FaultMatchConfig
{
    public string? Function { get; set; }
    public int? AddressFrom { get; set; }
    public int? AddressTo { get; set; }
    public long? RequestIndex { get; set; }
}
