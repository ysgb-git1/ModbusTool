using ModbusTool.Config;

namespace ModbusTool.Slave;

public enum FaultAction
{
    None,
    Delay,
    Silent,
    CloseConnection,
    Exception,
    BadLength,
    InvalidMbap
}

public sealed record FaultDecision(
    FaultAction Action,
    int DelayMs,
    byte ExceptionCode)
{
    public static readonly FaultDecision None = new(FaultAction.None, 0, 0);
}

public sealed class FaultInjector
{
    private readonly List<FaultRuleConfig> _rules;
    private long _requestCounter;

    public FaultInjector(FaultConfig? config)
    {
        _rules = config?.Rules ?? [];
    }

    public FaultDecision Evaluate(byte function, int? address)
    {
        long requestIndex = Interlocked.Increment(ref _requestCounter);
        foreach (FaultRuleConfig rule in _rules)
        {
            if (!Matches(rule.Match, function, address, requestIndex))
            {
                continue;
            }

            if (!Enum.TryParse(rule.Action, ignoreCase: true, out FaultAction action))
            {
                throw new InvalidDataException($"未知故障动作: {rule.Action}");
            }

            return new FaultDecision(action, rule.DelayMs, rule.ExceptionCode);
        }

        return FaultDecision.None;
    }

    private static bool Matches(
        FaultMatchConfig match,
        byte function,
        int? address,
        long requestIndex)
    {
        if (!string.IsNullOrWhiteSpace(match.Function))
        {
            string value = match.Function.Trim();
            byte expected = Convert.ToByte(value, 16);
            if (expected != function)
            {
                return false;
            }
        }

        if (match.AddressFrom.HasValue || match.AddressTo.HasValue)
        {
            if (!address.HasValue)
            {
                return false;
            }

            int from = match.AddressFrom ?? int.MinValue;
            int to = match.AddressTo ?? int.MaxValue;
            if (address < from || address > to)
            {
                return false;
            }
        }

        if (match.RequestIndex.HasValue && match.RequestIndex.Value != requestIndex)
        {
            return false;
        }

        return true;
    }
}
