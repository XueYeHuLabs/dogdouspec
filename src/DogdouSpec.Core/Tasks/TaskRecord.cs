using System.Globalization;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Progression;
using DogdouSpec.Core.Revisions;
using DogdouSpec.Core.Time;
using DogdouSpec.Core.Transactions;
using DogdouSpec.Core.Validation;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Core.Tasks;

public sealed record TaskRecordCheck(string Kind, string Result, string Summary, string? Command = null, int? ExitCode = null);

public static class TaskRecord
{
    private static readonly HashSet<string> ValidKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "verification", "finding", "resolution", "completion", "discussion",
        "question", "attempt", "decision", "handoff", "start"
    };

    private static readonly HashSet<string> ValidStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "informational", "active", "resolved", "superseded"
    };

    public static (bool Success, MutationEnvelope? Envelope, IReadOnlyList<Diagnostic> Diagnostics) Record(
        string workspaceRoot,
        string taskId,
        string kind,
        string summary,
        string? iterationId = null,
        int? expectedRevision = null,
        string? status = null,
        string? actor = null,
        IReadOnlyList<string>? covers = null,
        IReadOnlyList<string>? resolve = null,
        string? context = null,
        string? impact = null,
        string? outcome = null,
        string? occurredAt = null,
        string? operationId = null,
        string? recordId = null,
        IClock? clock = null,
        IReadOnlyList<TaskRecordCheck>? checks = null,
        string? recordedBy = null)
    {
        clock ??= SystemClock.Instance;
        actor = string.IsNullOrWhiteSpace(actor) ? "agent" : actor.Trim();
        if (recordedBy != null && !ProjectSemanticIndex.IsValidToken(recordedBy))
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "recorded-by must be a non-empty declared attribution token.") });

        if (string.IsNullOrWhiteSpace(taskId))
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Task ID cannot be empty.") });
        }

        if (string.IsNullOrWhiteSpace(kind))
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Record kind is required.") });
        }

        var normalizedKind = kind.Trim().ToLowerInvariant();
        if (!ValidKinds.Contains(normalizedKind))
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid record kind '{kind}'. Supported kinds: verification, finding, resolution, completion, discussion.") });
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Record summary is required.") });
        }
        if (checks?.Any(c => string.IsNullOrWhiteSpace(c.Kind) || string.IsNullOrWhiteSpace(c.Summary) || c.Result is not ("passed" or "failed" or "skipped")) == true)
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Checks require kind, summary and a passed, failed or skipped result.") });

        string?[] text = [actor, summary, context, impact, outcome, operationId, recordId, .. covers ?? [], .. resolve ?? [],
            .. (checks ?? []).SelectMany(check => new[] { check.Kind, check.Summary, check.Command })];
        try
        {
            foreach (var value in text)
                if (value != null) XmlConvert.VerifyXmlChars(value);
        }
        catch (XmlException)
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Task record arguments contain unsupported XML characters.") });
        }

        var (discoverSuccess, root, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(workspaceRoot, Environment.CurrentDirectory);
        if (!discoverSuccess || discoverError != null)
        {
            return (false, null, new[] { discoverError ?? Diagnostic.Error(DiagnosticCodes.WorkspaceNotFound, "Workspace root could not be determined.") });
        }

        var (iterOk, resolvedIterId, iterErr) = ProgressionEngine.ResolveTargetIteration(root, iterationId);
        if (!iterOk || iterErr != null || string.IsNullOrEmpty(resolvedIterId))
        {
            return (false, null, new[] { iterErr ?? Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Failed to resolve iteration.") });
        }

        var tasksPath = Path.Combine(root, resolvedIterId, "tasks.xml");
        if (!File.Exists(tasksPath))
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.ResourceNotFound, $"tasks.xml not found for iteration '{resolvedIterId}'.", $"{resolvedIterId}/tasks.xml") });
        }

        XDocument tasksDoc;
        try
        {
            tasksDoc = XDocument.Load(tasksPath);
        }
        catch (Exception ex)
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.XmlParseError, $"Failed to load tasks.xml: {ex.Message}", $"{resolvedIterId}/tasks.xml") });
        }

        var taskElem = tasksDoc.Descendants("task").FirstOrDefault(t => string.Equals((string?)t.Attribute("id"), taskId, StringComparison.Ordinal));
        if (taskElem == null)
        {
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.ResourceNotFound, $"Task '{taskId}' not found in iteration '{resolvedIterId}'.", $"{resolvedIterId}/tasks.xml") });
        }

        var currentStatus = (string?)taskElem.Attribute("status") ?? "pending";
        var isTerminal = currentStatus is "done" or "transferred" or "superseded" or "cancelled";

        string resolvedStatus;
        if (!string.IsNullOrWhiteSpace(status))
        {
            resolvedStatus = status.Trim().ToLowerInvariant();
            if (!ValidStatuses.Contains(resolvedStatus))
            {
                return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid record status '{status}'. Supported statuses: informational, active, resolved, superseded.") });
            }
        }
        else
        {
            if (isTerminal)
            {
                resolvedStatus = "informational";
            }
            else if (normalizedKind == "finding")
            {
                resolvedStatus = "active";
            }
            else if (normalizedKind == "resolution")
            {
                resolvedStatus = "resolved";
            }
            else
            {
                resolvedStatus = "informational";
            }
        }

        if (resolvedStatus == "active" && normalizedKind is not ("finding" or "question"))
            return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument,
                "Only finding and question records may be active. Use informational for evidence and discussion; only active findings affect task gates.") });

        var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{resolvedIterId}/tasks.xml", expectedRevision);
        if (!revOk || revErr != null)
        {
            return (false, null, new[] { revErr ?? Diagnostic.Error(DiagnosticCodes.RevisionConflict, "Failed to resolve expected revision.") });
        }

        TaskEventTime recordTime;
        if (!string.IsNullOrWhiteSpace(occurredAt))
        {
            if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var legacyTime))
            {
                return (false, null, new[] { Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format (e.g. 2026-09-25T12:00:00Z).") });
            }
            // Preserve the released parser and whole-second format for explicit
            // record times so existing operation and record IDs remain replayable.
            recordTime = TaskEventTime.FromClock(legacyTime, wholeSecond: true);
        }
        else
        {
            recordTime = TaskTimestampPolicy.AutomaticMutationTime(taskElem, clock.UtcNow);
        }

        var isoTime = recordTime.Utc;
        var opId = !string.IsNullOrWhiteSpace(operationId) ? operationId.Trim() : $"{recordTime.IdPrefix}-taskrecord-{Guid.NewGuid():N}";
        var recId = !string.IsNullOrWhiteSpace(recordId) ? recordId.Trim() : $"{recordTime.IdPrefix}-record-{normalizedKind}-{Guid.NewGuid():N}";
        var recordedByAttribute = recordedBy == null ? "" : $" recorded_by=\"{SecurityElement.Escape(recordedBy)}\"";

        // Build resolve-records section if resolve targets specified
        var resolveList = resolve?.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? new List<string>();
        var resolveRecordsSb = new StringBuilder();
        if (resolveList.Count > 0)
        {
            resolveRecordsSb.AppendLine("  <resolve-records>");
            foreach (var rId in resolveList)
            {
                resolveRecordsSb.AppendLine(CultureInfo.InvariantCulture, $"    <record target=\"{SecurityElement.Escape(rId)}\"/>");
            }
            resolveRecordsSb.Append("  </resolve-records>");
        }

        // Build covers section (includes --covers and --resolve)
        var coversList = covers?.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? new List<string>();
        var coversSb = new StringBuilder();
        if (coversList.Count > 0 || resolveList.Count > 0)
        {
            coversSb.AppendLine("      <covers>");
            foreach (var cov in coversList)
            {
                coversSb.AppendLine(CultureInfo.InvariantCulture, $"        <ref scope=\"document\" target=\"{SecurityElement.Escape(cov)}\" relation=\"covers\"/>");
            }
            foreach (var res in resolveList)
            {
                if (!coversList.Contains(res, StringComparer.Ordinal))
                {
                    coversSb.AppendLine(CultureInfo.InvariantCulture, $"        <ref scope=\"document\" target=\"{SecurityElement.Escape(res)}\" relation=\"resolves\"/>");
                }
            }
            coversSb.Append("      </covers>");
        }

        var contextElem = !string.IsNullOrWhiteSpace(context)
            ? $"      <context>{SecurityElement.Escape(context.Trim())}</context>\n"
            : string.Empty;

        var impactElem = !string.IsNullOrWhiteSpace(impact)
            ? $"      <impact>{SecurityElement.Escape(impact.Trim())}</impact>\n"
            : string.Empty;

        var outcomeElem = !string.IsNullOrWhiteSpace(outcome)
            ? $"      <outcome>{SecurityElement.Escape(outcome.Trim())}</outcome>\n"
            : string.Empty;

        var resolveRecordsXml = resolveRecordsSb.Length > 0 ? resolveRecordsSb.ToString() : string.Empty;
        var coversXml = coversSb.Length > 0 ? coversSb.ToString() : string.Empty;
        var checksXml = checks is { Count: > 0 }
            ? new XElement("checks", checks.Select(c => new XElement("check", new XAttribute("kind", c.Kind), new XAttribute("result", c.Result),
                c.Command == null ? null : new XAttribute("command", c.Command), c.ExitCode.HasValue ? new XAttribute("exit_code", c.ExitCode.Value) : null,
                new XElement("summary", c.Summary)))).ToString(SaveOptions.DisableFormatting)
            : string.Empty;

        var requestXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  actor="{SecurityElement.Escape(actor)}"
  occurred_at="{isoTime}">
{resolveRecordsXml}
  <records>
    <record
      id="{recId}"
      kind="{normalizedKind}"
      status="{resolvedStatus}"
      created_at="{isoTime}"
      actor="{SecurityElement.Escape(actor)}"{recordedByAttribute}
      operation_id="{opId}">
      <summary>{SecurityElement.Escape(summary.Trim())}</summary>
{contextElem}{impactElem}{outcomeElem}{checksXml}{coversXml}
    </record>
  </records>
</task-update>
""";

        var (success, envelope, diagnostics) = TaskUpdater.Update(
            root,
            resolvedIterId,
            taskId,
            resolvedRev,
            requestXml,
            clock: clock);
        return success && envelope != null
            ? (true, new MutationEnvelope("task record", envelope.Documents, envelope.AlreadyApplied,
                envelope.DryRun, envelope.Transitions, envelope.Partial,
                new[] { new MutationRecord(recId, taskId, $"{resolvedIterId}/tasks.xml") }), diagnostics)
            : (false, null, diagnostics);
    }
}
