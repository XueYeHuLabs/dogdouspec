using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DogdouSpec.Core.Formatting;
using DogdouSpec.Core.Progression;
using DogdouSpec.Core.Validation;
using DogdouSpec.Core.Time;

namespace DogdouSpec.Core.Tasks;

/// <summary>
/// Result container for read-only actionable task selection.
/// </summary>
public sealed class TaskNextResult
{
    public string IterationId { get; }
    public int TasksRevision { get; }
    public bool HasTask => Task != null;
    public ParsedTask? Task { get; }
    public string Reason { get; }
    public string? ActionCategory { get; }
    public string? ReasonCode { get; }
    public IReadOnlyList<ProgressionTaskCandidate> Candidates { get; }
    public ProgressionAssessmentResult? Progression { get; }
    public int? StaleDays { get; }
    private readonly IReadOnlyList<ProgressionTaskCandidate> _openCompletionCandidates;
    private readonly IReadOnlyList<ProgressionTaskCandidate> _staleCandidates;

    public TaskNextResult(
        string iterationId,
        int tasksRevision,
        ParsedTask? task,
        string reason)
        : this(iterationId, tasksRevision, task, reason, null, null, Array.Empty<ProgressionTaskCandidate>(), null)
    {
    }

    public TaskNextResult(
        string iterationId,
        int tasksRevision,
        ParsedTask? task,
        string reason,
        string? actionCategory,
        string? reasonCode,
        IReadOnlyList<ProgressionTaskCandidate>? candidates = null,
        ProgressionAssessmentResult? progression = null,
        int? staleDays = null,
        IClock? clock = null,
        string? requestedTaskId = null,
        string? agentFilter = null)
    {
        IterationId = iterationId ?? string.Empty;
        TasksRevision = tasksRevision;
        Task = task;
        Reason = reason ?? string.Empty;
        ActionCategory = actionCategory;
        ReasonCode = reasonCode;
        Candidates = candidates ?? Array.Empty<ProgressionTaskCandidate>();
        Progression = progression;
        StaleDays = staleDays;
        DateTimeOffset now = (clock ?? SystemClock.Instance).UtcNow;
        var advisoryCandidates = progression?.AllTaskCandidates.Where(c =>
            (string.IsNullOrWhiteSpace(requestedTaskId) || string.Equals(c.TaskId, requestedTaskId, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(agentFilter) ||
                (c.ActionCategory == ProgressionActionCategories.ReviewRequired
                    ? !string.Equals(c.Agent, agentFilter, StringComparison.OrdinalIgnoreCase)
                    : string.IsNullOrWhiteSpace(c.Agent) || string.Equals(c.Agent, agentFilter, StringComparison.OrdinalIgnoreCase)))).ToArray() ?? [];
        _openCompletionCandidates = advisoryCandidates.Where(c => c.HasOpenCompletion).ToArray();
        _staleCandidates = advisoryCandidates.Where(c => GovernanceAdvisories.IsStale(c.Status, c.UpdatedAt, staleDays, now)).ToArray();
    }

    public string ToXmlString()
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = false,
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.Replace,
            NewLineChars = "\n"
        };

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("task-next");
            writer.WriteAttributeString("iteration", IterationId);
            writer.WriteAttributeString("tasks_revision", TasksRevision.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("found", HasTask ? "true" : "false");
            if (!string.IsNullOrEmpty(ActionCategory))
            {
                writer.WriteAttributeString("action_category", ActionCategory);
            }
            if (!string.IsNullOrEmpty(ReasonCode))
            {
                writer.WriteAttributeString("reason_code", ReasonCode);
            }

            if (Task != null)
            {
                writer.WriteStartElement("task");
                writer.WriteAttributeString("id", Task.Id);
                writer.WriteAttributeString("status", Task.Status);

                var agent = Task.Element.Attribute("agent")?.Value;
                if (!string.IsNullOrEmpty(agent))
                {
                    writer.WriteAttributeString("agent", agent);
                }

                var title = Task.Element.Element("title")?.Value;
                if (!string.IsNullOrEmpty(title))
                {
                    writer.WriteElementString("title", title);
                }

                var objective = Task.Element.Element("objective")?.Value;
                if (!string.IsNullOrEmpty(objective))
                {
                    writer.WriteElementString("objective", objective);
                }

                var indexElem = Task.Element.Element("index");
                if (indexElem != null)
                {
                    indexElem.WriteTo(writer);
                }

                writer.WriteEndElement(); // </task>

                if (Candidates.Count > 1)
                {
                    writer.WriteStartElement("candidates");
                    writer.WriteAttributeString("count", Candidates.Count.ToString(CultureInfo.InvariantCulture));
                    foreach (var c in Candidates)
                    {
                        writer.WriteStartElement("candidate");
                        writer.WriteAttributeString("id", c.TaskId);
                        writer.WriteAttributeString("status", c.Status);
                        if (!string.IsNullOrEmpty(c.Agent))
                        {
                            writer.WriteAttributeString("agent", c.Agent);
                        }
                        writer.WriteAttributeString("action_category", c.ActionCategory);
                        writer.WriteAttributeString("reason_code", c.ReasonCode);
                        writer.WriteElementString("title", c.Title);
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement(); // </candidates>
                }
            }
            else
            {
                writer.WriteElementString("summary", Reason);
            }

            foreach (var candidate in _openCompletionCandidates)
            {
                writer.WriteStartElement("warning");
                writer.WriteAttributeString("code", GovernanceAdvisories.OpenTaskCompletion);
                writer.WriteAttributeString("task", candidate.TaskId);
                writer.WriteString("Task has completion history but remains nonterminal; inspect its criteria and lifecycle.");
                writer.WriteEndElement();
            }
            foreach (var candidate in _staleCandidates)
            {
                writer.WriteStartElement("warning");
                writer.WriteAttributeString("code", GovernanceAdvisories.StaleOpenTask);
                writer.WriteAttributeString("task", candidate.TaskId);
                writer.WriteString("Task remains nonterminal past the requested inactivity threshold; inspect its actual state.");
                writer.WriteEndElement();
            }
            writer.WriteEndElement(); // </task-next>
            writer.WriteEndDocument();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    public string ToHumanString()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Iteration: {IterationId} (Tasks Revision: {TasksRevision})");

        if (Task != null)
        {
            var agentStr = Task.Element.Attribute("agent")?.Value;
            var agentSuffix = !string.IsNullOrEmpty(agentStr) ? $", Agent: {agentStr}" : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture, $"Selected Task: {Task.Id} (Status: {Task.Status}{agentSuffix})");

            if (!string.IsNullOrEmpty(ActionCategory))
            {
                var reasonSuffix = !string.IsNullOrEmpty(ReasonCode) ? $" ({ReasonCode})" : string.Empty;
                sb.AppendLine(CultureInfo.InvariantCulture, $"Action: {ActionCategory}{reasonSuffix}");
            }

            var title = Task.Element.Element("title")?.Value;
            if (!string.IsNullOrEmpty(title))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Title: {title}");
            }

            var objective = Task.Element.Element("objective")?.Value;
            if (!string.IsNullOrEmpty(objective))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Objective: {objective}");
            }

