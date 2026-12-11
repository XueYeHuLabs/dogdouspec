using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DogdouSpec.Cli.Commands;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Formatting;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            var rootDescription = """
DogdouSpec CLI - iteration-first XML/XPath project workspace engine

AI AGENT SETUP & WORKFLOW:
  1. Initialize a new workspace & skills  : dogdouspec workspace init
  2. Inspect existing Skill upgrade facts : dogdouspec skill status --format xml
  3. Read focused upgrade guidance        : dogdouspec skill guide --file references/upgrade.md
  4. Select next ready task to implement  : dogdouspec task next --format xml
  5. View instant progress summary card   : dogdouspec summary --format markdown

COLLABORATIVE SKILL UPGRADES:
  Inspect differences with skill diff; explain customization with optional skill record --summary.
  Read recent intent with skill records. Full guidance: dogdouspec skill guide --all
  Upgrade advice is informational; skill sync --force remains the caller's overwrite choice.

PERSISTENCE & GOVERNANCE:
  Semantic agent results belong in tasks.xml records, not external report folders.
  In Git-backed governed work, validate and checkpoint managed .dogdouspec state;
  DogdouSpec never stages or commits repository files on your behalf.
""";

            var rootCommand = new RootCommand(rootDescription);

            rootCommand.Add(WorkspaceCommand.BuildCommand());
            rootCommand.Add(IterationCommand.BuildCommand());
            rootCommand.Add(SummaryCommand.BuildCommand());
            rootCommand.Add(SchemaCommand.BuildCommand());
            rootCommand.Add(TemplateCommand.BuildCommand());
            rootCommand.Add(ValidateCommand.BuildCommand());
            rootCommand.Add(QueryCommand.BuildCommand());
            rootCommand.Add(SearchCommand.BuildCommand());
            rootCommand.Add(AppendCommand.BuildCommand());
            rootCommand.Add(TaskCommand.BuildCommand());
            rootCommand.Add(RequirementCommand.BuildCommand());
            rootCommand.Add(ChangeCommand.BuildCommand());
            rootCommand.Add(BacklogCommand.BuildCommand());
            rootCommand.Add(KnowledgeCommand.BuildCommand());
            rootCommand.Add(TransactionCommand.BuildCommand());
            rootCommand.Add(SkillCommand.BuildCommand());

            var parseResult = rootCommand.Parse(args);
            if (parseResult.Errors.Count > 0)
            {
                var format = WorkspaceCommand.ResolveFormat(GetFormatArg(parseResult, args));
                var diagnostics = parseResult.Errors
                    .Select(e => Diagnostic.Error(DiagnosticCodes.InvalidArgument, e.Message))
                    .ToList();
                var envelope = new DiagnosticsEnvelope("dogdouspec", diagnostics);
                Console.Error.Write(envelope.Format(format));
                return 2;
            }

            Diagnostic? selectionAdvisory = null;
            var command = parseResult.CommandResult;
            if (command.Command.Action != null && ReferenceEquals(parseResult.Action, command.Command.Action) &&
                command.Command.Options.Any(option => option.Name == "--workspace-root") &&
                !(command.Parent is CommandResult { Command.Name: "workspace" } && command.Command.Name == "init") &&
                parseResult.GetResult("--workspace-root") is not OptionResult { Implicit: false })
            {
                var (found, selected, _) = WorkspaceDiscovery.FindWorkspaceRoot(null, Environment.CurrentDirectory);
                if (found)
                    selectionAdvisory = WorkspaceDiscovery.GetSelectionAdvisory(selected, Environment.GetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE"));
            }
            return Invoke(parseResult, args, selectionAdvisory);
        }
        catch (Exception ex)
        {
            var envelope = new DiagnosticsEnvelope("dogdouspec", Diagnostic.Error(
                DiagnosticCodes.InvalidArgument,
                $"Unhandled CLI error: {ex.Message}"));
            Console.Error.Write(envelope.Format(OutputFormat.Human));
            return 2;
        }
    }

    private static string? GetFormatArg(ParseResult parseResult, string[] args)
    {
        if (parseResult.GetResult("--format") is OptionResult optionResult && !optionResult.Errors.Any() &&
            optionResult.GetValueOrDefault<string>() is string format)
            return format;

        // Unknown commands may not register --format. Honor it for parse diagnostics
        // without reading invalid option values or treating tokens after -- as options.
        if (parseResult.Errors.Count > 0)
        {
            for (var i = 0; i < args.Length && args[i] != "--"; i++)
            {
                if (args[i] == "--format" && i + 1 < args.Length)
                    return args[i + 1];
                if (args[i].StartsWith("--format=", StringComparison.Ordinal))
                    return args[i]["--format=".Length..];
            }
        }
        return null;
    }

    internal static int Invoke(ParseResult parseResult, string[] args, Diagnostic? selectionAdvisory)
    {
        if (selectionAdvisory == null)
            return parseResult.Invoke();

        var originalError = Console.Error;
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode;
        try
        {
            Console.SetError(captured);
            exitCode = parseResult.Invoke();
        }
        finally
        {
            Console.SetError(originalError);
        }

        var stderr = captured.ToString();
        if (exitCode == 0)
        {
            var format = WorkspaceCommand.ResolveFormat(GetFormatArg(parseResult, args));
            var advisory = new DiagnosticsEnvelope("workspace selection", selectionAdvisory);
            if (format != OutputFormat.Xml || stderr.Length == 0)
                stderr += advisory.Format(format);
            else
            {
                // Commands may already have emitted warnings. Keep one XML document
                // and preserve their diagnostic attributes and command attribution.
                XDocument? document;
                try
                {
                    document = XDocument.Parse(stderr);
                }
                catch (XmlException)
                {
                    document = null;
                }
                if (document?.Root?.Name.LocalName == "diagnostics")
                {
                    document.Root.Add(XDocument.Parse(advisory.ToXmlString()).Root!.Elements());
                    var settings = new XmlWriterSettings
                    {
                        Indent = true,
                        IndentChars = "  ",
                        OmitXmlDeclaration = false,
                        Encoding = new UTF8Encoding(false),
                        NewLineHandling = NewLineHandling.Replace,
                        NewLineChars = "\n"
                    };
                    using var stream = new MemoryStream();
                    using (var writer = XmlWriter.Create(stream, settings))
                        document.Save(writer);
                    stderr = Encoding.UTF8.GetString(stream.ToArray()) + "\n";
                }
                else
                {
                    // Preserve unrelated stderr and keep the advisory on its own line.
                    if (!stderr.EndsWith('\n')) stderr += "\n";
                    stderr += advisory.ToHumanString();
                }
            }
        }
        originalError.Write(stderr);
        return exitCode;
    }
}
