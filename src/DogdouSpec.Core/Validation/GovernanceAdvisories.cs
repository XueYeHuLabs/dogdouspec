using System.Globalization;
using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Tasks;
using DogdouSpec.Core.Time;

namespace DogdouSpec.Core.Validation;

internal static class GovernanceAdvisories
{
    internal const string OpenTaskCompletion = "OPEN_TASK_COMPLETION_RECORD";
    internal const string UninterpretedActiveRecord = "UNINTERPRETED_ACTIVE_RECORD";
    internal const string StaleOpenTask = "STALE_OPEN_TASK";

    private static bool IsUninterpreted(XElement record) =>
        (string?)record.Attribute("status") == "active" && (string?)record.Attribute("kind") is not ("finding" or "question");

    internal static IEnumerable<Diagnostic> ValidateNewTaskRecords(XDocument? before, XDocument after, string document)
    {
        if (after.Root?.Name != "tasks") yield break;
        var legacy = before?.Root?.Elements("task").SelectMany(t => t.Element("records")?.Elements("record") ?? [])
            .Where(IsUninterpreted).Select(r => ((string?)r.Attribute("id"), (string?)r.Attribute("kind"))).ToHashSet() ?? [];
        foreach (var record in after.Root.Elements("task").SelectMany(t => t.Element("records")?.Elements("record") ?? []).Where(IsUninterpreted))
        {
            if (!legacy.Contains(((string?)record.Attribute("id"), (string?)record.Attribute("kind"))))
                yield return Diagnostic.Error(DiagnosticCodes.InvalidArgument,
                    $"Record '{(string?)record.Attribute("id")}' uses active status for a kind without active lifecycle semantics. Use informational evidence or an explicit finding/question.",
                    document);
        }
    }

    internal static bool HasOpenCompletion(ParsedTask task) =>
        !TaskDependencyGate.IsTerminalStatus(task.Status) && task.Records.Any(r => r.Kind == "completion");

    internal static bool IsStale(string status, string? updatedAt, int? staleDays, DateTimeOffset now) =>
        !TaskDependencyGate.IsTerminalStatus(status) && staleDays is > 0 &&
        DateTimeOffset.TryParse(updatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var updated) &&
        (now - updated).TotalDays >= staleDays.Value;

    internal static IEnumerable<Diagnostic> Inspect(ProjectSemanticIndex index, string? iteration = null, string? document = null, int? staleDays = null, IClock? clock = null)
    {
        DateTimeOffset now = (clock ?? SystemClock.Instance).UtcNow;
        foreach (var task in index.AllTasks.Where(t => (iteration == null || t.Document.IterationId == iteration) &&
                                                        (document == null || t.Document.RelativePath == document)))
        {
            if (HasOpenCompletion(task))
                yield return Diagnostic.Warning(OpenTaskCompletion,
                    $"Task '{task.Id}' is nonterminal but has completion history. Inspect its criteria and transition manually when appropriate.",
                    task.Document.RelativePath, task.LineNumber, task.LinePosition);
            if (IsStale(task.Status, (string?)task.Element.Attribute("updated_at"), staleDays, now))
                yield return Diagnostic.Warning(StaleOpenTask,
                    $"Task '{task.Id}' remains nonterminal past the requested inactivity threshold. Inspect its actual state before deciding any transition.",
                    task.Document.RelativePath, task.LineNumber, task.LinePosition);
            foreach (var record in task.Records.Where(r => r.Status == "active" && r.Kind is not ("finding" or "question")))
                yield return Diagnostic.Warning(UninterpretedActiveRecord,
                    $"Record '{record.Id}' on task '{task.Id}' has active status but kind '{record.Kind}' has no active lifecycle meaning.",
                    task.Document.RelativePath, record.LineNumber, record.LinePosition);
        }
    }
}
