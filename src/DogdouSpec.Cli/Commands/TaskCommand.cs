using System.CommandLine;
using System.Globalization;
using System.Security;
using System.Text;
using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Formatting;
using DogdouSpec.Core.Revisions;
using DogdouSpec.Core.Security;
using DogdouSpec.Core.Tasks;
using DogdouSpec.Core.Time;
using DogdouSpec.Core.Transactions;
using DogdouSpec.Core.Validation;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Cli.Commands;

public static class TaskCommand
{
    public static Command BuildCommand()
    {
        var taskCmd = new Command("task", "Manage and update tasks in DogdouSpec workspace");

        taskCmd.Add(BuildListCommand());
        taskCmd.Add(BuildShowCommand());
        taskCmd.Add(TaskRecordsCommand.BuildCommand());
        taskCmd.Add(BuildSummaryCommand());
        taskCmd.Add(BuildUpdateCommand());
        taskCmd.Add(BuildAddCommand());
        taskCmd.Add(BuildQuickCommand());
        taskCmd.Add(BuildReviseCommand());
        taskCmd.Add(BuildSplitCommand());
        taskCmd.Add(TaskTransferCommand.BuildCommand());
        taskCmd.Add(BuildNextCommand());
        taskCmd.Add(BuildScopeCommand());
        taskCmd.Add(BuildReviewCommand());
        taskCmd.Add(BuildStartCommand());
        taskCmd.Add(BuildVerifyCommand());
        taskCmd.Add(BuildFinishCommand());
        taskCmd.Add(BuildBlockCommand());
        taskCmd.Add(BuildResumeCommand());
        taskCmd.Add(BuildRecordCommand());
        taskCmd.Add(BuildBlockersCommand());
        taskCmd.Add(BuildContextCommand());

        return taskCmd;
    }

