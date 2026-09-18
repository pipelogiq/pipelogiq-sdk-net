using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Agent.Services;

/// <summary>Soft per-pipeline-run budget. Usage arrives after a call, so this is not a billing hard cap.</summary>
internal static class AgentBudgetGuard
{
    public static async Task<bool> IsExceededAsync(IStageContext? context, AgentOptions? options,
        IAgentLifecycleObserver? observer = null, CancellationToken ct = default)
    {
        if (context == null || options == null) return false;
        var budget = options.TokenBudget;
        var input = context.TryGetValue<long>(AgentConstants.SessionTotalInputTokens);
        var cost = context.TryGetValue<decimal>(AgentConstants.SessionEstimatedCostUsd);
        var exceeded = (budget.MaxInputTokensPerRun is { } maxInput && input >= maxInput) ||
                       (budget.MaxCostUsdPerRun is { } maxCost && cost >= maxCost);
        if (!exceeded) return false;
        context.Payload ??= new(StringComparer.OrdinalIgnoreCase);
        context.Payload[AgentConstants.TerminalFailure] = true;
        context.Payload[AgentConstants.TerminalFailureCode] = "BUDGET_EXCEEDED";
        context.Payload["agent:directAnswer"] = "The agent stopped because the token or estimated cost budget for this run was reached.";
        if (!context.TryGetValue<bool>("agent:budgetWarningEmitted"))
        {
            context.Payload["agent:budgetWarningEmitted"] = true;
            if (observer != null)
            {
                try
                {
                    await observer.OnBudgetWarningAsync(new AgentBudgetLifecycleEvent
                    {
                        SessionId = context.TryGetValue<string>(AgentConstants.SessionId),
                        InputTokensUsed = (int)Math.Min(input, int.MaxValue),
                        InputTokensLimit = budget.MaxInputTokensPerRun,
                        SpentUsd = cost,
                        LimitUsd = budget.MaxCostUsdPerRun,
                    }, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* Observers cannot change execution policy. */ }
            }
        }
        return true;
    }
}