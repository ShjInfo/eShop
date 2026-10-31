namespace eShop.Identity.API.Services;

public static class MachineBindingPolicy
{
    public static MachineBindingDecision Evaluate(IEnumerable<string> machineIds, string currentMachineId, int threshold = 20)
    {
        var distinct = machineIds.Append(currentMachineId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).Count();
        return new(distinct, Math.Max(1, threshold), distinct >= Math.Max(1, threshold));
    }
}

public sealed record MachineBindingDecision(int DistinctMachineCount, int Threshold, bool Warning);
