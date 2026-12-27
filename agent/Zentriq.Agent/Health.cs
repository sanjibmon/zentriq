using Zentriq.Inventory;

namespace Zentriq.Agent;

/// <summary>The Windows agent's health report (build 177): <see cref="AgentHealthTracker"/> with this agent's folders.</summary>
internal static class Health
{
    public static void Logged(string level) => AgentHealthTracker.Logged(level);
    public static void Collected(long ms, long bytes, System.Collections.Generic.IList<string> errors) => AgentHealthTracker.Collected(ms, bytes, errors);
    public static void Uploaded() => AgentHealthTracker.Uploaded();
    public static void UploadFailed(string why) => AgentHealthTracker.UploadFailed(why);
    public static void UpdateRefused(string why) => AgentHealthTracker.UpdateRefused(why);
    public static AgentHealthReport Report() => AgentHealthTracker.Report(AgentPaths.QueuedInventory, AgentPaths.Root);
}