            var summary = Task.Element.Element("index")?.Element("summary")?.Value;
            if (!string.IsNullOrEmpty(summary))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Summary: {summary}");
            }

            if (Candidates.Count > 1)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Other Actionable Candidates ({Candidates.Count - 1}):");
                foreach (var c in Candidates.Skip(1))
                {
                    var cAgent = !string.IsNullOrEmpty(c.Agent) ? $", Agent: {c.Agent}" : string.Empty;
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  - {c.TaskId} (Status: {c.Status}{cAgent}): {c.Title}");
                }
            }
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"No actionable task found ({Reason}).");
        }

        foreach (var candidate in _openCompletionCandidates)
            sb.AppendLine(CultureInfo.InvariantCulture, $"[WARNING] {GovernanceAdvisories.OpenTaskCompletion}: Task '{candidate.TaskId}' has completion history but remains nonterminal.");
        foreach (var candidate in _staleCandidates)
            sb.AppendLine(CultureInfo.InvariantCulture, $"[WARNING] {GovernanceAdvisories.StaleOpenTask}: Task '{candidate.TaskId}' remains nonterminal past the requested inactivity threshold.");
        return sb.ToString();
    }

    public string Format(OutputFormat format) =>
        format == OutputFormat.Xml ? ToXmlString() : ToHumanString();
}
