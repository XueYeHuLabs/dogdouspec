using System.CommandLine;
using System.Globalization;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Tasks;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Cli.Commands;

internal static class TaskTransferCommand
{
    internal static Command BuildCommand()
    {
        var cmd = new Command("transfer", "Atomically transfer a task and optionally carry active findings to a successor in another iteration");
        var task = new Option<string>("--task") { Required = true, Description = "Source task ID" };
        var from = new Option<string>("--iteration") { Required = true, Description = "Source iteration ID" };
        var to = new Option<string>("--to-iteration") { Required = true, Description = "Destination iteration ID" };
        var fromRev = new Option<int>("--expected-revision") { Required = true, Description = "Exact source tasks revision" };
        var toRev = new Option<int>("--expected-to-revision") { Required = true, Description = "Exact destination tasks revision" };
        var title = new Option<string>("--successor-title") { Required = true };
        var summary = new Option<string>("--summary") { Required = true, Description = "Explicit transfer rationale" };
        var carry = new Option<bool>("--carry-findings") { Description = "Carry active findings with source citations; supersede the original findings" };
        var origins = new Option<string[]>("--origin") { AllowMultipleArgumentsPerToken = true, Description = "Approved destination requirement IDs; otherwise supports the destination iteration" };
        var id = new Option<string?>("--successor-id") { Description = "Replayable successor ID; defaults to the operation ID plus a suffix" };
        var op = new Option<string?>("--operation-id") { Description = "Replayable transfer operation ID" };
        var actor = new Option<string?>("--actor") { Description = "Declared attribution alias (default: agent)" };
        var recordedBy = new Option<string?>("--recorded-by") { Description = "Optional recorder alias, separate from actor" };
        var dry = new Option<bool>("--dry-run");
        var workspace = new Option<string?>("--workspace-root");
        var format = new Option<string?>("--format");
        format.AcceptOnlyFromAmong("xml", "human");
        foreach (var option in new Option[] { task, from, to, fromRev, toRev, title, summary, carry, origins, id, op, actor, recordedBy, dry, workspace, format })
            cmd.Add(option);
        cmd.SetAction(parse =>
        {
            var outputFormat = WorkspaceCommand.ResolveFormat(parse.GetValue(format));
            var (found, root, error) = WorkspaceDiscovery.FindWorkspaceRoot(parse.GetValue(workspace), Environment.CurrentDirectory);
            if (!found || error != null)
            {
                Console.Error.Write(new DiagnosticsEnvelope("task transfer", error!).Format(outputFormat));
                return 2;
            }
            var operation = parse.GetValue(op) ?? $"{DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)}-transfer-{Guid.NewGuid():N}";
            var successor = parse.GetValue(id) ?? operation + "-task";
            var (ok, envelope, diagnostics) = TaskTransfer.Transfer(root, parse.GetValue(from)!, parse.GetValue(task)!,
                parse.GetValue(to)!, parse.GetValue(fromRev), parse.GetValue(toRev), operation, successor,
                parse.GetValue(title)!, parse.GetValue(summary)!, parse.GetValue(carry), parse.GetValue(origins) ?? [],
                parse.GetValue(actor) ?? "agent", dryRun: parse.GetValue(dry), recordedBy: parse.GetValue(recordedBy));
            if (!ok || envelope == null)
            {
                var errors = new DiagnosticsEnvelope("task transfer", diagnostics);
                Console.Error.Write(errors.Format(outputFormat));
                return errors.GetExitCode();
            }
            Console.Out.Write(envelope.Format(outputFormat));
            return 0;
        });
        return cmd;
    }
}