    private static Command BuildListCommand()
    {
        var cmd = new Command("list", "List tasks in an iteration (read-only)");
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID; omitted auto-discovers active iteration" };
        var statusOption = new Option<string?>("--status") { Description = "Filter by status (e.g. pending, in-progress, verification, done)" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root or project directory" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { iterOption, statusOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task list", err!).Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskList.List(root, parse.GetValue(iterOption), parse.GetValue(statusOption));
            if (!success || diagnostics.Count > 0 || result == null)
            {
                var envelope = new DiagnosticsEnvelope("task list", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            Console.Out.Write(result.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildShowCommand()
    {
        var cmd = new Command("show", "Show raw task details; use task context before execution and task records for bounded history (read-only)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root or project directory" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var taskId = parse.GetValue(taskOption)!;
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task show", err!).Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskShow.Show(root, taskId, parse.GetValue(iterOption));
            if (!success || diagnostics.Count > 0 || result == null)
            {
                var envelope = new DiagnosticsEnvelope("task show", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            Console.Out.Write(result.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildSummaryCommand()
    {
        var cmd = new Command("summary", "Show summary breakdown of tasks in an iteration (read-only)");
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID; omitted auto-discovers active iteration" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root or project directory" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { iterOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task summary", err!).Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskSummary.Summarize(root, parse.GetValue(iterOption));
            if (!success || diagnostics.Count > 0 || result == null)
            {
                var envelope = new DiagnosticsEnvelope("task summary", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            Console.Out.Write(result.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildQuickCommand()
    {
        var cmd = new Command("quick", "Create a compact normal task; --start creates it in-progress atomically (mutating unless --dry-run)");
        var title = new Option<string>("--title") { Required = true, Description = "Task title" };
        var scope = new Option<string[]>("--scope") { Required = true, AllowMultipleArgumentsPerToken = true, Description = "Repeatable repository include path" };
        var done = new Option<string>("--done-when") { Required = true, Description = "Single observable completion condition" };
        var why = new Option<string>("--why") { Required = true, Description = "Reason for this bounded work" };
        var origin = new Option<string[]>("--origin") { AllowMultipleArgumentsPerToken = true, Description = "Repeatable approved requirement ID; omitted means operational supports origin" };
        var depends = new Option<string[]>("--depends-on") { AllowMultipleArgumentsPerToken = true, Description = "Repeatable prerequisite task ID" };
        var term = new Option<string[]>("--term") { AllowMultipleArgumentsPerToken = true, Description = "Repeatable index key=value" };
        var iteration = new Option<string?>("--iteration") { Description = "Iteration ID; omitted auto-discovers exactly one active iteration" };
        var revision = new Option<int?>("--expected-revision") { Description = "Exact tasks.xml revision; omitted resolves the current revision" };
        var start = new Option<bool>("--start") { Description = "Atomically create the final in-progress task with start history" };
        var dryRun = new Option<bool>("--dry-run") { Description = "Validate without writing; XML prints request and human prints summary" };
        var id = new Option<string?>("--id") { Description = "Replayable task ID; must be supplied with --operation-id" };
        var operationId = new Option<string?>("--operation-id") { Description = "Replayable ID with UTC timestamp prefix; must be supplied with --id" };
        var agent = new Option<string?>("--agent") { Description = "Declared implementer attribution; required when --review-required is specified" };
        var reviewRequired = new Option<bool>("--review-required") { Description = "Require a structured independent approval before completion (requires --agent)" };
        var workspace = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format"); formatOption.AcceptOnlyFromAmong("xml", "human");
        foreach (var option in new Option[] { title, scope, done, why, origin, depends, term, iteration, revision, start, dryRun, id, operationId, agent, reviewRequired, workspace, formatOption }) cmd.Add(option);
        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findError) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspace), Environment.CurrentDirectory);
            if (!found || findError != null) { Console.Error.Write(new DiagnosticsEnvelope("task quick", findError!).Format(format)); return 2; }
            var input = new QuickTaskInput(parse.GetValue(title)!, parse.GetValue(scope) ?? Array.Empty<string>(), parse.GetValue(done)!, parse.GetValue(why)!,
                parse.GetValue(origin) ?? Array.Empty<string>(), parse.GetValue(depends) ?? Array.Empty<string>(), parse.GetValue(term) ?? Array.Empty<string>(),
                parse.GetValue(iteration), parse.GetValue(revision), parse.GetValue(start), parse.GetValue(dryRun), parse.GetValue(id), parse.GetValue(operationId),
                parse.GetValue(agent), parse.GetValue(reviewRequired));
            var (success, result, envelope, diagnostics) = TaskQuick.Create(root, input);
            if (!success || diagnostics.Count > 0) { var d = new DiagnosticsEnvelope("task quick", diagnostics); Console.Error.Write(d.Format(format)); return d.GetExitCode(); }
            if (input.DryRun && result != null)
            {
                if (format == OutputFormat.Human)
                    Console.Out.WriteLine($"Quick task preview (DRY RUN, nothing written): iteration={result.IterationId}, expected_revision={result.ExpectedRevision}, task={result.Task.Attribute("id")?.Value}, status={result.Task.Attribute("status")?.Value}. Use --format xml to view the canonical request.");
                else
                    Console.Out.Write(result.RequestXml.Replace("?>", "?>\n<!-- DRY RUN: nothing written. Canonical request follows. -->", StringComparison.Ordinal));
                return 0;
            }
            if (envelope != null) Console.Out.Write(envelope.Format(format));
            return 0;
        });
        return cmd;
    }

    private static Command BuildAddCommand()
    {
        var addCmd = new Command("add", "Add a new pending task to tasks.xml (mutating unless --dry-run). Template: task.add (inspect with 'dogdouspec template show --name task.add')");

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier following YYYYMMDD-name grammar",
            Required = true
        };

        var expectedRevisionOption = new Option<int?>("--expected-revision")
        {
            Description = "Expected positive integer revision of the target tasks.xml document",
            Required = false
        };

        var revisionOption = new Option<string?>("--revision")
        {
            Description = "Revision control: pass positive integer or 'latest' to auto-resolve from target document"
        };

        var stdinOption = new Option<bool>("--stdin")
        {
            Description = "Read task-add XML request from standard input (mutually exclusive with --file; exactly one required; template: task.add)"
        };

        var fileOption = new Option<string?>("--file")
        {
            Description = "Path to file containing task-add XML request (mutually exclusive with --stdin; exactly one required; template: task.add)"
        };

        var dryRunOption = new Option<bool>("--dry-run")
        {
            Description = "Validate mutation preconditions and report prospective revision without writing"
        };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        addCmd.Add(iterationOption);
        addCmd.Add(expectedRevisionOption);
        addCmd.Add(revisionOption);
        addCmd.Add(stdinOption);
        addCmd.Add(fileOption);
        addCmd.Add(dryRunOption);
        addCmd.Add(workspaceRootOption);
        addCmd.Add(formatOption);

        addCmd.SetAction(parseResult =>
        {
            var iterationId = parseResult.GetValue(iterationOption);
            var expectedRevision = parseResult.GetValue(expectedRevisionOption);
            var revisionArg = parseResult.GetValue(revisionOption);
            var hasStdin = parseResult.GetValue(stdinOption);
            var filePath = parseResult.GetValue(fileOption);
            var dryRun = parseResult.GetValue(dryRunOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            if (hasStdin && !string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Specify either --stdin or --file, not both."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (!hasStdin && string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --stdin or --file must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            string requestXml;
            if (hasStdin)
            {
                requestXml = Console.In.ReadToEnd();
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Task add XML file '{filePath}' does not exist."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }

                try
                {
                    requestXml = File.ReadAllText(filePath!);
                }
                catch (Exception ex)
                {
                    var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Failed to read file '{filePath}': {ex.Message}"));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(iterationId))
            {
                var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (isIterValid, _, iterErr) = PathSecurity.ValidateIterationId(iterationId);
            if (!isIterValid || iterErr != null)
            {
                var envelope = new DiagnosticsEnvelope("task add", iterErr ?? Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    $"Invalid iteration identifier '{iterationId}'."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task add", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            int effectiveExpectedRevision;
            if (expectedRevision.HasValue)
            {
                if (expectedRevision.Value <= 0)
                {
                    var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--expected-revision must be a positive integer."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
                effectiveExpectedRevision = expectedRevision.Value;
            }
            else if (!string.IsNullOrWhiteSpace(revisionArg))
            {
                if (string.Equals(revisionArg.Trim(), "latest", StringComparison.OrdinalIgnoreCase))
                {
                    var (revOk, revVal, revErr) = DocumentRevisionResolver.ReadDocumentRevision(
                        discoveredRoot,
                        $"{iterationId}/tasks.xml");
                    if (!revOk || revErr != null)
                    {
                        var envelope = new DiagnosticsEnvelope("task add", revErr ?? Diagnostic.Error(
                            DiagnosticCodes.XmlParseError,
                            $"Failed to resolve latest revision for '{iterationId}/tasks.xml'."));
                        Console.Error.Write(envelope.Format(format));
                        return 2;
                    }
                    effectiveExpectedRevision = revVal;
                }
                else if (int.TryParse(revisionArg, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRev) && parsedRev > 0)
                {
                    effectiveExpectedRevision = parsedRev;
                }
                else
                {
                    var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--revision must be a positive integer or 'latest'."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }
            else
            {
                var envelope = new DiagnosticsEnvelope("task add", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --expected-revision <N> or --revision latest must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, mutationEnvelope, diagnostics) = TaskAdder.Add(
                discoveredRoot,
                iterationId,
                effectiveExpectedRevision,
                requestXml,
                dryRun: dryRun);

            if (!success || diagnostics.Count > 0)
            {
                var diagEnvelope = new DiagnosticsEnvelope("task add", diagnostics);
                Console.Error.Write(diagEnvelope.Format(format));
                return diagEnvelope.GetExitCode();
            }

            if (mutationEnvelope != null)
            {
                Console.Out.Write(mutationEnvelope.Format(format));
            }

            return 0;
        });

        return addCmd;
    }

    private static Command BuildReviseCommand()
    {
        var reviseCmd = new Command("revise", "Elaborate task scope, constraints, dependencies, or acceptance criteria (mutating unless --dry-run)");

        var taskOption = new Option<string>("--task")
        {
            Description = "Task identifier following time-first grammar",
            Required = true
        };

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier; omitted auto-discovers active iteration"
        };

        var expectedRevisionOption = new Option<int?>("--expected-revision")
        {
            Description = "Expected positive integer revision of the target tasks.xml document (omitted auto-resolves)"
        };

        var addConstraintOption = new Option<string[]>("--add-constraint")
        {
            Description = "Add constraint to task (repeatable)",
            AllowMultipleArgumentsPerToken = true
        };

        var addCriterionOption = new Option<string[]>("--add-criterion")
        {
            Description = "Add acceptance criterion to task (repeatable)",
            AllowMultipleArgumentsPerToken = true
        };

        var addScopeOption = new Option<string[]>("--add-scope")
        {
            Description = "Add repository include path to scope (repeatable)",
            AllowMultipleArgumentsPerToken = true
        };

        var addDepOption = new Option<string[]>("--add-dependency")
        {
            Description = "Add prerequisite task dependency (repeatable)",
            AllowMultipleArgumentsPerToken = true
        };

        var summaryOption = new Option<string?>("--summary")
        {
            Description = "Revision rationale summary"
        };

        var actorOption = new Option<string?>("--actor")
        {
            Description = "Actor attribution (defaults to 'agent')"
        };

        var stdinOption = new Option<bool>("--stdin")
        {
            Description = "Read task-revise XML request from standard input (mutually exclusive with --file; exactly one required if XML input)"
        };

        var fileOption = new Option<string?>("--file")
        {
            Description = "Path to file containing task-revise XML request (mutually exclusive with --stdin; exactly one required if XML input)"
        };

        var dryRunOption = new Option<bool>("--dry-run")
        {
            Description = "Validate mutation preconditions and report prospective revision without writing"
        };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        reviseCmd.Add(taskOption);
        reviseCmd.Add(iterationOption);
        reviseCmd.Add(expectedRevisionOption);
        reviseCmd.Add(addConstraintOption);
        reviseCmd.Add(addCriterionOption);
        reviseCmd.Add(addScopeOption);
        reviseCmd.Add(addDepOption);
        reviseCmd.Add(summaryOption);
        reviseCmd.Add(actorOption);
        reviseCmd.Add(stdinOption);
        reviseCmd.Add(fileOption);
        reviseCmd.Add(dryRunOption);
        reviseCmd.Add(workspaceRootOption);
        reviseCmd.Add(formatOption);

        reviseCmd.SetAction(parseResult =>
        {
            var taskId = parseResult.GetValue(taskOption)!;
            var iterationId = parseResult.GetValue(iterationOption);
            var expectedRevision = parseResult.GetValue(expectedRevisionOption);
            var hasStdin = parseResult.GetValue(stdinOption);
            var filePath = parseResult.GetValue(fileOption);
            var dryRun = parseResult.GetValue(dryRunOption);
            var addConstraints = parseResult.GetValue(addConstraintOption);
            var addCriteria = parseResult.GetValue(addCriterionOption);
            var addScopes = parseResult.GetValue(addScopeOption);
            var addDeps = parseResult.GetValue(addDepOption);
            var summary = parseResult.GetValue(summaryOption);
            var actor = parseResult.GetValue(actorOption) ?? "agent";
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task revise", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(iterationId, discoveredRoot);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration is required when multiple or zero active iterations exist."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            string requestXml;
            if (hasStdin && !string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Specify either --stdin or --file, not both."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (hasStdin)
            {
                requestXml = Console.In.ReadToEnd();
            }
            else if (!string.IsNullOrWhiteSpace(filePath))
            {
                if (!File.Exists(filePath))
                {
                    var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Task revise XML file '{filePath}' does not exist."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }

                try
                {
                    requestXml = File.ReadAllText(filePath!);
                }
                catch (Exception ex)
                {
                    var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Failed to read file '{filePath}': {ex.Message}"));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }
            else
            {
                bool hasAdditive = (addConstraints != null && addConstraints.Length > 0) ||
                                   (addCriteria != null && addCriteria.Length > 0) ||
                                   (addScopes != null && addScopes.Length > 0) ||
                                   (addDeps != null && addDeps.Length > 0);

                if (!hasAdditive)
                {
                    var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "Specify --stdin, --file, or at least one of --add-constraint, --add-criterion, --add-scope, --add-dependency."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }

                var (snapshotOk, snapshot, snapshotDiagnostics) = ProjectSemanticIndex.LoadConsistent(discoveredRoot);
                if (!snapshotOk || snapshot == null)
                {
                    var envelope = new DiagnosticsEnvelope("task revise", snapshotDiagnostics);
                    Console.Error.Write(envelope.Format(format));
                    return envelope.GetExitCode();
                }
                var taskDocument = snapshot.TasksDocuments.FirstOrDefault(d => d.Document.IterationId == iterId);
                var taskElement = taskDocument?.Element.Elements("task").FirstOrDefault(t => (string?)t.Attribute("id") == taskId);
                if (taskElement == null)
                {
                    var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(DiagnosticCodes.ResourceNotFound, $"Task '{taskId}' was not found."));
                    Console.Error.Write(envelope.Format(format));
                    return envelope.GetExitCode();
                }
                var snapshotRevision = int.Parse(taskDocument!.Element.Attribute("revision")!.Value, CultureInfo.InvariantCulture);
                expectedRevision ??= snapshotRevision;
                if (expectedRevision != snapshotRevision)
                {
                    var envelope = new DiagnosticsEnvelope("task revise", new Diagnostic(DiagnosticCodes.RevisionConflict, "error",
                        $"Expected revision {expectedRevision} does not match actual revision {snapshotRevision}.",
                        taskDocument.Document.RelativePath, ExpectedRevision: expectedRevision, ActualRevision: snapshotRevision));
                    Console.Error.Write(envelope.Format(format));
                    return envelope.GetExitCode();
                }

                var nowUtc = TaskTimestampPolicy.Automatic(taskElement, DateTimeOffset.UtcNow);
                var isoTime = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var opId = $"{nowUtc:yyyyMMddTHHmmssZ}-taskrev-{Guid.NewGuid():N}";
                var recId = $"{nowUtc:yyyyMMddTHHmmssZ}-record-revise-{Guid.NewGuid():N}";
                var revSummary = summary ?? $"Revised task {taskId}.";

                var scopeSb = new StringBuilder();
                if (addScopes is { Length: > 0 })
                {
                    var scope = taskElement.Element("scope") is { } existingScope ? new XElement(existingScope) : new XElement("scope");
                    var repository = scope.Elements("repository").FirstOrDefault(r => (string?)r.Attribute("path") == ".");
                    if (repository == null)
                    {
                        repository = new XElement("repository", new XAttribute("path", "."));
                        scope.Add(repository);
                    }
                    foreach (var path in addScopes.Distinct(StringComparer.Ordinal))
                    {
                        if (repository.Elements("include").Any(i => (string?)i.Attribute("path") == path)) continue;
                        var include = new XElement("include", new XAttribute("path", path));
                        if (repository.Element("exclude") is { } exclude) exclude.AddBeforeSelf(include);
                        else repository.Add(include);
                    }
                    scopeSb.AppendLine(scope.ToString(SaveOptions.DisableFormatting));
                }

                var depsSb = new StringBuilder();
                if (addDeps is { Length: > 0 })
                {
                    var newDependencies = new XElement("add_dependencies");
                    foreach (var d in addDeps.Distinct(StringComparer.Ordinal))
                    {
                        if (taskElement.Element("dependencies")?.Elements("ref").Any(r => (string?)r.Attribute("target") == d) == true) continue;
                        if (!snapshot.ObjectsById.TryGetValue(d, out var matches) || matches.Count != 1 || matches[0].ElementName != "task")
                        {
                            var envelope = new DiagnosticsEnvelope("task revise", Diagnostic.Error(DiagnosticCodes.InvalidReferenceTargetType,
                                $"Dependency '{d}' must resolve to exactly one task in this workspace."));
                            Console.Error.Write(envelope.Format(format));
                            return envelope.GetExitCode();
                        }
                        var dependencyScope = matches[0].Document.RelativePath == taskDocument.Document.RelativePath ? "document" : "project";
                        newDependencies.Add(new XElement("ref", new XAttribute("scope", dependencyScope), new XAttribute("target", d), new XAttribute("relation", "depends-on")));
                    }
                    if (newDependencies.HasElements) depsSb.AppendLine(newDependencies.ToString(SaveOptions.DisableFormatting));
                }

                var constraintsSb = new StringBuilder();
                if (addConstraints is { Length: > 0 })
                {
                    constraintsSb.AppendLine("  <add_constraints>");
                    for (int i = 0; i < addConstraints.Length; i++)
                    {
                        var conId = $"{nowUtc:yyyyMMddTHHmmssZ}-con-{Guid.NewGuid():N}";
                        constraintsSb.AppendLine(CultureInfo.InvariantCulture, $"    <constraint id=\"{conId}\">{SecurityElement.Escape(addConstraints[i])}</constraint>");
                    }
                    constraintsSb.AppendLine("  </add_constraints>");
                }

                var criteriaSb = new StringBuilder();
                if (addCriteria is { Length: > 0 })
                {
                    criteriaSb.AppendLine("  <add_acceptance>");
                    for (int i = 0; i < addCriteria.Length; i++)
                    {
                        var critId = $"{nowUtc:yyyyMMddTHHmmssZ}-crit-{Guid.NewGuid():N}";
                        criteriaSb.AppendLine(CultureInfo.InvariantCulture, $"    <criterion id=\"{critId}\" status=\"pending\">{SecurityElement.Escape(addCriteria[i])}</criterion>");
                    }
                    criteriaSb.AppendLine("  </add_acceptance>");
                }

                var recordsSb = new StringBuilder();
                recordsSb.AppendLine("  <records>");
                recordsSb.AppendLine(CultureInfo.InvariantCulture, $"    <record id=\"{recId}\" kind=\"decision\" status=\"informational\" created_at=\"{isoTime}\" actor=\"{actor}\" operation_id=\"{opId}\">");
                recordsSb.AppendLine(CultureInfo.InvariantCulture, $"      <summary>{SecurityElement.Escape(revSummary)}</summary>");
                recordsSb.AppendLine("    </record>");
                recordsSb.AppendLine("  </records>");

                requestXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-revise id="{opId}" actor="{actor}" occurred_at="{isoTime}">
{scopeSb}{depsSb}{constraintsSb}{criteriaSb}{recordsSb}</task-revise>
""";
            }

            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(
                discoveredRoot,
                $"{iterId}/tasks.xml",
                expectedRevision);

            if (!revOk || revErr != null)
            {
                var envelope = new DiagnosticsEnvelope("task revise", revErr!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }
            expectedRevision = resolvedRev;

            var (success, mutationEnvelope, diagnostics) = TaskReviser.Revise(
                discoveredRoot,
                iterId,
                taskId,
                expectedRevision.Value,
                requestXml,
                dryRun: dryRun);

            if (!success || diagnostics.Count > 0)
            {
                var diagEnvelope = new DiagnosticsEnvelope("task revise", diagnostics);
                Console.Error.Write(diagEnvelope.Format(format));
                return diagEnvelope.GetExitCode();
            }

            if (mutationEnvelope != null)
            {
                Console.Out.Write(mutationEnvelope.Format(format));
            }

            return 0;
        });

        return reviseCmd;
    }

    private static Command BuildSplitCommand()
    {
        var splitCmd = new Command("split", "Split a task into two or more replacement subtasks and set terminal disposition on parent (mutating unless --dry-run). Template: task.split (inspect with 'dogdouspec template show --name task.split')");

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier following YYYYMMDD-name grammar",
            Required = true
        };

        var taskOption = new Option<string?>("--task")
        {
            Description = "Task identifier following time-first grammar",
            Required = true
        };

        var expectedRevisionOption = new Option<int?>("--expected-revision")
        {
            Description = "Expected positive integer revision of the target tasks.xml document",
            Required = false
        };

        var revisionOption = new Option<string?>("--revision")
        {
            Description = "Revision control: pass positive integer or 'latest' to auto-resolve from target document"
        };

        var stdinOption = new Option<bool>("--stdin")
        {
            Description = "Read task-split XML request from standard input (mutually exclusive with --file; exactly one required; template: task.split)"
        };

        var fileOption = new Option<string?>("--file")
        {
            Description = "Path to file containing task-split XML request (mutually exclusive with --stdin; exactly one required; template: task.split)"
        };

        var dryRunOption = new Option<bool>("--dry-run")
        {
            Description = "Validate mutation preconditions and report prospective revision without writing"
        };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        splitCmd.Add(iterationOption);
        splitCmd.Add(taskOption);
        splitCmd.Add(expectedRevisionOption);
        splitCmd.Add(revisionOption);
        splitCmd.Add(stdinOption);
        splitCmd.Add(fileOption);
        splitCmd.Add(dryRunOption);
        splitCmd.Add(workspaceRootOption);
        splitCmd.Add(formatOption);

        splitCmd.SetAction(parseResult =>
        {
            var iterationId = parseResult.GetValue(iterationOption);
            var taskId = parseResult.GetValue(taskOption);
            var expectedRevision = parseResult.GetValue(expectedRevisionOption);
            var revisionArg = parseResult.GetValue(revisionOption);
            var hasStdin = parseResult.GetValue(stdinOption);
            var filePath = parseResult.GetValue(fileOption);
            var dryRun = parseResult.GetValue(dryRunOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            if (hasStdin && !string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Specify either --stdin or --file, not both."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (!hasStdin && string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --stdin or --file must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            string requestXml;
            if (hasStdin)
            {
                requestXml = Console.In.ReadToEnd();
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Task split XML file '{filePath}' does not exist."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }

                try
                {
                    requestXml = File.ReadAllText(filePath!);
                }
                catch (Exception ex)
                {
                    var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Failed to read file '{filePath}': {ex.Message}"));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(iterationId))
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (isIterValid, _, iterErr) = PathSecurity.ValidateIterationId(iterationId);
            if (!isIterValid || iterErr != null)
            {
                var envelope = new DiagnosticsEnvelope("task split", iterErr ?? Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    $"Invalid iteration identifier '{iterationId}'."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (string.IsNullOrWhiteSpace(taskId))
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--task option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (!ProjectSemanticIndex.IsValidTimeFirstId(taskId))
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidIdGrammar,
                    $"Task identifier '{taskId}' does not conform to the time-first ID grammar."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task split", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            int effectiveExpectedRevision;
            if (expectedRevision.HasValue)
            {
                if (expectedRevision.Value <= 0)
                {
                    var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--expected-revision must be a positive integer."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
                effectiveExpectedRevision = expectedRevision.Value;
            }
            else if (!string.IsNullOrWhiteSpace(revisionArg))
            {
                if (string.Equals(revisionArg.Trim(), "latest", StringComparison.OrdinalIgnoreCase))
                {
                    var (revOk, revVal, revErr) = DocumentRevisionResolver.ReadDocumentRevision(
                        discoveredRoot,
                        $"{iterationId}/tasks.xml");
                    if (!revOk || revErr != null)
                    {
                        var envelope = new DiagnosticsEnvelope("task split", revErr ?? Diagnostic.Error(
                            DiagnosticCodes.XmlParseError,
                            $"Failed to resolve latest revision for '{iterationId}/tasks.xml'."));
                        Console.Error.Write(envelope.Format(format));
                        return 2;
                    }
                    effectiveExpectedRevision = revVal;
                }
                else if (int.TryParse(revisionArg, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRev) && parsedRev > 0)
                {
                    effectiveExpectedRevision = parsedRev;
                }
                else
                {
                    var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--revision must be a positive integer or 'latest'."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }
            else
            {
                var envelope = new DiagnosticsEnvelope("task split", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --expected-revision <N> or --revision latest must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, mutationEnvelope, diagnostics) = TaskSplitter.Split(
                discoveredRoot,
                iterationId,
                taskId,
                effectiveExpectedRevision,
                requestXml,
                dryRun: dryRun);

            if (!success || diagnostics.Count > 0)
            {
                var diagEnvelope = new DiagnosticsEnvelope("task split", diagnostics);
                Console.Error.Write(diagEnvelope.Format(format));
                return diagEnvelope.GetExitCode();
            }

            if (mutationEnvelope != null)
            {
                Console.Out.Write(mutationEnvelope.Format(format));
            }

            return 0;
        });

        return splitCmd;
    }

    private static Command BuildUpdateCommand()
    {
        var updateCmd = new Command("update", "Atomically update a task state, criteria, context, and records (mutating unless --dry-run). Template: task.update (inspect with 'dogdouspec template show --name task.update')");

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier following YYYYMMDD-name grammar",
            Required = true
        };

        var taskOption = new Option<string?>("--task")
        {
            Description = "Task identifier following time-first grammar",
            Required = true
        };

        var expectedRevisionOption = new Option<int?>("--expected-revision")
        {
            Description = "Expected positive integer revision of the target tasks.xml document",
            Required = false
        };

        var revisionOption = new Option<string?>("--revision")
        {
            Description = "Revision control: pass positive integer or 'latest' to auto-resolve from target document"
        };

        var stdinOption = new Option<bool>("--stdin")
        {
            Description = "Read task-update XML request from standard input (mutually exclusive with --file; exactly one required; template: task.update)"
        };

        var fileOption = new Option<string?>("--file")
        {
            Description = "Path to file containing task-update XML request (mutually exclusive with --stdin; exactly one required; template: task.update)"
        };

        var dryRunOption = new Option<bool>("--dry-run")
        {
            Description = "Validate mutation preconditions and report prospective revision without writing"
        };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        updateCmd.Add(iterationOption);
        updateCmd.Add(taskOption);
        updateCmd.Add(expectedRevisionOption);
        updateCmd.Add(revisionOption);
        updateCmd.Add(stdinOption);
        updateCmd.Add(fileOption);
        updateCmd.Add(dryRunOption);
        updateCmd.Add(workspaceRootOption);
        updateCmd.Add(formatOption);

        updateCmd.SetAction(parseResult =>
        {
            var iterationId = parseResult.GetValue(iterationOption);
            var taskId = parseResult.GetValue(taskOption);
            var expectedRevision = parseResult.GetValue(expectedRevisionOption);
            var revisionArg = parseResult.GetValue(revisionOption);
            var hasStdin = parseResult.GetValue(stdinOption);
            var filePath = parseResult.GetValue(fileOption);
            var dryRun = parseResult.GetValue(dryRunOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            // 1. Validate stdin vs file (mutually exclusive, exactly one required)
            if (hasStdin && !string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Specify either --stdin or --file, not both."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (!hasStdin && string.IsNullOrWhiteSpace(filePath))
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --stdin or --file must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            string requestXml;
            if (hasStdin)
            {
                requestXml = Console.In.ReadToEnd();
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Task update XML file '{filePath}' does not exist."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }

                try
                {
                    requestXml = File.ReadAllText(filePath!);
                }
                catch (Exception ex)
                {
                    var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        $"Failed to read file '{filePath}': {ex.Message}"));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(iterationId))
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (isIterValid, _, iterErr) = PathSecurity.ValidateIterationId(iterationId);
            if (!isIterValid || iterErr != null)
            {
                var envelope = new DiagnosticsEnvelope("task update", iterErr ?? Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    $"Invalid iteration identifier '{iterationId}'."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (string.IsNullOrWhiteSpace(taskId))
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--task option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            if (!ProjectSemanticIndex.IsValidTimeFirstId(taskId))
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidIdGrammar,
                    $"Task identifier '{taskId}' does not conform to the time-first ID grammar (YYYYMMDD-name or YYYYMMDDThhmmssZ-name)."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task update", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            int effectiveExpectedRevision;
            if (expectedRevision.HasValue)
            {
                if (expectedRevision.Value <= 0)
                {
                    var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--expected-revision must be a positive integer."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
                effectiveExpectedRevision = expectedRevision.Value;
            }
            else if (!string.IsNullOrWhiteSpace(revisionArg))
            {
                if (string.Equals(revisionArg.Trim(), "latest", StringComparison.OrdinalIgnoreCase))
                {
                    var (revOk, revVal, revErr) = DocumentRevisionResolver.ReadDocumentRevision(
                        discoveredRoot,
                        $"{iterationId}/tasks.xml");
                    if (!revOk || revErr != null)
                    {
                        var envelope = new DiagnosticsEnvelope("task update", revErr ?? Diagnostic.Error(
                            DiagnosticCodes.XmlParseError,
                            $"Failed to resolve latest revision for '{iterationId}/tasks.xml'."));
                        Console.Error.Write(envelope.Format(format));
                        return 2;
                    }
                    effectiveExpectedRevision = revVal;
                }
                else if (int.TryParse(revisionArg, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRev) && parsedRev > 0)
                {
                    effectiveExpectedRevision = parsedRev;
                }
                else
                {
                    var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                        DiagnosticCodes.InvalidArgument,
                        "--revision must be a positive integer or 'latest'."));
                    Console.Error.Write(envelope.Format(format));
                    return 2;
                }
            }
            else
            {
                var envelope = new DiagnosticsEnvelope("task update", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "Either --expected-revision <N> or --revision latest must be specified."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, mutationEnvelope, diagnostics) = TaskUpdater.Update(
                discoveredRoot,
                iterationId,
                taskId,
                effectiveExpectedRevision,
                requestXml,
                dryRun: dryRun);

            if (!success || diagnostics.Count > 0)
            {
                var diagEnvelope = new DiagnosticsEnvelope("task update", diagnostics);
                Console.Error.Write(diagEnvelope.Format(format));
                return diagEnvelope.GetExitCode();
            }

            if (mutationEnvelope != null)
            {
                Console.Out.Write(mutationEnvelope.Format(format));
            }

            return 0;
        });

        return updateCmd;
    }

    private static Command BuildNextCommand()
    {
        var nextCmd = new Command("next", "Derive the next actionable task in an iteration accounting for cross-iteration dependencies (read-only)");

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier; omitted auto-discovers exactly one active iteration"
        };

        var agentOption = new Option<string?>("--agent")
        {
            Description = "Filter tasks by assigned agent (or unassigned tasks eligible for agent)"
        };

        var taskOption = new Option<string?>("--task")
        {
            Description = "Target specific task ID to assess (optional)"
        };
        var staleDaysOption = new Option<int?>("--stale-days") { Description = "Advisory inactivity threshold in positive days" };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        nextCmd.Add(iterationOption);
        nextCmd.Add(agentOption);
        nextCmd.Add(taskOption);
        nextCmd.Add(staleDaysOption);
        nextCmd.Add(workspaceRootOption);
        nextCmd.Add(formatOption);

        nextCmd.SetAction(parseResult =>
        {
            var iterationId = parseResult.GetValue(iterationOption);
            var agent = parseResult.GetValue(agentOption);
            var targetTaskId = parseResult.GetValue(taskOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            var staleDays = parseResult.GetValue(staleDaysOption);
            if (staleDays is <= 0)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task next", Diagnostic.Error(DiagnosticCodes.InvalidArgument,
                    "--stale-days must be positive.")).Format(format));
                return 2;
            }
            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task next", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskNext.SelectNext(
                discoveredRoot,
                iterationId,
                agent,
                targetTaskId, staleDays);

            if (!success || diagnostics.Count > 0)
            {
                var envelope = new DiagnosticsEnvelope("task next", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            if (result != null)
            {
                Console.Out.Write(result.Format(format));
            }

            return 0;
        });

        return nextCmd;
    }

    private static Command BuildScopeCommand()
    {
        var scopeCmd = new Command("scope", "Verify changed repository paths against task declared repository scope (read-only)");

        var taskOption = new Option<string>("--task")
        {
            Description = "Task identifier following time-first grammar",
            Required = true
        };

        var iterationOption = new Option<string?>("--iteration")
        {
            Description = "Iteration identifier; omitted auto-discovers active iteration or resolves across workspace"
        };

        var pathOption = new Option<string[]>("--path")
        {
            Description = "Explicit changed repository-relative path to verify (repeatable)",
            AllowMultipleArgumentsPerToken = true
        };

        var gitRefOption = new Option<string?>("--git-ref")
        {
            Description = "Git reference to diff against working tree (e.g. HEAD, main)"
        };

        var gitRangeOption = new Option<string?>("--git-range")
        {
            Description = "Explicit two-reference Git diff range (e.g. main..HEAD, base...head)"
        };

        var worktreeOption = new Option<bool>("--worktree")
        {
            Description = "Verify all working tree changed and untracked files against declared scope"
        };

        var workspaceRootOption = new Option<string?>("--workspace-root")
        {
            Description = "Explicit path to workspace root or project directory containing .dogdouspec"
        };

        var formatOption = new Option<string?>("--format")
        {
            Description = "Output format (xml or human)"
        };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        scopeCmd.Add(taskOption);
        scopeCmd.Add(iterationOption);
        scopeCmd.Add(pathOption);
        scopeCmd.Add(gitRefOption);
        scopeCmd.Add(gitRangeOption);
        scopeCmd.Add(worktreeOption);
        scopeCmd.Add(workspaceRootOption);
        scopeCmd.Add(formatOption);

        // Add explain subcommand
        var explainCmd = BuildScopeExplainCommand();
        scopeCmd.Add(explainCmd);

        scopeCmd.SetAction(parseResult =>
        {
            var taskId = parseResult.GetValue(taskOption);
            var iterationId = parseResult.GetValue(iterationOption);
            var parsedPaths = parseResult.GetValue(pathOption);
            IReadOnlyList<string>? explicitPaths = parsedPaths is { Length: > 0 }
                ? parsedPaths
                : null;
            var gitRef = parseResult.GetValue(gitRefOption);
            var gitRange = parseResult.GetValue(gitRangeOption);
            var worktree = parseResult.GetValue(worktreeOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            if (string.IsNullOrWhiteSpace(taskId))
            {
                var envelope = new DiagnosticsEnvelope("task scope", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--task option is required."));
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(
                workspaceRoot,
                Environment.CurrentDirectory);

            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task scope", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskScopeVerifier.VerifyScope(
                discoveredRoot,
                taskId,
                iterationId,
                explicitPaths,
                gitRef,
                gitRange,
                worktree);

            if (!success || diagnostics.Count > 0)
            {
                var envelope = new DiagnosticsEnvelope("task scope", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            if (result != null)
            {
                Console.Out.Write(result.Format(format));
                return result.IsValid ? 0 : 1;
            }

            return 0;
        });

        return scopeCmd;
    }

    private static Command BuildScopeExplainCommand()
    {
        var explainCmd = new Command("explain", "Explain effective task scope rules and matched paths (read-only)");

        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID" };
        var pathOption = new Option<string[]>("--path") { AllowMultipleArgumentsPerToken = true, Description = "Explicit repository-relative path" };
        var gitRefOption = new Option<string?>("--git-ref") { Description = "Git reference" };
        var gitRangeOption = new Option<string?>("--git-range") { Description = "Git range" };
        var worktreeOption = new Option<bool>("--worktree") { Description = "Working tree changed and untracked files" };
        var workspaceRootOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format");
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, pathOption, gitRefOption, gitRangeOption, worktreeOption, workspaceRootOption, formatOption })
            explainCmd.Add(opt);

        explainCmd.SetAction(parseResult =>
        {
            var taskId = parseResult.GetValue(taskOption);
            var iterationId = parseResult.GetValue(iterationOption);
            var parsedPaths = parseResult.GetValue(pathOption);
            IReadOnlyList<string>? explicitPaths = parsedPaths is { Length: > 0 } ? parsedPaths : null;
            var gitRef = parseResult.GetValue(gitRefOption);
            var gitRange = parseResult.GetValue(gitRangeOption);
            var worktree = parseResult.GetValue(worktreeOption);
            var workspaceRoot = parseResult.GetValue(workspaceRootOption);
            var formatArg = parseResult.GetValue(formatOption);
            var format = WorkspaceCommand.ResolveFormat(formatArg);

            var (discoverSuccess, discoveredRoot, discoverError) = WorkspaceDiscovery.FindWorkspaceRoot(workspaceRoot, Environment.CurrentDirectory);
            if (!discoverSuccess || discoverError != null)
            {
                var envelope = new DiagnosticsEnvelope("task scope explain", discoverError!);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskScopeVerifier.VerifyScope(
                discoveredRoot,
                taskId!,
                iterationId,
                explicitPaths,
                gitRef,
                gitRange,
                worktree);

            if (!success || diagnostics.Count > 0)
            {
                var envelope = new DiagnosticsEnvelope("task scope explain", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return envelope.GetExitCode();
            }

            if (result != null)
            {
                Console.Out.Write(result.Format(format));
                return 0;
            }

            return 0;
        });

        return explainCmd;
    }

    private static Command BuildReviewCommand()
    {
        var command = new Command("review", "Submit a structured task review (mutating unless --dry-run; actor separation is provenance, not authenticated identity). Template: task.review (inspect with 'dogdouspec template show --name task.review')");

        command.Add(BuildReviewApproveCommand());
        command.Add(BuildReviewRequestChangesCommand());
        TaskReviewExperienceCommand.AddTo(command);

        var iteration = new Option<string?>("--iteration") { Description = "Iteration ID", Required = true };
        var task = new Option<string?>("--task") { Description = "Task ID", Required = true };
        var expectedRevision = new Option<int?>("--expected-revision") { Description = "Exact positive tasks.xml revision", Required = true };
        var stdin = new Option<bool>("--stdin") { Description = "Read task-review XML from standard input (mutually exclusive with --file; exactly one required; template: task.review)" };
        var file = new Option<string?>("--file") { Description = "Path to task-review XML (mutually exclusive with --stdin; exactly one required; template: task.review)" };
        var dryRun = new Option<bool>("--dry-run") { Description = "Validate mutation preconditions and report prospective revision without writing" };
        var workspace = new Option<string?>("--workspace-root") { Description = "Workspace root or project directory" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");
        foreach (var option in new Option[] { iteration, task, expectedRevision, stdin, file, dryRun, workspace, formatOption })
        {
            command.Add(option);
        }
        command.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var useStdin = parse.GetValue(stdin);
            var filePath = parse.GetValue(file);
            var iterVal = parse.GetValue(iteration);
            var taskVal = parse.GetValue(task);
            var isDryRun = parse.GetValue(dryRun);
            if (string.IsNullOrWhiteSpace(iterVal) || string.IsNullOrWhiteSpace(taskVal))
            {
                var diagnostic = Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Options --iteration and --task are required for raw task review.");
                Console.Error.Write(new DiagnosticsEnvelope("task review", diagnostic).Format(format));
                return 2;
            }
            if (useStdin == !string.IsNullOrWhiteSpace(filePath))
            {
                var diagnostic = Diagnostic.Error(DiagnosticCodes.InvalidArgument, "Specify exactly one of --stdin or --file.");
                Console.Error.Write(new DiagnosticsEnvelope("task review", diagnostic).Format(format));
                return 2;
            }
            string xml;
            if (useStdin)
            {
                xml = Console.In.ReadToEnd();
            }
            else if (File.Exists(filePath))
            {
                xml = File.ReadAllText(filePath!);
            }
            else
            {
                var diagnostic = Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Review request file '{filePath}' does not exist.");
                Console.Error.Write(new DiagnosticsEnvelope("task review", diagnostic).Format(format));
                return 2;
            }
            var revision = parse.GetValue(expectedRevision);
            if (!revision.HasValue || revision.Value <= 0)
            {
                var diagnostic = Diagnostic.Error(DiagnosticCodes.InvalidArgument, "--expected-revision must be positive.");
                Console.Error.Write(new DiagnosticsEnvelope("task review", diagnostic).Format(format));
                return 2;
            }
            var (found, root, error) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspace), Environment.CurrentDirectory);
            if (!found || error != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review", error!).Format(format));
                return 2;
            }
            var (success, envelope, diagnostics) = TaskReviewer.Submit(
                root, iterVal, taskVal, revision.Value, xml, dryRun: isDryRun);
            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var diagnosticEnvelope = new DiagnosticsEnvelope("task review", diagnostics);
                Console.Error.Write(diagnosticEnvelope.Format(format));
                return diagnosticEnvelope.GetExitCode();
            }
            Console.Out.Write(envelope.Format(format));
            return 0;
        });
        return command;
    }

    private static Command BuildReviewApproveCommand()
    {
        var cmd = new Command("approve", "Submit a structured approval for a task with review required (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID (omitted auto-resolves active iteration)" };
        var expectedRevOption = new Option<int?>("--expected-revision") { Description = "Expected tasks.xml revision (omitted auto-resolves)" };
        var actorOption = new Option<string?>("--actor") { Description = "Reviewer actor attribution (defaults to 'reviewer')" };
        var summaryOption = new Option<string?>("--summary") { Description = "Approval summary (defaults to 'Approved task review')" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format"); formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, expectedRevOption, actorOption, summaryOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findErr) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || findErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review approve", findErr!).Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(parse.GetValue(iterationOption), root);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review approve", Diagnostic.Error(DiagnosticCodes.InvalidArgument, "--iteration is required when multiple or zero active iterations exist.")).Format(format));
                return 2;
            }

            var taskId = parse.GetValue(taskOption)!;
            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{iterId}/tasks.xml", parse.GetValue(expectedRevOption));
            if (!revOk || revErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review approve", revErr!).Format(format));
                return 2;
            }
            var expectedRev = resolvedRev;

            var occurredAt = parse.GetValue(occurredAtOption);
            DateTimeOffset nowUtc;
            if (!string.IsNullOrWhiteSpace(occurredAt))
            {
                if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out nowUtc))
                {
                    Console.Error.Write(new DiagnosticsEnvelope("task review approve", Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format.")).Format(format));
                    return 2;
                }
            }
            else
            {
                var (snapshotOk, snapshot, snapshotDiagnostics) = ProjectSemanticIndex.LoadConsistent(root);
                if (!snapshotOk || snapshot == null)
                {
                    var failure = new DiagnosticsEnvelope("task review approve", snapshotDiagnostics);
                    Console.Error.Write(failure.Format(format));
                    return failure.GetExitCode();
                }
                var currentTask = snapshot.AllTasks.FirstOrDefault(t => t.Id == taskId && t.Document.IterationId == iterId);
                nowUtc = currentTask == null ? DateTimeOffset.UtcNow : TaskTimestampPolicy.Automatic(currentTask.Element, DateTimeOffset.UtcNow);
            }
            var isoTime = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var opId = $"{nowUtc:yyyyMMddTHHmmssZ}-taskrev-{Guid.NewGuid():N}";
            var subId = $"{nowUtc:yyyyMMddTHHmmssZ}-sub-{Guid.NewGuid():N}";
            var actor = parse.GetValue(actorOption) ?? "reviewer";
            var summary = parse.GetValue(summaryOption) ?? $"Approved task review for {taskId}.";

            var xml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-review id="{opId}" actor="{actor}" occurred_at="{isoTime}">
  <submission id="{subId}" disposition="approved">
    <summary>{SecurityElement.Escape(summary)}</summary>
  </submission>
</task-review>
""";

            var (success, envelope, diagnostics) = TaskReviewer.Submit(root, iterId, taskId, expectedRev, xml);
            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var diagEnv = new DiagnosticsEnvelope("task review approve", diagnostics);
                Console.Error.Write(diagEnv.Format(format));
                return diagEnv.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildReviewRequestChangesCommand()
    {
        var cmd = new Command("request-changes", "Submit changes-requested for a task under review (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID (omitted auto-resolves active iteration)" };
        var expectedRevOption = new Option<int?>("--expected-revision") { Description = "Expected tasks.xml revision (omitted auto-resolves)" };
        var actorOption = new Option<string?>("--actor") { Description = "Reviewer actor attribution (defaults to 'reviewer')" };
        var summaryOption = new Option<string>("--summary") { Required = true, Description = "Summary of requested changes" };
        var impactOption = new Option<string?>("--impact") { Description = "Impact of requested changes (optional)" };
        var findingIdOption = new Option<string?>("--finding-id") { Description = "Finding record ID (optional)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format"); formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, expectedRevOption, actorOption, summaryOption, impactOption, findingIdOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findErr) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || findErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review request-changes", findErr!).Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(parse.GetValue(iterationOption), root);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review request-changes", Diagnostic.Error(DiagnosticCodes.InvalidArgument, "--iteration is required when multiple or zero active iterations exist.")).Format(format));
                return 2;
            }

            var taskId = parse.GetValue(taskOption)!;
            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{iterId}/tasks.xml", parse.GetValue(expectedRevOption));
            if (!revOk || revErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task review request-changes", revErr!).Format(format));
                return 2;
            }
            var expectedRev = resolvedRev;

            var occurredAt = parse.GetValue(occurredAtOption);
            DateTimeOffset nowUtc;
            if (!string.IsNullOrWhiteSpace(occurredAt))
            {
                if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out nowUtc))
                {
                    Console.Error.Write(new DiagnosticsEnvelope("task review request-changes", Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format.")).Format(format));
                    return 2;
                }
            }
            else
            {
                var (snapshotOk, snapshot, snapshotDiagnostics) = ProjectSemanticIndex.LoadConsistent(root);
                if (!snapshotOk || snapshot == null)
                {
                    var failure = new DiagnosticsEnvelope("task review request-changes", snapshotDiagnostics);
                    Console.Error.Write(failure.Format(format));
                    return failure.GetExitCode();
                }
                var currentTask = snapshot.AllTasks.FirstOrDefault(t => t.Id == taskId && t.Document.IterationId == iterId);
                nowUtc = currentTask == null ? DateTimeOffset.UtcNow : TaskTimestampPolicy.Automatic(currentTask.Element, DateTimeOffset.UtcNow);
            }
            var isoTime = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var opId = $"{nowUtc:yyyyMMddTHHmmssZ}-taskrev-{Guid.NewGuid():N}";
            var subId = $"{nowUtc:yyyyMMddTHHmmssZ}-sub-{Guid.NewGuid():N}";
            var findingId = parse.GetValue(findingIdOption) ?? $"{nowUtc:yyyyMMddTHHmmssZ}-finding-{Guid.NewGuid():N}";
            var actor = parse.GetValue(actorOption) ?? "reviewer";
            var summary = parse.GetValue(summaryOption)!;
            var impact = parse.GetValue(impactOption) ?? summary;

            var xml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-review id="{opId}" actor="{actor}" occurred_at="{isoTime}">
  <submission id="{subId}" disposition="changes-requested" finding_id="{findingId}">
    <summary>{SecurityElement.Escape(summary)}</summary>
    <impact>{SecurityElement.Escape(impact)}</impact>
  </submission>
</task-review>
""";

            var (success, envelope, diagnostics) = TaskReviewer.Submit(root, iterId, taskId, expectedRev, xml);
            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var diagEnv = new DiagnosticsEnvelope("task review request-changes", diagnostics);
                Console.Error.Write(diagEnv.Format(format));
                return diagEnv.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildStartCommand()
    {
        var cmd = new Command("start", "Conveniently transition a pending task to in-progress (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID (omitted auto-resolves if single iteration)" };
        var summaryOption = new Option<string?>("--summary") { Description = "Start record summary rationale (optional)" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor attribution (defaults to 'agent')" };
        var expectedRevOption = new Option<int?>("--expected-revision") { Description = "Expected tasks.xml revision (omitted auto-resolves current revision)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format");
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, summaryOption, actorOption, expectedRevOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findErr) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || findErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task start", findErr!).Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(parse.GetValue(iterationOption), root);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                var diagEnv = new DiagnosticsEnvelope("task start", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration is required when multiple or zero candidate iterations exist."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            var taskId = parse.GetValue(taskOption)!;
            var tasksPath = Path.Combine(root, iterId, "tasks.xml");
            if (!File.Exists(tasksPath))
            {
                var diagEnv = new DiagnosticsEnvelope("task start", Diagnostic.Error(
                    DiagnosticCodes.DocumentNotFound,
                    $"tasks.xml not found for iteration '{iterId}'."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            XDocument tasksDoc;
            try { tasksDoc = XDocument.Load(tasksPath); }
            catch (Exception ex)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task start", Diagnostic.Error(DiagnosticCodes.XmlParseError, $"Failed to load tasks.xml: {ex.Message}")).Format(format));
                return 2;
            }

            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{iterId}/tasks.xml", parse.GetValue(expectedRevOption));
            if (!revOk || revErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task start", revErr!).Format(format));
                return 2;
            }
            var expectedRev = resolvedRev;

            var taskElem = tasksDoc.Descendants("task").FirstOrDefault(t => string.Equals((string?)t.Attribute("id"), taskId, StringComparison.Ordinal));
            var occurredAt = parse.GetValue(occurredAtOption);
            DateTimeOffset nowUtc;
            if (!string.IsNullOrWhiteSpace(occurredAt))
            {
                if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out nowUtc))
                {
                    Console.Error.Write(new DiagnosticsEnvelope("task start", Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format.")).Format(format));
                    return 2;
                }
            }
            else
            {
                nowUtc = TaskTimestampPolicy.Automatic(taskElem ?? new XElement("task"), DateTimeOffset.UtcNow);
            }
            var isoTime = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var opId = $"{nowUtc:yyyyMMddTHHmmssZ}-taskstart-{Guid.NewGuid():N}";
            var recId = $"{nowUtc:yyyyMMddTHHmmssZ}-record-start-{Guid.NewGuid():N}";
            var actor = parse.GetValue(actorOption) ?? "agent";
            var summary = parse.GetValue(summaryOption) ?? $"Started task {taskId}.";

            var requestXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  transition="start"
  actor="{actor}"
  occurred_at="{isoTime}">
  <records>
    <record
      id="{recId}"
      kind="start"
      status="informational"
      created_at="{isoTime}"
      actor="{actor}"
      operation_id="{opId}">
      <summary>{SecurityElement.Escape(summary)}</summary>
    </record>
  </records>
</task-update>
""";

            var (success, envelope, diagnostics) = TaskUpdater.Update(
                root,
                iterId,
                taskId,
                expectedRev,
                requestXml);

            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var d = new DiagnosticsEnvelope("task start", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildVerifyCommand()
    {
        var cmd = new Command("verify", "Conveniently transition an in-progress task to verification (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID (omitted auto-resolves if single iteration)" };
        var coversOption = new Option<string[]>("--covers") { AllowMultipleArgumentsPerToken = true, Description = "Repeatable criterion target ID covered by this verification" };
        var summaryOption = new Option<string?>("--summary") { Description = "Verification record summary rationale (optional)" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor attribution (defaults to 'agent')" };
        var expectedRevOption = new Option<int?>("--expected-revision") { Description = "Expected tasks.xml revision (omitted auto-resolves current revision)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format");
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, coversOption, summaryOption, actorOption, expectedRevOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findErr) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || findErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task verify", findErr!).Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(parse.GetValue(iterationOption), root);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                var diagEnv = new DiagnosticsEnvelope("task verify", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration is required when multiple or zero candidate iterations exist."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            var taskId = parse.GetValue(taskOption)!;
            var tasksPath = Path.Combine(root, iterId, "tasks.xml");
            if (!File.Exists(tasksPath))
            {
                var diagEnv = new DiagnosticsEnvelope("task verify", Diagnostic.Error(
                    DiagnosticCodes.DocumentNotFound,
                    $"tasks.xml not found for iteration '{iterId}'."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            XDocument tasksDoc;
            try { tasksDoc = XDocument.Load(tasksPath); }
            catch (Exception ex)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task verify", Diagnostic.Error(DiagnosticCodes.XmlParseError, $"Failed to load tasks.xml: {ex.Message}")).Format(format));
                return 2;
            }

            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{iterId}/tasks.xml", parse.GetValue(expectedRevOption));
            if (!revOk || revErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task verify", revErr!).Format(format));
                return 2;
            }
            var expectedRev = resolvedRev;

            var taskElem = tasksDoc.Descendants("task").FirstOrDefault(t => string.Equals((string?)t.Attribute("id"), taskId, StringComparison.Ordinal));
            var taskCriteria = taskElem?.Descendants("criterion").Select(c => (string?)c.Attribute("id")).Where(id => !string.IsNullOrWhiteSpace(id)).ToList() ?? new List<string?>();

            var coversList = (parse.GetValue(coversOption) ?? Array.Empty<string>()).ToList();
            if (coversList.Count == 0 && taskCriteria.Count > 0)
            {
                coversList = taskCriteria!;
            }

            var occurredAt = parse.GetValue(occurredAtOption);
            DateTimeOffset nowUtc;
            if (!string.IsNullOrWhiteSpace(occurredAt))
            {
                if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out nowUtc))
                {
                    Console.Error.Write(new DiagnosticsEnvelope("task verify", Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format.")).Format(format));
                    return 2;
                }
            }
            else
            {
                nowUtc = DateTimeOffset.UtcNow;
                var taskCreatedAtStr = (string?)taskElem?.Attribute("created_at");
                if (!string.IsNullOrWhiteSpace(taskCreatedAtStr) && DateTimeOffset.TryParse(taskCreatedAtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedCreated) && nowUtc < parsedCreated)
                {
                    nowUtc = parsedCreated;
                }
                var taskUpdatedAtStr = (string?)taskElem?.Attribute("updated_at");
                if (!string.IsNullOrWhiteSpace(taskUpdatedAtStr) && DateTimeOffset.TryParse(taskUpdatedAtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedUpdated) && nowUtc < parsedUpdated)
                {
                    nowUtc = parsedUpdated;
                }
            }
            var isoTime = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var opId = $"{nowUtc:yyyyMMddTHHmmssZ}-taskverify-{Guid.NewGuid():N}";
            var recId = $"{nowUtc:yyyyMMddTHHmmssZ}-record-verify-{Guid.NewGuid():N}";
            var actor = parse.GetValue(actorOption) ?? "agent";
            var summary = parse.GetValue(summaryOption) ?? $"Verified task {taskId}.";

            var coversSb = new StringBuilder();
            if (coversList.Count > 0)
            {
                coversSb.AppendLine("      <covers>");
                foreach (var cov in coversList)
                {
                    coversSb.AppendLine(CultureInfo.InvariantCulture, $"        <ref scope=\"document\" target=\"{cov}\" relation=\"covers\"/>");
                }
                coversSb.AppendLine("      </covers>");
            }

            var requestXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  transition="verify"
  actor="{actor}"
  occurred_at="{isoTime}">
  <records>
    <record
      id="{recId}"
      kind="verification"
      status="informational"
      created_at="{isoTime}"
      actor="{actor}"
      operation_id="{opId}">
      <summary>{SecurityElement.Escape(summary)}</summary>
{coversSb}    </record>
  </records>
</task-update>
""";

            var (success, envelope, diagnostics) = TaskUpdater.Update(
                root,
                iterId,
                taskId,
                expectedRev,
                requestXml);

            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var d = new DiagnosticsEnvelope("task verify", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildFinishCommand()
    {
        var cmd = new Command("finish", "Run missing transitions sequentially to done and mark criteria passed; report all revisions or partial progress, preserving review gates (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var iterationOption = new Option<string?>("--iteration") { Description = "Iteration ID (omitted auto-resolves if single iteration)" };
        var coversOption = new Option<string[]>("--covers") { AllowMultipleArgumentsPerToken = true, Description = "Repeatable criterion target ID covered by completion" };
        var summaryOption = new Option<string?>("--summary") { Description = "Completion summary rationale (optional)" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor attribution (defaults to 'agent')" };
        var expectedRevOption = new Option<int?>("--expected-revision") { Description = "Expected tasks.xml revision (omitted auto-resolves current revision)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root");
        var formatOption = new Option<string?>("--format");
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterationOption, coversOption, summaryOption, actorOption, expectedRevOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, findErr) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || findErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task finish", findErr!).Format(format));
                return 2;
            }

            var iterId = IterationCommand.ResolveIterationId(parse.GetValue(iterationOption), root);
            if (string.IsNullOrWhiteSpace(iterId))
            {
                var diagEnv = new DiagnosticsEnvelope("task finish", Diagnostic.Error(
                    DiagnosticCodes.InvalidArgument,
                    "--iteration is required when multiple or zero candidate iterations exist."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            var taskId = parse.GetValue(taskOption)!;
            var tasksPath = Path.Combine(root, iterId, "tasks.xml");
            if (!File.Exists(tasksPath))
            {
                var diagEnv = new DiagnosticsEnvelope("task finish", Diagnostic.Error(
                    DiagnosticCodes.DocumentNotFound,
                    $"tasks.xml not found for iteration '{iterId}'."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            XDocument tasksDoc;
            try { tasksDoc = XDocument.Load(tasksPath); }
            catch (Exception ex)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task finish", Diagnostic.Error(DiagnosticCodes.XmlParseError, $"Failed to load tasks.xml: {ex.Message}")).Format(format));
                return 2;
            }

            var (revOk, resolvedRev, revErr) = DocumentRevisionResolver.ResolveExpectedRevision(root, $"{iterId}/tasks.xml", parse.GetValue(expectedRevOption));
            if (!revOk || revErr != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task finish", revErr!).Format(format));
                return 2;
            }
            var curRev = resolvedRev;
            var initialRevision = curRev;
            var transitions = new List<MutationTransition>();
            void WritePartial()
            {
                if (transitions.Count == 0) return;
                Console.Out.Write(new MutationEnvelope("task finish", new[] { new MutatedDocument($"{iterId}/tasks.xml", curRev, initialRevision) },
                    transitions: transitions, partial: true).Format(format));
            }

            var taskElem = tasksDoc.Descendants("task").FirstOrDefault(t => string.Equals((string?)t.Attribute("id"), taskId, StringComparison.Ordinal));
            if (taskElem == null)
            {
                var diagEnv = new DiagnosticsEnvelope("task finish", Diagnostic.Error(
                    DiagnosticCodes.DocumentNotFound,
                    $"Task '{taskId}' not found in iteration '{iterId}'."));
                Console.Error.Write(diagEnv.Format(format));
                return 2;
            }

            var currentStatus = (string?)taskElem.Attribute("status") ?? "pending";
            var taskCriteria = taskElem.Descendants("criterion").Select(c => (string?)c.Attribute("id")).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();

            var coversList = (parse.GetValue(coversOption) ?? Array.Empty<string>()).ToList();
            if (coversList.Count == 0 && taskCriteria.Count > 0)
            {
                coversList = taskCriteria!;
            }

            var actor = parse.GetValue(actorOption) ?? "agent";
            var summary = parse.GetValue(summaryOption) ?? $"Completed task {taskId}.";

            var occurredAt = parse.GetValue(occurredAtOption);
            DateTimeOffset nowUtc;
            if (!string.IsNullOrWhiteSpace(occurredAt))
            {
                if (!DateTimeOffset.TryParse(occurredAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out nowUtc))
                {
                    Console.Error.Write(new DiagnosticsEnvelope("task finish", Diagnostic.Error(DiagnosticCodes.InvalidArgument, $"Invalid occurred-at timestamp '{occurredAt}'. Expected ISO 8601 UTC format.")).Format(format));
                    return 2;
                }
            }
            else
            {
                nowUtc = DateTimeOffset.UtcNow;
                var taskCreatedAtStr = (string?)taskElem.Attribute("created_at");
                if (!string.IsNullOrWhiteSpace(taskCreatedAtStr) && DateTimeOffset.TryParse(taskCreatedAtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedCreated) && nowUtc < parsedCreated)
                {
                    nowUtc = parsedCreated;
                }
                var taskUpdatedAtStr = (string?)taskElem.Attribute("updated_at");
                if (!string.IsNullOrWhiteSpace(taskUpdatedAtStr) && DateTimeOffset.TryParse(taskUpdatedAtStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedUpdated) && nowUtc < parsedUpdated)
                {
                    nowUtc = parsedUpdated;
                }
            }

            // Step 1: If pending, transition to in-progress (start)
            if (string.Equals(currentStatus, "pending", StringComparison.OrdinalIgnoreCase))
            {
                var stepTime = nowUtc;
                var isoTime = stepTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var opId = $"{stepTime:yyyyMMddTHHmmssZ}-taskstart-{Guid.NewGuid():N}";
                var recId = $"{stepTime:yyyyMMddTHHmmssZ}-record-start-{Guid.NewGuid():N}";

                var startReqXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  transition="start"
  actor="{actor}"
  occurred_at="{isoTime}">
  <records>
    <record
      id="{recId}"
      kind="start"
      status="informational"
      created_at="{isoTime}"
      actor="{actor}"
      operation_id="{opId}">
      <summary>Started task {taskId}.</summary>
    </record>
  </records>
</task-update>
""";
                var (startSuccess, _, startDiags) = TaskUpdater.Update(root, iterId, taskId, curRev, startReqXml);
                if (!startSuccess || startDiags.Count > 0)
                {
                    WritePartial();
                    var d = new DiagnosticsEnvelope("task finish", startDiags);
                    Console.Error.Write(d.Format(format));
                    return d.GetExitCode();
                }
                transitions.Add(new MutationTransition("start", currentStatus, "in-progress", $"{iterId}/tasks.xml", curRev, curRev + 1));
                curRev++;
                currentStatus = "in-progress";

            }

            // Step 2: If in-progress, transition to verification (verify)
            if (string.Equals(currentStatus, "in-progress", StringComparison.OrdinalIgnoreCase))
            {
                var stepTime = nowUtc;
                var isoTime = stepTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var opId = $"{stepTime:yyyyMMddTHHmmssZ}-taskverify-{Guid.NewGuid():N}";
                var recId = $"{stepTime:yyyyMMddTHHmmssZ}-record-verify-{Guid.NewGuid():N}";

                var verifyCovers = new StringBuilder();
                if (coversList.Count > 0)
                {
                    verifyCovers.AppendLine("      <covers>");
                    foreach (var cov in coversList)
                    {
                        verifyCovers.AppendLine(CultureInfo.InvariantCulture, $"        <ref scope=\"document\" target=\"{cov}\" relation=\"covers\"/>");
                    }
                    verifyCovers.AppendLine("      </covers>");
                }

                var verifyReqXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  transition="verify"
  actor="{actor}"
  occurred_at="{isoTime}">
  <records>
    <record
      id="{recId}"
      kind="verification"
      status="informational"
      created_at="{isoTime}"
      actor="{actor}"
      operation_id="{opId}">
      <summary>Verified task {taskId}.</summary>
{verifyCovers}    </record>
  </records>
</task-update>
""";
                var (verifySuccess, _, verifyDiags) = TaskUpdater.Update(root, iterId, taskId, curRev, verifyReqXml);
                if (!verifySuccess || verifyDiags.Count > 0)
                {
                    WritePartial();
                    var d = new DiagnosticsEnvelope("task finish", verifyDiags);
                    Console.Error.Write(d.Format(format));
                    return d.GetExitCode();
                }
                transitions.Add(new MutationTransition("verify", currentStatus, "verification", $"{iterId}/tasks.xml", curRev, curRev + 1));
                curRev++;
                currentStatus = "verification";

            }

            // Step 3: Transition verification to done (complete)
            {
                var stepTime = nowUtc;
                var isoTime = stepTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var opId = $"{stepTime:yyyyMMddTHHmmssZ}-taskcomplete-{Guid.NewGuid():N}";
                var compRecId = $"{stepTime:yyyyMMddTHHmmssZ}-record-complete-{Guid.NewGuid():N}";

                var criteriaSb = new StringBuilder();
                if (taskCriteria.Count > 0)
                {
                    criteriaSb.AppendLine("  <acceptance>");
                    foreach (var crit in taskCriteria)
                    {
                        criteriaSb.AppendLine(CultureInfo.InvariantCulture, $"    <criterion target=\"{crit}\" result=\"passed\"/>");
                    }
                    criteriaSb.AppendLine("  </acceptance>");
                }

                var compCovers = new StringBuilder();
                if (coversList.Count > 0)
                {
                    compCovers.AppendLine("      <covers>");
                    foreach (var cov in coversList)
                    {
                        compCovers.AppendLine(CultureInfo.InvariantCulture, $"        <ref scope=\"document\" target=\"{cov}\" relation=\"covers\"/>");
                    }
                    compCovers.AppendLine("      </covers>");
                }

                var compReqXml = $"""
<?xml version="1.0" encoding="utf-8"?>
<task-update
  id="{opId}"
  transition="complete"
  actor="{actor}"
  occurred_at="{isoTime}">
{criteriaSb}  <records>
    <record
      id="{compRecId}"
      kind="completion"
      status="informational"
      created_at="{isoTime}"
      actor="{actor}"
      operation_id="{opId}">
      <summary>{SecurityElement.Escape(summary)}</summary>
{compCovers}    </record>
  </records>
</task-update>
""";

                var (success, envelope, diagnostics) = TaskUpdater.Update(
                    root,
                    iterId,
                    taskId,
                    curRev,
                    compReqXml);

                if (!success || diagnostics.Count > 0 || envelope == null)
                {
                    WritePartial();
                    var d = new DiagnosticsEnvelope("task finish", diagnostics);
                    Console.Error.Write(d.Format(format));
                    return d.GetExitCode();
                }

                var finalRevision = envelope.Documents[0].Revision;
                transitions.Add(new MutationTransition("complete", currentStatus, "done", $"{iterId}/tasks.xml", curRev, finalRevision));
                Console.Out.Write(new MutationEnvelope("task finish", new[] { new MutatedDocument($"{iterId}/tasks.xml", finalRevision, initialRevision) },
                    transitions: transitions).Format(format));
                return 0;
            }
        });

        return cmd;
    }

    private static Command BuildBlockCommand()
    {
        var cmd = new Command("block", "Record a structured blocker finding and transition task to blocked (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID to block" };
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional)" };
        var revOption = new Option<int?>("--expected-revision") { Description = "Expected revision of tasks.xml (optional)" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor recording the blocker (default: agent)" };
        var summaryOption = new Option<string>("--summary") { Required = true, Description = "Summary rationale of why the task is blocked" };
        var kindOption = new Option<string?>("--blocker-kind") { Description = "Blocker category/kind (default: external)" };
        var ownerOption = new Option<string?>("--blocker-owner") { Description = "Entity responsible for resolving blocker (default: owner)" };
        var reviewAtOption = new Option<string?>("--blocker-review-at") { Description = "Target recheck timestamp in compact UTC format (yyyyMMddTHHmmssZ)" };
        var conditionOption = new Option<string?>("--condition") { Description = "Resolution condition required to unblock" };
        var nextActionOption = new Option<string?>("--next-action") { Description = "Action to take when blocker is resolved" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var recordOnlyOption = new Option<bool>("--record-only") { Description = "Record structured blocker finding without transitioning task status away from in-progress" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root directory (optional)" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterOption, revOption, actorOption, summaryOption, kindOption, ownerOption, reviewAtOption, conditionOption, nextActionOption, occurredAtOption, recordOnlyOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task block", err!).Format(format));
                return 2;
            }

            var (success, envelope, diagnostics) = TaskBlock.Block(
                root,
                parse.GetValue(taskOption)!,
                iterationId: parse.GetValue(iterOption),
                expectedRevision: parse.GetValue(revOption),
                actor: parse.GetValue(actorOption),
                summary: parse.GetValue(summaryOption)!,
                blockerKind: parse.GetValue(kindOption),
                blockerOwner: parse.GetValue(ownerOption),
                blockerReviewAt: parse.GetValue(reviewAtOption),
                condition: parse.GetValue(conditionOption),
                nextAction: parse.GetValue(nextActionOption),
                occurredAt: parse.GetValue(occurredAtOption),
                recordOnly: parse.GetValue(recordOnlyOption));

            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var d = new DiagnosticsEnvelope("task block", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildResumeCommand()
    {
        var cmd = new Command("resume", "Resolve blocker findings and resume a blocked task to in-progress (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID to resume" };
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional)" };
        var revOption = new Option<int?>("--expected-revision") { Description = "Expected revision of tasks.xml (optional)" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor resuming the task (default: agent)" };
        var summaryOption = new Option<string?>("--summary") { Description = "Summary explanation of blocker resolution (required when resolving active findings)" };
        var findingOption = new Option<string?>("--finding") { Description = "Specific blocker finding ID to resolve (mutually exclusive with --all)" };
        var allOption = new Option<bool>("--all") { Description = "Resolve all active blocker findings and unblock task (mutually exclusive with --finding)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root directory (optional)" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterOption, revOption, actorOption, summaryOption, findingOption, allOption, occurredAtOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task resume", err!).Format(format));
                return 2;
            }

            var (success, envelope, diagnostics) = TaskResume.Resume(
                root,
                parse.GetValue(taskOption)!,
                iterationId: parse.GetValue(iterOption),
                expectedRevision: parse.GetValue(revOption),
                actor: parse.GetValue(actorOption),
                summary: parse.GetValue(summaryOption),
                findingId: parse.GetValue(findingOption),
                all: parse.GetValue(allOption),
                occurredAt: parse.GetValue(occurredAtOption));

            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var d = new DiagnosticsEnvelope("task resume", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildBlockersCommand()
    {
        var cmd = new Command("blockers", "Query active blockers and recheck queue for an iteration (read-only)");
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional, auto-detects active iteration)" };
        var taskOption = new Option<string?>("--task") { Description = "Filter by task ID (optional)" };
        var ownerOption = new Option<string?>("--owner") { Description = "Filter by blocker owner (optional)" };
        var kindOption = new Option<string?>("--kind") { Description = "Filter by blocker kind (optional)" };
        var dueOnlyOption = new Option<bool>("--due-only") { Description = "Only show blockers that are due or overdue" };
        var modeOption = new Option<string?>("--mode") { Description = "Filter by blocker mode ('all', 'record-only', 'blocking')" };
        modeOption.AcceptOnlyFromAmong("all", "record-only", "blocking");
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root directory (optional)" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { iterOption, taskOption, ownerOption, kindOption, dueOnlyOption, modeOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task blockers", err!).Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskBlockers.Query(
                root,
                iterationId: parse.GetValue(iterOption),
                taskId: parse.GetValue(taskOption),
                owner: parse.GetValue(ownerOption),
                kind: parse.GetValue(kindOption),
                dueOnly: parse.GetValue(dueOnlyOption),
                mode: parse.GetValue(modeOption));

            if (!success || diagnostics.Count > 0 || result == null)
            {
                var d = new DiagnosticsEnvelope("task blockers", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(result.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildContextCommand()
    {
        var cmd = new Command("context", "Read bounded task context, including iteration and task constraints, before execution or resumption (read-only)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID to query context for" };
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional, auto-detects active iteration)" };
        var maxBytesOption = new Option<int?>("--max-bytes") { Description = "Maximum output size bound in bytes (default: 32768)" };
        var noHistoryOption = new Option<bool>("--no-history") { Description = "Omit supplemental history; retain essential iteration and task constraints" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root directory (optional)" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");

        foreach (var opt in new Option[] { taskOption, iterOption, maxBytesOption, noHistoryOption, workspaceOption, formatOption })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task context", err!).Format(format));
                return 2;
            }

            var (success, result, diagnostics) = TaskContextQuery.Query(
                root,
                parse.GetValue(taskOption)!,
                iterationId: parse.GetValue(iterOption),
                maxBytes: parse.GetValue(maxBytesOption) ?? 32768,
                noHistory: parse.GetValue(noHistoryOption));

            if (!success || diagnostics.Count > 0 || result == null)
            {
                var d = new DiagnosticsEnvelope("task context", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(result.Format(format));
            return 0;
        });

        return cmd;
    }

    private static Command BuildRecordCommand()
    {
        var cmd = new Command("record", "Add a structured record (verification, finding, resolution, completion, discussion) to a task (mutating)");
        var taskOption = new Option<string>("--task") { Required = true, Description = "Task ID" };
        var kindOption = new Option<string>("--kind") { Required = true, Description = "Record kind (verification, finding, resolution, completion, discussion)" };
        kindOption.AcceptOnlyFromAmong("verification", "finding", "resolution", "completion", "discussion", "question", "attempt", "decision", "handoff");
        var summaryOption = new Option<string>("--summary") { Required = true, Description = "Record summary prose (automatically XML-escaped)" };
        var iterOption = new Option<string?>("--iteration") { Description = "Iteration ID (optional)" };
        var statusOption = new Option<string?>("--status") { Description = "Record status (informational, active, resolved, superseded)" };
        statusOption.AcceptOnlyFromAmong("informational", "active", "resolved", "superseded");
        var coversOption = new Option<string[]>("--covers") { AllowMultipleArgumentsPerToken = true, Description = "Target criterion or entity ID(s) covered by this record" };
        var resolveOption = new Option<string[]>("--resolve") { AllowMultipleArgumentsPerToken = true, Description = "Target finding/record ID(s) resolved by this record" };
        var actorOption = new Option<string?>("--actor") { Description = "Actor recording the entry (default: agent)" };
        var recordedByOption = new Option<string?>("--recorded-by") { Description = "Optional declared recorder alias; never inferred from the operating system" };
        var revOption = new Option<int?>("--expected-revision") { Description = "Expected revision of tasks.xml (optional)" };
        var contextOption = new Option<string?>("--context") { Description = "Context or precondition prose (automatically XML-escaped)" };
        var impactOption = new Option<string?>("--impact") { Description = "Impact prose (automatically XML-escaped)" };
        var outcomeOption = new Option<string?>("--outcome") { Description = "Outcome prose (automatically XML-escaped)" };
        var occurredAtOption = new Option<string?>("--occurred-at") { Description = "ISO 8601 UTC timestamp (optional)" };
        var workspaceOption = new Option<string?>("--workspace-root") { Description = "Workspace root directory (optional)" };
        var formatOption = new Option<string?>("--format") { Description = "Output format (xml or human)" };
        formatOption.AcceptOnlyFromAmong("xml", "human");
        var checkCommand = new Option<string?>("--check-command") { Description = "Command recorded as an existing structured check; requires --check-result" };
        var checkResult = new Option<string?>("--check-result") { Description = "Structured check result" };
        checkResult.AcceptOnlyFromAmong("passed", "failed", "skipped");
        var checkExit = new Option<int?>("--check-exit-code") { Description = "Structured command exit code" };
        var checkKind = new Option<string?>("--check-kind") { Description = "Structured check kind (default command)" };
        var checkSummary = new Option<string?>("--check-summary") { Description = "Structured check summary (default record summary)" };

        foreach (var opt in new Option[] { taskOption, kindOption, summaryOption, iterOption, statusOption, coversOption, resolveOption, actorOption, recordedByOption, revOption, contextOption, impactOption, outcomeOption, occurredAtOption, workspaceOption, formatOption,
                     checkCommand, checkResult, checkExit, checkKind, checkSummary })
            cmd.Add(opt);

        cmd.SetAction(parse =>
        {
            var format = WorkspaceCommand.ResolveFormat(parse.GetValue(formatOption));
            var hasCheck = parse.GetValue(checkCommand) != null || parse.GetValue(checkResult) != null || parse.GetValue(checkExit).HasValue || parse.GetValue(checkKind) != null || parse.GetValue(checkSummary) != null;
            if (hasCheck && (parse.GetValue(checkResult) == null || (parse.GetValue(checkExit).HasValue && parse.GetValue(checkCommand) == null)))
            {
                Console.Error.Write(new DiagnosticsEnvelope("task record", Diagnostic.Error(DiagnosticCodes.InvalidArgument,
                    "A structured check requires --check-result; --check-exit-code also requires --check-command.")).Format(format));
                return 2;
            }
            var (found, root, err) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspaceOption), Environment.CurrentDirectory);
            if (!found || err != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task record", err!).Format(format));
                return 2;
            }

            var (success, envelope, diagnostics) = TaskRecord.Record(
                root,
                parse.GetValue(taskOption)!,
                parse.GetValue(kindOption)!,
                parse.GetValue(summaryOption)!,
                iterationId: parse.GetValue(iterOption),
                expectedRevision: parse.GetValue(revOption),
                status: parse.GetValue(statusOption),
                actor: parse.GetValue(actorOption),
                covers: parse.GetValue(coversOption),
                resolve: parse.GetValue(resolveOption),
                context: parse.GetValue(contextOption),
                impact: parse.GetValue(impactOption),
                outcome: parse.GetValue(outcomeOption),
                occurredAt: parse.GetValue(occurredAtOption),
                checks: hasCheck ? new[] { new TaskRecordCheck(parse.GetValue(checkKind) ?? "command", parse.GetValue(checkResult)!,
                    parse.GetValue(checkSummary) ?? parse.GetValue(summaryOption)!, parse.GetValue(checkCommand), parse.GetValue(checkExit)) } : null,
                recordedBy: parse.GetValue(recordedByOption));

            if (!success || diagnostics.Count > 0 || envelope == null)
            {
                var d = new DiagnosticsEnvelope("task record", diagnostics);
                Console.Error.Write(d.Format(format));
                return d.GetExitCode();
            }

            Console.Out.Write(envelope.Format(format));
            return 0;
        });

        return cmd;
    }
}
