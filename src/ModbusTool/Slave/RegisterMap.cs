using ModbusTool.Config;

namespace ModbusTool.Slave;

public sealed class RegisterMap
{
    private readonly ushort[] _holding = new ushort[65536];
    private readonly ushort[] _input = new ushort[65536];
    private readonly List<DynamicCell> _holdingDynamic = [];
    private readonly List<DynamicCell> _inputDynamic = [];
    private readonly object _sync = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private DateTime _lastDynamicUpdate = DateTime.UtcNow;

    public int UnitId { get; }

    public RegisterMap(SlaveConfig config)
    {
        UnitId = config.UnitId;
        LoadDefinitions(config.HoldingRegisters, _holding, _holdingDynamic, "holding");
        LoadDefinitions(config.InputRegisters, _input, _inputDynamic, "input");
    }

    public bool TryReadHolding(int address, int count, out ushort[] values)
    {
        lock (_sync)
        {
            return TryRead(_holding, address, count, out values);
        }
    }

    public bool TryReadInput(int address, int count, out ushort[] values)
    {
        lock (_sync)
        {
            return TryRead(_input, address, count, out values);
        }
    }

    public bool TryWriteHolding(int address, ReadOnlySpan<ushort> values)
    {
        if (address < 0 || address + values.Length > 65536)
        {
            return false;
        }

        lock (_sync)
        {
            values.CopyTo(_holding.AsSpan(address));
            DisableDynamicCovering(_holdingDynamic, address, values.Length);
            return true;
        }
    }

    public void UpdateDynamicValues()
    {
        DateTime now = DateTime.UtcNow;
        if ((now - _lastDynamicUpdate).TotalMilliseconds < 100)
        {
            return;
        }

        _lastDynamicUpdate = now;
        double elapsedMs = _clock.Elapsed.TotalMilliseconds;
        lock (_sync)
        {
            ApplyDynamic(_holdingDynamic, _holding, elapsedMs);
            ApplyDynamic(_inputDynamic, _input, elapsedMs);
        }
    }

    public ushort[] SnapshotHolding(int address, int count)
    {
        lock (_sync)
        {
            return _holding.AsSpan(address, count).ToArray();
        }
    }

    public ushort[] SnapshotInput(int address, int count)
    {
        lock (_sync)
        {
            return _input.AsSpan(address, count).ToArray();
        }
    }

    private static bool TryRead(
        ushort[] source,
        int address,
        int count,
        out ushort[] values)
    {
        values = [];
        if (address < 0 || count <= 0 || address + count > source.Length)
        {
            return false;
        }

        values = source.AsSpan(address, count).ToArray();
        return true;
    }

    private static void LoadDefinitions(
        IEnumerable<RegisterDefinitionConfig> source,
        ushort[] area,
        List<DynamicCell> dynamicCells,
        string areaName)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (RegisterDefinitionConfig definition in source)
        {
            int count = RegisterValue.GetRegisterCount(definition.Type);
            int end = definition.Address + count - 1;
            if (definition.Address < 0 || end >= 65536)
            {
                throw new InvalidDataException($"{areaName} 寄存器地址超出范围: {definition.Address}");
            }

            if (ranges.Any(r => definition.Address <= r.End && end >= r.Start))
            {
                throw new InvalidDataException(
                    $"{areaName} 寄存器地址重叠: {definition.Address}-{end}");
            }
            ranges.Add((definition.Address, end));

            ushort[] encoded = RegisterValue.Encode(
                definition.Value,
                definition.Type,
                definition.WordOrder);
            encoded.CopyTo(area.AsSpan(definition.Address));

            string mode = definition.Mode.Trim().ToLowerInvariant();
            if (mode is "increment" or "sine")
            {
                dynamicCells.Add(new DynamicCell(definition, encoded.Length));
            }
        }
    }

    private static void ApplyDynamic(
        IEnumerable<DynamicCell> cells,
        ushort[] area,
        double elapsedMs)
    {
        foreach (DynamicCell cell in cells)
        {
            string mode = cell.Definition.Mode.Trim();
            if (mode.Equals("fixed", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (mode.Equals("increment", StringComparison.OrdinalIgnoreCase))
            {
                cell.Value += cell.Definition.Step;
            }
            else if (mode.Equals("sine", StringComparison.OrdinalIgnoreCase))
            {
                int period = Math.Max(100, cell.Definition.PeriodMs);
                cell.Value = cell.Definition.Offset +
                             cell.Definition.Amplitude *
                             Math.Sin(2 * Math.PI * elapsedMs / period);
            }

            ushort[] encoded = RegisterValue.Encode(
                cell.Value,
                cell.Definition.Type,
                cell.Definition.WordOrder);
            encoded.CopyTo(area.AsSpan(cell.Definition.Address));
        }
    }

    private static void DisableDynamicCovering(
        List<DynamicCell> cells,
        int address,
        int count)
    {
        int end = address + count - 1;
        foreach (DynamicCell cell in cells)
        {
            int cellEnd = cell.Definition.Address + cell.RegisterCount - 1;
            if (address <= cellEnd && end >= cell.Definition.Address)
            {
                cell.Definition.Mode = "fixed";
            }
        }
    }

    private sealed class DynamicCell
    {
        public DynamicCell(RegisterDefinitionConfig definition, int registerCount)
        {
            Definition = definition;
            RegisterCount = registerCount;
            Value = definition.Value;
        }

        public RegisterDefinitionConfig Definition { get; }
        public int RegisterCount { get; }
        public double Value { get; set; }
    }
}
