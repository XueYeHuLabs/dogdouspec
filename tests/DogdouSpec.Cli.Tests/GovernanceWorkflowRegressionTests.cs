using System.CommandLine;
using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using DogdouSpec.Cli;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Resources;
using DogdouSpec.Core.Serialization;
using DogdouSpec.Core.Tasks;
using DogdouSpec.Core.Time;
using DogdouSpec.Core.Transactions;
using DogdouSpec.Core.Validation;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Cli.Tests;

[TestClass]
public sealed class GovernanceWorkflowRegressionTests
{
    private const string Source = "20000101-source";
    private const string Destination = "20000101-destination";
    private const string First = "20000101-task-first";
    private const string Second = "20000101-task-second";
    private static readonly string[] ExpectedSelectionWarnings = ["EMPTY_QUERY_RESULT", "LINKED_CHECKOUT_WORKSPACE"];
    private static readonly string[] ExpectedDependencyScopes = ["document", "iteration", "project"];
    private static readonly string[] ExpectedDependencyRelations = ["depends-on", "related-to", "supports"];
    private string _root = null!;
    private DateTime _start;
    private int _serial;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "workflow-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _start = DateTime.UtcNow;
        _serial = 0;
        Success("workspace", "init");
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private (int Code, string Output, string Error) Run(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var code = Program.Main([.. args, "--workspace-root", _root, "--format", "xml"]);
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private XElement Success(params string[] args)
    {
        var result = Run(args);
        Assert.AreEqual(0, result.Code, result.Error);
        return XElement.Parse(result.Output);
    }

    private (int Code, string Output, string Error) RunImplicit(string[] args, string? directory = null)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalDirectory = Environment.CurrentDirectory;
        var originalHome = Environment.GetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Environment.CurrentDirectory = directory ?? _root;
            Environment.SetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE", null);
            Console.SetOut(output);
            Console.SetError(error);
            return (Program.Main(args), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Environment.CurrentDirectory = originalDirectory;
            Environment.SetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE", originalHome);
        }
    }

    private void Failure(string diagnostic, params string[] args)
    {
        var result = Run(args);
        Assert.AreNotEqual(0, result.Code);
        StringAssert.Contains(result.Error, diagnostic);
    }

    private string PathFor(string iteration, string document = "tasks.xml") => Path.Combine(_root, ".dogdouspec", iteration, document);
    private XElement Read(string iteration, string document = "tasks.xml") => XElement.Load(PathFor(iteration, document));
    private string Revision(string iteration, string document = "tasks.xml") => (string)Read(iteration, document).Attribute("revision")!;
    private string At() => _start.AddSeconds(30).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    private string Id(string suffix) => $"{_start.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)}-{suffix}-{++_serial}";
    private string Request(XElement xml)
    {
        var file = Path.Combine(_root, $"request-{++_serial}.xml");
        xml.Save(file);
        return file;
    }
    private void Create(string iteration) =>
        Success("iteration", "create", "--id", iteration, "--kind", "feature", "--activate", "--criterion", "The fixture is verified.");

    private void AddTask(string iteration, string id, bool start = true)
    {
        string[] args = ["task", "quick", "--iteration", iteration, "--title", "Fixture task", "--scope", "src/example.cs",
            "--why", "Exercise the workflow", "--done-when", "Fixture criteria are met", "--id", id, "--operation-id", Id("quick")];
        Success(start ? [.. args, "--start"] : args);
    }

    private string Finding(string iteration, string task, string summary)
    {
        var result = Success("task", "record", "--iteration", iteration, "--task", task, "--kind", "finding", "--summary", summary);
        Assert.AreEqual("task record", (string?)result.Attribute("command"));
        return (string)result.Element("record")!.Attribute("id")!;
    }

    private XElement Confirmation(string iteration, string action, string? id = null) => new("iteration-confirmation",
        new XAttribute("id", id ?? Id("confirm")), new XAttribute("iteration", iteration), new XAttribute("action", action),
        new XAttribute("expected_spec_revision", Revision(iteration, "spec.xml")), new XAttribute("expected_tasks_revision", Revision(iteration)),
        new XAttribute("actor", "owner"), new XAttribute("recorded_by", "relay"), new XAttribute("decided_at", At()),
        new XElement("summary", "Fixture owner decision."));

    private XElement Change(params object[] content) => new("change-apply", new XAttribute("id", Id("apply")),
        new XAttribute("actor", "agent"), new XAttribute("occurred_at", At()), new XElement("summary", "Fixture disposition."), content);
    private string[] ApplyArgs(XElement xml, string? revision = null) => ["change", "apply", "--iteration", Source,
        "--expected-spec-revision", Revision(Source, "spec.xml"), "--expected-tasks-revision", revision ?? Revision(Source),
        "--file", Request(xml)];
    private static XElement Resolve(string task, string finding) => new("finding", new XAttribute("task", task), new XAttribute("target", finding));
    private static XElement DisposeTask(string task) => new("task", new XAttribute("target", task), new XAttribute("transition", "supersede"),
        new XAttribute("rationale", "Replacement work."));

    [TestMethod]
    public void Replan_DispositionRejectsUnresolvedFindings_MultiOwnerReplayAndLegacyRecovery()
    {
        Create(Source);
        AddTask(Source, First);
        AddTask(Source, Second);
        var old = Finding(Source, First, "Earlier open issue.");
        var current = Id("current-finding");
        var another = Id("other-finding");
        var baseline = (string)Read(Source, "spec.xml").Element("product")!.Element("requirements")!.Element("requirement")!.Attribute("id")!;
        const string replacement = "20000101-requirement-replacement";
        XElement ProposalFinding(string task, string finding) => new("finding_record", new XAttribute("task", task),
            new XElement("record", new XAttribute("id", finding), new XAttribute("kind", "finding"), new XAttribute("status", "active"),
                new XAttribute("created_at", At()), new XAttribute("actor", "agent"), new XElement("summary", "Replan finding.")));
        XElement Freeze(string task) => new("task", new XAttribute("target", task), new XAttribute("reason", "Fixture replan."));
        var proposal = new XElement("change-propose", new XAttribute("id", Id("proposal")), new XAttribute("actor", "agent"),
            new XAttribute("occurred_at", At()), new XElement("summary", "Replace baseline."),
            ProposalFinding(First, current), ProposalFinding(Second, another),
            new XElement("freeze_tasks", Freeze(First), Freeze(Second)),
            new XElement("proposed_requirements", new XElement("requirement",
                new XAttribute("id", replacement), new XAttribute("status", "proposed"),
                new XElement("index", new XElement("summary", "Replacement requirement.")),
                new XElement("statement", "Use the replacement approach."),
                new XElement("rationale", "Exercise governed replanning."),
                new XElement("sources", new XElement("ref", new XAttribute("scope", "document"), new XAttribute("target", baseline), new XAttribute("relation", "supersedes"))),
                new XElement("records", new XElement("record", new XAttribute("id", Id("requirement-history")), new XAttribute("kind", "discussion"),
                    new XAttribute("status", "informational"), new XAttribute("created_at", At()), new XAttribute("actor", "agent"),
                    new XElement("summary", "Requirement history."))))));
        string[] proposalArgs = ["change", "propose", "--iteration", Source, "--expected-spec-revision", Revision(Source, "spec.xml"),
            "--expected-tasks-revision", Revision(Source), "--file", Request(proposal)];
        Success(proposalArgs);
        Assert.AreEqual("true", (string?)Success(proposalArgs).Attribute("already_applied"));
        var replan = Confirmation(Source, "replan");
        replan.Add(new XElement("requirements",
            new XElement("requirement", new XAttribute("target", baseline), new XAttribute("decision", "superseded")),
            new XElement("requirement", new XAttribute("target", replacement), new XAttribute("decision", "approved"))));
        Success("iteration", "confirm", "--file", Request(replan));
        Assert.AreEqual("relay", (string?)Read(Source, "spec.xml").Element("confirmations")!.Elements("confirmation").Last().Attribute("recorded_by"));
        var ready = Success("iteration", "readiness", "--iteration", Source, "--phase", "activation");
        Assert.AreEqual("false", (string?)ready.Attribute("technically_ready"));
        var before = File.ReadAllBytes(PathFor(Source));
        var incomplete = Change(new XElement("resolve_findings", Resolve(First, current)),
            new XElement("task_dispositions", DisposeTask(First)));
        Failure("TASK_ACTIVE_FINDING_BLOCKS_COMPLETION", ApplyArgs(incomplete));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source)));
        XElement History() => new("record", new XAttribute("id", Id("history")), new XAttribute("kind", "discussion"),
            new XAttribute("status", "informational"), new XAttribute("actor", "agent"), new XAttribute("created_at", At()),
            new XElement("summary", "Fixture history."));
        var firstDisposition = DisposeTask(First);
        firstDisposition.Add(History());
        var secondDisposition = DisposeTask(Second);
        secondDisposition.Add(History());
        var successor = new XElement(Read(Source).Elements("task").First());
        successor.SetAttributeValue("id", "20000101-task-successor");
        successor.SetAttributeValue("status", "pending");
        successor.SetAttributeValue("started_at", null);
        successor.SetAttributeValue("created_at", At());
        successor.SetAttributeValue("updated_at", At());
        successor.Element("origin")!.ReplaceNodes(new XElement("ref", new XAttribute("scope", "iteration"),
            new XAttribute("relation", "implements"), new XAttribute("target", replacement)));
        successor.Element("acceptance")!.Element("criterion")!.SetAttributeValue("id", "20000101-task-successor-done");
        successor.Element("index")!.Elements("term").Where(t => (string?)t.Attribute("key") == "status").Remove();
        successor.Element("records")!.ReplaceNodes(History());
        var apply = Change(new XElement("resolve_findings", Resolve(First, old), Resolve(First, current), Resolve(Second, another)),
            new XElement("task_dispositions", firstDisposition, secondDisposition), new XElement("add_tasks", successor));
        var applyArgs = ApplyArgs(apply);
        Success(applyArgs);
        Assert.AreEqual("true", (string?)Success(applyArgs).Attribute("already_applied"));
        Assert.AreEqual(2, Read(Source).Elements("task").Count(t => (string?)t.Attribute("status") == "superseded"));
        Success("validate");
        // Construct a legacy fixture that predates the disposition guard.
        var legacy = Read(Source);
        var legacyTask = legacy.Elements("task").Single(t => (string?)t.Attribute("id") == First);
        legacyTask.Descendants("record").Single(r => (string?)r.Attribute("id") == old).SetAttributeValue("status", "active");
        legacy.Save(PathFor(Source));
        var timestamp = (string?)legacyTask.Attribute("updated_at");
        Failure("ITERATION_COMPLETION_PREDICATE_FAILED", "iteration", "confirm", "--file", Request(Confirmation(Source, "continue")));
        var recovery = ApplyArgs(Change(new XElement("resolve_findings", Resolve(First, old))));
        Success(recovery);
        Assert.AreEqual("true", (string?)Success(recovery).Attribute("already_applied"));
        var recovered = Read(Source).Elements("task").Single(t => (string?)t.Attribute("id") == First);
        Assert.AreEqual(timestamp, (string?)recovered.Attribute("updated_at"));
        Assert.AreEqual("superseded", (string?)recovered.Attribute("status"));
        Assert.AreEqual("resolved", (string?)recovered.Descendants("record").Single(r => (string?)r.Attribute("id") == old).Attribute("status"));
        Assert.IsTrue(recovered.Descendants("record").Any(r => (string?)r.Attribute("kind") == "resolution" &&
            r.Descendants("ref").Any(reference => (string?)reference.Attribute("target") == old)));
        Success("iteration", "confirm", "--file", Request(Confirmation(Source, "continue")));
        Success("validate");
    }

    [TestMethod]
    public void Transfer_CarriesFindingsAtomically_WithPreviewReplayAndRevisionChecks()
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        var finding = Finding(Source, First, "Carry this issue to successor.");
        var fallbackFinding = Finding(Source, First, "Carry another issue.");
        var fixture = Read(Source);
        var originalFinding = fixture.Descendants("record").Single(r => (string?)r.Attribute("id") == finding);
        originalFinding.SetAttributeValue("recorded_by", "original-recorder");
        originalFinding.Add(new XElement("options", Enumerable.Range(1, 2).Select(n => new XElement("option",
            new XAttribute("id", $"20000101-source-option-{n}"), new XAttribute("disposition", "proposed"),
            new XElement("summary", $"Alternative {n}"), new XElement("reason", "Fixture alternative.")))));
        fixture.Save(PathFor(Source));
        var operation = Id("transfer");
        const string successor = "20000101-task-successor";
        string[] args = ["task", "transfer", "--iteration", Source, "--task", First, "--to-iteration", Destination,
            "--expected-revision", Revision(Source), "--expected-to-revision", Revision(Destination),
            "--successor-title", "Successor task", "--summary", "Move remaining work", "--operation-id", operation, "--successor-id", successor,
            "--recorded-by", "transfer-recorder"];
        var beforeSource = File.ReadAllBytes(PathFor(Source));
        var beforeDestination = File.ReadAllBytes(PathFor(Destination));
        Failure("TASK_ACTIVE_FINDING_BLOCKS_COMPLETION", args);
        var stale = args.ToArray();
        stale[Array.IndexOf(stale, "--expected-to-revision") + 1] = "99";
        Failure("REVISION_CONFLICT", [.. stale, "--carry-findings"]);
        var preview = Success([.. args, "--carry-findings", "--dry-run"]);
        Assert.AreEqual("true", (string?)preview.Attribute("dry_run"));
        CollectionAssert.AreEqual(beforeSource, File.ReadAllBytes(PathFor(Source)));
        CollectionAssert.AreEqual(beforeDestination, File.ReadAllBytes(PathFor(Destination)));
        var result = Success([.. args, "--carry-findings"]);
        Assert.AreEqual(2, result.Elements("document").Count());
        Assert.AreEqual(4, result.Elements("record").Count());
        Assert.AreEqual(successor, (string?)result.Element("record")!.Attribute("task"));
        var replay = Success([.. args, "--carry-findings"]);
        Assert.AreEqual("true", (string?)replay.Attribute("already_applied"));
        CollectionAssert.AreEqual(result.Elements("record").Select(r => r.ToString()).ToArray(), replay.Elements("record").Select(r => r.ToString()).ToArray());
        CollectionAssert.AreEqual(result.Elements("record").Select(r => r.ToString()).ToArray(), preview.Elements("record").Select(r => r.ToString()).ToArray());
        var divergent = args.ToArray();
        divergent[Array.IndexOf(divergent, "--summary") + 1] = "Different transfer intent";
        Failure("IDEMPOTENCY_CONFLICT", [.. divergent, "--carry-findings"]);
        var divergentDestination = args.ToArray();
        divergentDestination[Array.IndexOf(divergentDestination, "--to-iteration") + 1] = "20000101-other-destination";
        Create("20000101-other-destination");
        Failure("IDEMPOTENCY_CONFLICT", [.. divergentDestination, "--carry-findings"]);
        var divergentRecorder = args.ToArray();
        divergentRecorder[Array.IndexOf(divergentRecorder, "--recorded-by") + 1] = "different-recorder";
        Failure("IDEMPOTENCY_CONFLICT", [.. divergentRecorder, "--carry-findings"]);
        var source = Read(Source).Element("task")!;
        Assert.AreEqual("transferred", (string?)source.Attribute("status"));
        Assert.AreEqual("superseded", (string?)source.Descendants("record").Single(r => (string?)r.Attribute("id") == finding).Attribute("status"));
        var target = Read(Destination).Element("task")!;
        Assert.AreEqual("pending", (string?)target.Attribute("status"));
        var carried = target.Descendants("record").Single(r => (string?)r.Attribute("id") == operation + "-finding-1");
        Assert.AreEqual("active", (string?)carried.Attribute("status"));
        Assert.AreEqual(finding, (string?)carried.Element("sources")!.Element("ref")!.Attribute("target"));
        Assert.AreEqual("original-recorder", (string?)carried.Attribute("recorded_by"));
        CollectionAssert.AreEqual(new[] { operation + "-finding-1-option-1", operation + "-finding-1-option-2" },
            carried.Descendants("option").Select(o => (string)o.Attribute("id")!).ToArray());
        Assert.AreEqual("transfer-recorder", (string?)target.Descendants("record").Single(r =>
            r.Element("sources")?.Elements("ref").Any(reference => (string?)reference.Attribute("target") == fallbackFinding) == true).Attribute("recorded_by"));
        Assert.AreEqual("transfer-recorder", (string?)source.Descendants("record").Single(r => (string?)r.Attribute("kind") == "handoff").Attribute("recorded_by"));
        Assert.AreEqual("transfer-recorder", (string?)target.Descendants("record").Single(r => (string?)r.Attribute("kind") == "handoff").Attribute("recorded_by"));
        Success("validate");
        carried.Element("options")!.Element("option")!.SetAttributeValue("id", "20000101-tampered-option");
        target.Parent!.Save(PathFor(Destination));
        Failure("IDEMPOTENCY_CONFLICT", [.. args, "--carry-findings"]);
    }

    [TestMethod]
    [DataRow("first\rsecond", "first\nsecond", null)]
    [DataRow("first\r\nsecond", "first\nsecond", null)]
    [DataRow("first\nsecond", "first\rsecond", null)]
    [DataRow("first\r\nsecond", "first\nsecond", "bb370b8b4e49c6bcaf8b8fe35a523c423a278c2395e6081b3273cad7290527a0")]
    [DataRow("first\r\nsecond", "first\rsecond", "e3df4ab165edda4bcb0830a2fa95747ef69f162c86d51fef6223fbb99dc58788")]
    public void Transfer_RejectsReplayWithDifferentSummaryLineEndings(string summary, string changedSummary, string? legacyHash)
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        var operation = Id("transfer-line-endings");
        string[] args = ["task", "transfer", "--iteration", Source, "--task", First, "--to-iteration", Destination,
            "--expected-revision", Revision(Source), "--expected-to-revision", Revision(Destination),
            "--successor-title", "Successor task", "--summary", summary, "--operation-id", operation,
            "--successor-id", "20000101-task-successor"];
        Success(args);
        if (legacyHash != null)
        {
            var document = XDocument.Load(PathFor(Source), LoadOptions.PreserveWhitespace);
            var receipt = document.Descendants("record").Single(record => (string?)record.Attribute("id") == operation + "-receipt");
            receipt.Element("index")!.Elements("term").Single(term => (string?)term.Attribute("key") == "request-sha256")
                .SetAttributeValue("value", legacyHash);
            File.WriteAllText(PathFor(Source), ManagedDocumentSerializer.Serialize(document));
        }
        var sourceBytes = File.ReadAllBytes(PathFor(Source));
        var destinationBytes = File.ReadAllBytes(PathFor(Destination));
        Assert.AreEqual("true", (string?)Success(args).Attribute("already_applied"));
        Assert.AreEqual(summary, Read(Destination).Element("task")!.Element("context")!.Element("summary")!.Value);

        var divergent = args.ToArray();
        divergent[Array.IndexOf(divergent, "--summary") + 1] = changedSummary;
        Failure("IDEMPOTENCY_CONFLICT", divergent);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(PathFor(Source)));
        CollectionAssert.AreEqual(destinationBytes, File.ReadAllBytes(PathFor(Destination)));
        Success("validate");
    }

    [TestMethod]
    [DataRow(FaultPhase.DuringMultiFileCommitAfterFirstFile)]
    [DataRow(FaultPhase.AfterPublishBeforeCleanup)]
    public void TransferRecoversBothDocumentsAfterInterruptedPublication(FaultPhase phase)
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        Finding(Source, First, "Open finding for recovery.");
        var workspace = Path.Combine(_root, ".dogdouspec");
        int sourceRevision = int.Parse(Revision(Source), CultureInfo.InvariantCulture);
        int destinationRevision = int.Parse(Revision(Destination), CultureInfo.InvariantCulture);
        var operation = Id("transfer-recovery");
        var (success, _, _) = TaskTransfer.Transfer(workspace, Source, First, Destination,
            sourceRevision, destinationRevision, operation, "20000101-recovery-successor",
            "Recovery successor", "Move open work", true, [],
            faultInjector: new TestFaultInjector(phase));
        Assert.IsFalse(success);
        var interruptedSource = File.ReadAllBytes(PathFor(Source));
        var interruptedTarget = File.ReadAllBytes(PathFor(Destination));
        var preview = TaskTransfer.Transfer(workspace, Source, First, Destination,
            sourceRevision, destinationRevision, operation, "20000101-recovery-successor",
            "Recovery successor", "Move open work", true, [], dryRun: true);
        Assert.IsFalse(preview.Success);
        CollectionAssert.AreEqual(interruptedSource, File.ReadAllBytes(PathFor(Source)));
        CollectionAssert.AreEqual(interruptedTarget, File.ReadAllBytes(PathFor(Destination)));

        var retry = TaskTransfer.Transfer(workspace, Source, First, Destination,
            sourceRevision, destinationRevision, operation, "20000101-recovery-successor",
            "Recovery successor", "Move open work", true, []);
        Assert.IsTrue(retry.Success, string.Join("; ", retry.Diagnostics.Select(d => d.Message)));
        Assert.IsTrue(retry.Envelope!.AlreadyApplied);
        var source = Read(Source);
        var target = Read(Destination);
        bool transferred = (string?)source.Element("task")!.Attribute("status") == "transferred";
        Assert.AreEqual(transferred, target.Elements("task").Any());
        if (transferred)
        {
            Assert.AreEqual(sourceRevision + 1, (int)source.Attribute("revision")!);
            Assert.AreEqual(destinationRevision + 1, (int)target.Attribute("revision")!);
            Assert.IsTrue(target.Descendants("record").Any(r => (string?)r.Attribute("kind") == "finding" &&
                (string?)r.Attribute("status") == "active"));
        }
        else
        {
            Assert.AreEqual(sourceRevision, (int)source.Attribute("revision")!);
            Assert.AreEqual(destinationRevision, (int)target.Attribute("revision")!);
        }
        Success("validate");
    }

    [TestMethod]
    [DataRow("--successor-title", "bad\u0001title")]
    [DataRow("--summary", "bad\u0001summary")]
    [DataRow("--origin", "bad\u0001origin")]
    [DataRow("--summary", "surrogate")]
    public void TransferInvalidText_ReturnsXmlDiagnosticWithoutWriting(string option, string value)
    {
        if (value == "surrogate") value = "bad\ud800summary";
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        var sourceBytes = File.ReadAllBytes(PathFor(Source));
        var destinationBytes = File.ReadAllBytes(PathFor(Destination));
        var args = new List<string> { "task", "transfer", "--iteration", Source, "--task", First,
            "--to-iteration", Destination, "--expected-revision", Revision(Source),
            "--expected-to-revision", Revision(Destination), "--successor-title", "Successor", "--summary", "Move work" };
        if (option == "--origin") args.AddRange([option, value]);
        else args[args.IndexOf(option) + 1] = value;
        var result = Run([.. args]);
        Assert.AreEqual(2, result.Code);
        Assert.AreEqual(string.Empty, result.Output);
        var diagnostic = XElement.Parse(result.Error);
        Assert.AreEqual("task transfer", (string?)diagnostic.Attribute("command"));
        Assert.AreEqual("INVALID_ARGUMENT", (string?)diagnostic.Element("diagnostic")!.Attribute("code"));
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(PathFor(Source)));
        CollectionAssert.AreEqual(destinationBytes, File.ReadAllBytes(PathFor(Destination)));
    }

    [TestMethod]
    public void TaskRecord_InvalidTextReturnsXmlDiagnosticWithoutWriting()
    {
        Create(Source);
        AddTask(Source, First);
        var before = File.ReadAllBytes(PathFor(Source));
        var result = Run("task", "record", "--iteration", Source, "--task", First, "--kind", "discussion", "--summary", "bad\u0001summary");
        Assert.AreEqual(2, result.Code, result.Error);
        Assert.AreEqual(string.Empty, result.Output);
        Assert.AreEqual("INVALID_ARGUMENT", (string?)XElement.Parse(result.Error).Element("diagnostic")!.Attribute("code"));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TaskRecord_ExplicitFractionalTimeKeepsReleasedReplayPrecision(bool rollsOver)
    {
        Create(Source);
        AddTask(Source, First);
        var operation = Id("explicit-record");
        var record = operation + "-record";
        var at = At();
        var explicitTime = at.Replace("Z", rollsOver ? ".99999999Z" : ".500Z");
        var expectedTime = rollsOver
            ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).AddSeconds(1).ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : at;
        var workspace = Path.Combine(_root, ".dogdouspec");
        var revision = int.Parse(Revision(Source), CultureInfo.InvariantCulture);
        var applied = TaskRecord.Record(workspace, First, "discussion", "Explicit record time.", Source, revision,
            occurredAt: explicitTime, operationId: operation, recordId: record);
        Assert.IsTrue(applied.Success, string.Join("; ", applied.Diagnostics.Select(d => d.Message)));
        var before = File.ReadAllBytes(PathFor(Source));
        Assert.AreEqual(expectedTime, (string?)Read(Source).Descendants("record").Single(r => (string?)r.Attribute("id") == record).Attribute("created_at"));
        var replay = TaskRecord.Record(workspace, First, "discussion", "Explicit record time.", Source, revision,
            occurredAt: explicitTime, operationId: operation, recordId: record);
        Assert.IsTrue(replay.Success, string.Join("; ", replay.Diagnostics.Select(d => d.Message)));
        Assert.IsTrue(replay.Envelope!.AlreadyApplied);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source)));
    }

    [TestMethod]
    public void Transfer_PreservesDocumentNodesAndWhitespaceInBothDocuments()
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        AddTask(Destination, Second, start: false);
        foreach (var iteration in new[] { Source, Destination })
        {
            var document = XDocument.Load(PathFor(iteration), LoadOptions.PreserveWhitespace);
            document.AddFirst(new XComment("Preserve this document comment."));
            document.Add(new XProcessingInstruction("fixture", "preserve-this"));
            document.Root!.Element("task")!.Element("rationale")!.Value = "  \t ";
            document.Save(PathFor(iteration));
        }
        Success("task", "transfer", "--iteration", Source, "--task", First, "--to-iteration", Destination,
            "--expected-revision", Revision(Source), "--expected-to-revision", Revision(Destination),
            "--successor-title", "Successor", "--summary", "Move work");
        foreach (var iteration in new[] { Source, Destination })
        {
            var document = XDocument.Load(PathFor(iteration), LoadOptions.PreserveWhitespace);
            Assert.AreEqual("Preserve this document comment.", document.Nodes().OfType<XComment>().Single().Value);
            Assert.AreEqual("preserve-this", document.Nodes().OfType<XProcessingInstruction>().Single().Data);
            Assert.IsTrue(document.Root!.Elements("task").All(t => t.Element("rationale")!.Value == "  \t "));
        }
        Success("validate");
    }

    [TestMethod]
    [DataRow("created_at", 0)]
    [DataRow("updated_at", 0)]
    [DataRow("created_at", 10)]
    [DataRow("updated_at", 10)]
    [DataRow("updated_at", -1)]
    public void ReviewNoteAndTransfer_PreserveFractionalTimestampLowerBounds(string lowerBoundAttribute, int futureMinutes)
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First, start: false);
        var document = Read(Source);
        var task = document.Element("task")!;
        var lowerBound = futureMinutes == -1
            ? new DateTimeOffset(9999, 12, 31, 23, 59, 59, 500, TimeSpan.Zero)
            : DateTimeOffset.Parse(At(), CultureInfo.InvariantCulture).AddMinutes(futureMinutes).AddMilliseconds(500);
        task.SetAttributeValue(lowerBoundAttribute, lowerBound.ToString("O", CultureInfo.InvariantCulture));
        document.Save(PathFor(Source));
        var clock = new TestClock(_start);
        var workspace = Path.Combine(_root, ".dogdouspec");
        var note = TaskReviewNote.Record(workspace, new TaskReviewNoteInput(First, "Review at the lower bound.", Source), clock: clock);
        Assert.IsTrue(note.Success, string.Join("; ", note.Diagnostics.Select(d => d.Message)));
        Assert.AreEqual(lowerBound, DateTimeOffset.Parse(note.Result!.OccurredAt, CultureInfo.InvariantCulture));
        Success("task", "start", "--iteration", Source, "--task", First);
        var transfer = TaskTransfer.Transfer(workspace, Source, First, Destination,
            int.Parse(Revision(Source), CultureInfo.InvariantCulture), int.Parse(Revision(Destination), CultureInfo.InvariantCulture),
            Id("fractional-transfer"), "20000101-fractional-successor", "Successor", "Move work", false, [], clock: clock);
        Assert.IsTrue(transfer.Success, string.Join("; ", transfer.Diagnostics.Select(d => d.Message)));
        Assert.AreEqual(lowerBound, DateTimeOffset.Parse((string)Read(Source).Element("task")!.Attribute("updated_at")!, CultureInfo.InvariantCulture));
        Assert.AreEqual(lowerBound, DateTimeOffset.Parse((string)Read(Destination).Element("task")!.Attribute("created_at")!, CultureInfo.InvariantCulture));
        Success("validate");
    }

    [TestMethod]
    [DataRow("T", ".", "5")]
    [DataRow("T", ".", "12345671")]
    [DataRow(" ", ".", "12345671")]
    [DataRow(" ", ",", "12345671")]
    public void FractionalReviewNote_DoesNotBlockSubsequentTaskLifecycle(string separator, string decimalSeparator, string fraction)
    {
        Create(Source);
        AddTask(Source, First, start: false);
        var at = At().Replace("Z", "." + fraction + "Z");
        string[] target = ["--iteration", Source, "--task", First];
        Failure("INVALID_ARGUMENT", ["task", "review", "record", .. target, "--summary", "Invalid time.",
            "--occurred-at", At().Replace("Z", ".100.900Z")]);
        Success(["task", "review", "record", .. target, "--summary", "Note with a fractional event time.",
            "--occurred-at", at.Replace("T", separator).Replace(".", decimalSeparator)]);
        var earlierFraction = fraction == "5" ? ".1Z" : ".12345670Z";
        Failure("INVALID_ARGUMENT", ["task", "start", .. target, "--occurred-at", At().Replace("Z", earlierFraction)]);
        Success(["task", "start", .. target]);
        Success(["task", "record", .. target, "--kind", "discussion", "--summary", "A follow-up record."]);
        var block = Success(["task", "block", .. target, "--summary", "Hold briefly."]);
        Success(["task", "resume", .. target, "--finding", (string)block.Element("record")!.Attribute("id")!, "--summary", "Ready."]);
        Success(["task", "finish", .. target]);
        var task = Read(Source).Element("task")!;
        Assert.AreEqual("done", (string?)task.Attribute("status"));
        Assert.AreEqual(at, (string?)task.Attribute("completed_at"));
        Success("validate");
    }

    [TestMethod]
    public void ReviewNote_UsesLatestSubTickBoundEvenInTheLastSecond()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        var document = Read(Source);
        var task = document.Element("task")!;
        const string lowerBound = "9999-12-31T23:59:59.99999991Z";
        task.SetAttributeValue("created_at", "9999-12-31T23:59:59.999999901Z");
        task.SetAttributeValue("updated_at", lowerBound);
        document.Save(PathFor(Source));
        var clock = new TestClock(DateTime.SpecifyKind(DateTime.MaxValue.AddSeconds(-30), DateTimeKind.Utc));
        var note = TaskReviewNote.Record(Path.Combine(_root, ".dogdouspec"), new TaskReviewNoteInput(First, "Latest exact time.", Source), clock: clock);
        Assert.IsTrue(note.Success, string.Join("; ", note.Diagnostics.Select(d => d.Message)));
        Assert.AreEqual(lowerBound, note.Result!.OccurredAt);
        Assert.AreEqual(lowerBound, (string?)Read(Source).Element("task")!.Attribute("updated_at"));
        Success("validate");
    }

    [TestMethod]
    public void TaskStart_TimezoneLessArgumentRetainsLocalTimeAndFraction()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        const string format = "yyyy-MM-ddTHH:mm:ss";
        const string fraction = ".12345671";
        var localSecond = DateTime.Now.AddSeconds(30).ToString(format, CultureInfo.InvariantCulture);
        var utcSecond = DateTimeOffset.Parse(localSecond, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
            .ToString(format, CultureInfo.InvariantCulture);
        Success("task", "start", "--iteration", Source, "--task", First, "--occurred-at", localSecond + fraction);
        Assert.AreEqual(utcSecond + fraction + "Z", (string?)Read(Source).Element("task")!.Attribute("updated_at"));
    }

    [TestMethod]
    public void ContextOverflow_CompactBlockersAndRecorderAndAdvisory()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        for (int n = 0; n < 3; n++)
            Finding(Source, First, "Fixture finding " + new string('x', 15000));
        var record = Success("task", "record", "--iteration", Source, "--task", First, "--kind", "completion", "--summary", "Evidence only",
            "--actor", "owner", "--recorded-by", "relay");
        var recordId = (string)record.Element("record")!.Attribute("id")!;
        var persisted = Read(Source).Descendants("record").Single(r => (string?)r.Attribute("id") == recordId);
        Assert.AreEqual("relay", (string?)persisted.Attribute("recorded_by"));
        Failure("INVALID_ARGUMENT", "task", "record", "--iteration", Source, "--task", First, "--kind", "attempt", "--summary", "Evidence", "--status", "active");
        var context = Success("task", "context", "--iteration", Source, "--task", First, "--no-history", "--max-bytes", "8000");
        Assert.AreEqual("false", (string?)context.Attribute("context_complete"));
        Assert.AreEqual("3", (string?)context.Element("essential")!.Element("blockers")!.Attribute("total"));
        Assert.IsTrue((int)context.Attribute("total_bytes")! <= 8000);
        Assert.IsNotNull(context.Descendants("full_context_command").SingleOrDefault());
        var full = Success("task", "context", "--iteration", Source, "--task", First, "--no-history", "--max-bytes", "100000");
        Assert.IsNull(full.Attribute("context_complete"));
        Assert.IsTrue(Success("validate").Elements("warning").Any(w => (string?)w.Attribute("code") == "OPEN_TASK_COMPLETION_RECORD"));
        Assert.IsTrue(Success("task", "next", "--iteration", Source).Elements("warning").Any(w => (string?)w.Attribute("task") == First));
    }

    [TestMethod]
    public void TaskUpdate_RequiresExplicitFindingResolutionBeforeDisposition()
    {
        Create(Source);
        AddTask(Source, First);
        var finding = Finding(Source, First, "Open finding.");
        var request = new XElement("task-update", new XAttribute("id", Id("cancel")), new XAttribute("transition", "cancel"),
            new XAttribute("actor", "agent"), new XAttribute("occurred_at", At()),
            new XElement("records", new XElement("record", new XAttribute("id", Id("decision")), new XAttribute("kind", "decision"),
                new XAttribute("status", "informational"), new XAttribute("actor", "agent"), new XAttribute("created_at", At()),
                new XElement("summary", "Explicit disposition."))));
        var before = File.ReadAllBytes(PathFor(Source));
        string[] Args() => ["task", "update", "--iteration", Source, "--task", First,
            "--expected-revision", Revision(Source), "--file", Request(request)];
        Failure("TASK_ACTIVE_FINDING_BLOCKS_COMPLETION", Args());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source)));
        request.AddFirst(new XElement("resolve-records", new XElement("record", new XAttribute("target", finding))));
        Success(Args());
        Assert.AreEqual("cancelled", (string?)Read(Source).Element("task")!.Attribute("status"));
    }

    [TestMethod]
    public void SplitCannotStrandAnActiveParentFinding()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        var finding = Finding(Source, First, "Unresolved parent finding.");
        var original = Read(Source).Element("task")!;
        XElement Subtask(string id)
        {
            var task = new XElement(original);
            task.SetAttributeValue("id", id);
            task.SetAttributeValue("created_at", At());
            task.SetAttributeValue("updated_at", At());
            task.Element("acceptance")!.Element("criterion")!.SetAttributeValue("id", id + "-done");
            task.Element("records")!.RemoveNodes();
            return task;
        }
        var split = new XElement("task-split", new XAttribute("id", Id("split")), new XAttribute("actor", "agent"),
            new XAttribute("occurred_at", At()),
            new XElement("parent_disposition", new XAttribute("transition", "supersede"), new XAttribute("rationale", "Split work"),
                new XElement("record", new XAttribute("id", Id("split-decision")), new XAttribute("kind", "decision"),
                    new XAttribute("status", "informational"), new XAttribute("actor", "agent"), new XAttribute("created_at", At()),
                    new XElement("summary", "Split work."))),
            new XElement("subtasks", Subtask("20000101-subtask-first"), Subtask("20000101-subtask-second")));
        string[] Args() => ["task", "split", "--iteration", Source, "--task", First,
            "--expected-revision", Revision(Source), "--file", Request(split)];
        var before = File.ReadAllBytes(PathFor(Source));
        Failure("TASK_ACTIVE_FINDING_BLOCKS_COMPLETION", Args());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source)));
        Success("task", "record", "--iteration", Source, "--task", First, "--kind", "resolution", "--summary", "Reviewed resolution",
            "--resolve", finding);
        Success(Args());
        Assert.AreEqual(3, Read(Source).Elements("task").Count());
    }

    [TestMethod]
    public void LinkedCheckoutAdvisoryDoesNotDiscloseMetadataOrRedirect()
    {
        var workspace = Path.Combine(_root, ".dogdouspec");
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        var diagnostic = WorkspaceDiscovery.GetSelectionAdvisory(workspace);
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", diagnostic?.Code);
        Assert.IsFalse(diagnostic!.Message.Contains("synthetic-metadata", StringComparison.Ordinal));
        var alternate = WorkspaceDiscovery.GetSelectionAdvisory(workspace, Path.Combine(_root, "unavailable"));
        Assert.AreEqual("WORKSPACE_HOME_MISMATCH", alternate?.Code);
        Assert.IsFalse(alternate!.Message.Contains(_root, StringComparison.Ordinal));
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalDirectory = Environment.CurrentDirectory;
        var originalHome = Environment.GetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE");
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Environment.CurrentDirectory = _root;
            Environment.SetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE", null);
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Assert.AreEqual(0, Program.Main(["workspace", "discover", "--format", "xml"]));
            Assert.AreEqual("workspace", XElement.Parse(stdout.ToString()).Name.LocalName);
            StringAssert.Contains(stderr.ToString(), "LINKED_CHECKOUT_WORKSPACE");
            Assert.IsFalse(stderr.ToString().Contains("synthetic-metadata", StringComparison.Ordinal));
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Environment.CurrentDirectory = originalDirectory;
            Environment.SetEnvironmentVariable("DOGDOUSPEC_HOME_WORKSPACE", originalHome);
        }
    }

    [TestMethod]
    public void ConfirmationSchemaDiagnosticExplainsRequestOrder()
    {
        Create(Source);
        var request = Confirmation(Source, "replan");
        request.Add(new XElement("rationale", "Fixture rationale"));
        request.Add(new XElement("acceptance", new XElement("criterion", new XAttribute("target", "20000101-criterion"),
            new XAttribute("decision", "waived"))));
        Failure("rationale follows acceptance", "iteration", "confirm", "--file", Request(request));
    }

    [TestMethod]
    public void UncommentedConfirmationTemplate_PassesPreflightAndConfirmationWithWaiverAndRecorder()
    {
        Create(Source);
        AddTask(Source, First);
        Success("task", "finish", "--iteration", Source, "--task", First);
        var spec = Read(Source, "spec.xml");
        var requirementId = (string)spec.Element("product")!.Element("requirements")!.Element("requirement")!.Attribute("id")!;
        var criterionId = (string)spec.Element("product")!.Element("acceptance")!.Element("criterion")!.Attribute("id")!;
        if (spec.Element("design") == null)
            spec.Element("confirmations")!.AddBeforeSelf(new XElement("design", new XElement("overview", "Fixture design."),
                new XElement("boundaries"), new XElement("decisions")));
        var decisions = spec.Element("design")!.Element("decisions")!;
        decisions.Add(new XElement("decision", new XAttribute("id", "20000101-design-replace"), new XAttribute("status", "proposed"),
            new XElement("index", new XElement("summary", "Fixture design.")), new XElement("rationale", "Fixture rationale.")));
        spec.Save(PathFor(Source, "spec.xml"));
        var template = XElement.Parse(EmbeddedResources.GetTemplateText("iteration.confirmation")!);
        foreach (var comment in template.Nodes().OfType<XComment>().ToArray())
        {
            if (comment.Value.TrimStart().StartsWith('<'))
                comment.ReplaceWith(XElement.Parse("<sections>" + comment.Value + "</sections>").Elements().ToArray());
        }
        template.Element("questions")!.Remove(); // Feature iterations have no research questions.
        template.SetAttributeValue("iteration", Source);
        template.SetAttributeValue("id", Id("template-confirmation"));
        template.SetAttributeValue("expected_spec_revision", Revision(Source, "spec.xml"));
        template.SetAttributeValue("expected_tasks_revision", Revision(Source));
        template.SetAttributeValue("decided_at", At());
        template.SetAttributeValue("recorded_by", "relay");
        template.Element("requirements")!.Element("requirement")!.SetAttributeValue("target", requirementId);
        template.Element("acceptance")!.Element("criterion")!.SetAttributeValue("target", criterionId);
        template.Element("acceptance")!.Element("criterion")!.SetAttributeValue("decision", "waived");
        var workspace = Path.Combine(_root, ".dogdouspec");
        var before = File.ReadAllBytes(PathFor(Source, "spec.xml"));
        var (ok, _, diagnostics) = MutationPreflight.Preflight(workspace, template.ToString());
        Assert.IsTrue(ok, string.Join("; ", diagnostics.Select(d => d.Message)));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(PathFor(Source, "spec.xml")));
        Success("iteration", "confirm", "--file", Request(template));
        var confirmed = Read(Source, "spec.xml");
        Assert.AreEqual("completed", (string?)confirmed.Attribute("status"));
        Assert.AreEqual("accepted", (string?)confirmed.Descendants("decision").Single(d => (string?)d.Attribute("id") == "20000101-design-new").Attribute("status"));
        var history = confirmed.Element("confirmations")!.Elements("confirmation").Last();
        Assert.AreEqual("relay", (string?)history.Attribute("recorded_by"));
        Assert.AreEqual("waived", (string?)confirmed.Element("product")!.Element("acceptance")!.Element("criterion")!.Attribute("decision"));
        Assert.AreEqual(template.Element("rationale")!.Value, history.Element("rationale")!.Value);
        Success("validate");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void InvalidFormat_ReportsAllParseErrorsWithoutUnhandledException(bool unknownFlag, bool equalsFormat)
    {
        string[] extra = unknownFlag ? ["--unknown-flag"] : [];
        string[] format = equalsFormat ? ["--format=bogus"] : ["--format", "bogus"];
        var result = RunImplicit(["task", "next", .. extra, .. format]);
        Assert.AreEqual(2, result.Code, result.Error);
        Assert.AreEqual("", result.Output);
        Assert.IsFalse(result.Error.Contains("Unhandled CLI error", StringComparison.Ordinal));
        StringAssert.Contains(result.Error, "INVALID_ARGUMENT");
        StringAssert.Contains(result.Error, "Argument 'bogus' not recognized");
        StringAssert.Contains(result.Error, "'xml'");
        StringAssert.Contains(result.Error, "'human'");
        if (unknownFlag)
            StringAssert.Contains(result.Error, "Unrecognized command or argument '--unknown-flag'");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UnknownCommand_RespectsExplicitHumanFormat(bool equalsFormat)
    {
        string[] format = equalsFormat ? ["--format=human"] : ["--format", "human"];
        var result = RunImplicit(["nonexistent", .. format]);
        Assert.AreEqual(2, result.Code, result.Error);
        Assert.AreEqual("", result.Output);
        StringAssert.Contains(result.Error, "[ERROR] INVALID_ARGUMENT");
        StringAssert.Contains(result.Error, "nonexistent");
        Assert.IsFalse(result.Error.Contains("Unhandled CLI error", StringComparison.Ordinal));
        Assert.IsFalse(result.Error.Contains("<?xml", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LinkedCheckoutSchemaShow_DoesNotEmitWorkspaceAdvisory()
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        var result = RunImplicit(["schema", "show", "--name", "spec"]);
        Assert.AreEqual(0, result.Code, result.Error);
        Assert.AreEqual("schema", XDocument.Parse(result.Output).Root!.Name.LocalName);
        Assert.AreEqual("", result.Error);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LinkedCheckoutQueryWarnings_AreOneXmlDocument(bool equalsFormat)
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        string[] format = equalsFormat ? ["--format=xml"] : ["--format", "xml"];
        var result = RunImplicit(["query", "--document", "backlog.xml", "--xpath", "/backlog/missing", "--warn-empty", .. format]);
        Assert.AreEqual(0, result.Code, result.Error);
        Assert.AreEqual("results", XElement.Parse(result.Output).Name.LocalName);
        Assert.IsTrue(result.Error.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n", StringComparison.Ordinal));
        Assert.IsFalse(result.Error.Contains('\r'));
        var warnings = XDocument.Parse(result.Error).Root!;
        Assert.AreEqual("diagnostics", warnings.Name.LocalName);
        CollectionAssert.AreEquivalent(ExpectedSelectionWarnings,
            warnings.Elements("diagnostic").Select(d => (string)d.Attribute("code")!).ToArray());
        var human = RunImplicit(["query", "--document", "backlog.xml", "--xpath", "/backlog/missing", "--warn-empty", "--format=human"]);
        Assert.AreEqual(0, human.Code, human.Error);
        StringAssert.Contains(human.Error, "EMPTY_QUERY_RESULT");
        StringAssert.Contains(human.Error, "LINKED_CHECKOUT_WORKSPACE");
        Assert.IsFalse(human.Error.Contains("<?xml", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LinkedCheckoutTemplateAndSkillCommands_DoNotEmitWorkspaceAdvisory()
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        foreach (var args in new string[][]
        {
            ["template", "list", "--format=xml"],
            ["template", "show", "--name", "iteration.create"],
            ["skill", "guide", "--format=xml"],
            ["skill", "status", "--format=xml"]
        })
        {
            var result = RunImplicit(args);
            Assert.AreEqual(0, result.Code, result.Error);
            Assert.AreEqual("", result.Error);
        }
    }

    [TestMethod]
    [DataRow("Fixture warning.", 0)]
    [DataRow("<incomplete", 0)]
    [DataRow(" \t\n", 0)]
    [DataRow("<other>Fixture warning.</other>\n", 0)]
    [DataRow("Fixture command failure.\n", 4)]
    public void WorkspaceAdvisory_PreservesUnrelatedStderrAndExitCode(string commandStderr, int commandExitCode)
    {
        var command = new RootCommand();
        var format = new Option<string>("--format");
        format.AcceptOnlyFromAmong("xml", "human");
        command.Add(format);
        command.SetAction(_ =>
        {
            Console.Out.Write("Fixture output.\n");
            Console.Error.Write(commandStderr);
            return commandExitCode;
        });
        string[] args = ["--format", "xml"];
        var parse = command.Parse(args);
        Assert.AreEqual(0, parse.Errors.Count);
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var code = Program.Invoke(parse, args, Diagnostic.Warning("LINKED_CHECKOUT_WORKSPACE", "Verify fixture workspace."));
            Assert.AreEqual(commandExitCode, code);
            Assert.AreEqual("Fixture output.\n", output.ToString());
            var stderr = error.ToString();
            Assert.IsTrue(stderr.StartsWith(commandStderr, StringComparison.Ordinal));
            if (commandExitCode == 0)
            {
                StringAssert.Contains(stderr, "\n[WARNING] LINKED_CHECKOUT_WORKSPACE:");
                Assert.IsFalse(stderr.Contains("<?xml", StringComparison.Ordinal));
            }
            else
                Assert.AreEqual(commandStderr, stderr);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [TestMethod]
    public void WorkspaceSelection_UsesParsedOptionsAndSkipsHelpAndInit()
    {
        Create(Source);
        AddTask(Source, First);
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        foreach (var operation in new[] { "status", "diff", "sync" })
        {
            string[] version = operation == "sync" ? ["--expected-version", "1.0"] : [];
            var schema = RunImplicit(["schema", operation, .. version, "--format=xml"]);
            Assert.AreEqual(0, schema.Code, schema.Error);
            Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", (string?)XElement.Parse(schema.Error).Element("diagnostic")!.Attribute("code"));
        }
        var record = RunImplicit(["task", "record", "--iteration", Source, "--task", First,
            "--kind", "discussion", "--summary", "contains --workspace-root", "--format=xml"]);
        Assert.AreEqual(0, record.Code, record.Error);
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", (string?)XElement.Parse(record.Error).Element("diagnostic")!.Attribute("code"));
        var explicitRoot = RunImplicit(["workspace", "discover", "--workspace-root=" + _root, "--format=xml"]);
        Assert.AreEqual(0, explicitRoot.Code, explicitRoot.Error);
        Assert.AreEqual("", explicitRoot.Error);
        foreach (var args in new string[][] { ["workspace"], ["task"], ["schema"], ["workspace", "discover", "--help"] })
        {
            var help = RunImplicit(args);
            Assert.IsFalse(help.Error.Contains("LINKED_CHECKOUT_WORKSPACE", StringComparison.Ordinal));
            if (args.Contains("--help", StringComparer.Ordinal))
            {
                Assert.AreEqual(0, help.Code, help.Error);
                Assert.AreEqual("", help.Error);
            }
        }
        var nested = Directory.CreateDirectory(Path.Combine(_root, "subproject")).FullName;
        var init = RunImplicit(["workspace", "init", "--format=xml"], nested);
        Assert.AreEqual(0, init.Code, init.Error);
        Assert.AreEqual("", init.Error);
        Assert.IsTrue(Directory.Exists(Path.Combine(nested, ".dogdouspec")));
    }

    [TestMethod]
    public void LinkedCheckoutUnlockRecoveryWarnings_AreOneXmlDocument()
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        var recovery = Directory.CreateDirectory(Path.Combine(_root, ".dogdouspec", "_tmp", "create_fixture")).FullName;
        File.WriteAllText(Path.Combine(recovery, "marker.xml"), "<invalid-marker />");
        var result = RunImplicit(["workspace", "unlock", "--format=xml"]);
        Assert.AreEqual(0, result.Code, result.Error);
        Assert.IsTrue(result.Error.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n", StringComparison.Ordinal));
        Assert.IsFalse(result.Error.Contains('\r'));
        var warnings = XDocument.Parse(result.Error).Root!.Elements("diagnostic").ToArray();
        Assert.AreEqual(2, warnings.Length);
        Assert.IsTrue(warnings.Any(d => (string?)d.Attribute("code") == "RECOVERY_FAILED"));
        Assert.IsTrue(warnings.Any(d => (string?)d.Attribute("code") == "LINKED_CHECKOUT_WORKSPACE"));
    }

    [TestMethod]
    public void Transfer_PreservesDependencyRelationsAndNarrowestScopesAndCanonicalOrigins()
    {
        Create(Source);
        Create(Destination);
        AddTask(Source, First);
        AddTask(Destination, Second, start: false);
        var destinationSpec = Read(Destination, "spec.xml");
        var requirement = (string)destinationSpec.Descendants("requirement").First().Attribute("id")!;
        var source = Read(Source);
        XElement Ref(string target, string scope, string? relation) => new("ref", new XAttribute("target", target),
            new XAttribute("scope", scope), relation == null ? null : new XAttribute("relation", relation));
        source.Element("task")!.Element("origin")!.AddAfterSelf(new XElement("dependencies",
            Ref(Second, "project", "depends-on"), Ref(requirement, "project", "related-to"), Ref(Source, "iteration", "supports")));
        source.Save(PathFor(Source));
        var operation = Id("dependencies-transfer");
        const string successor = "20000101-dependency-successor";
        string[] args = ["task", "transfer", "--iteration", Source, "--task", First, "--to-iteration", Destination,
            "--expected-revision", Revision(Source), "--expected-to-revision", Revision(Destination),
            "--successor-title", "Successor", "--summary", "Move work", "--operation-id", operation, "--successor-id", successor];
        Failure("INVALID_ARGUMENT", [.. args, "--recorded-by", "invalid recorder"]);
        Success([.. args, "--origin", requirement, requirement]);
        Assert.AreEqual("true", (string?)Success([.. args, "--origin", requirement]).Attribute("already_applied"));
        var task = Read(Destination).Elements("task").Single(t => (string?)t.Attribute("id") == successor);
        var refs = task.Element("dependencies")!.Elements("ref").ToArray();
        CollectionAssert.AreEqual(ExpectedDependencyScopes, refs.Select(r => (string)r.Attribute("scope")!).ToArray());
        CollectionAssert.AreEqual(ExpectedDependencyRelations, refs.Select(r => (string)r.Attribute("relation")!).ToArray());
        Assert.AreEqual(1, task.Element("origin")!.Elements().Count());
        Success("validate");
    }

    [TestMethod]
    [DataRow("cancelled")]
    [DataRow("transferred")]
    [DataRow("superseded")]
    public void CompletionRejectsLegacyFindingsOnAllTerminalTasks(string status)
    {
        Create(Source);
        AddTask(Source, First);
        Finding(Source, First, "Legacy stranded finding.");
        var legacy = Read(Source);
        legacy.Element("task")!.SetAttributeValue("status", status);
        legacy.Save(PathFor(Source));
        var readiness = Success("iteration", "readiness", "--iteration", Source, "--phase", "completion");
        Assert.AreEqual("false", (string?)readiness.Attribute("technically_ready"));
        Assert.IsTrue(readiness.Descendants("check").Any(c => (string?)c.Attribute("name") == "active_findings" && (string?)c.Attribute("result") == "failed"));
        Assert.IsTrue(readiness.Descendants("dimension").Any(c => (string?)c.Attribute("name") == "unresolved_findings" && (string?)c.Attribute("status") == "failed"));
        Failure("ITERATION_COMPLETION_PREDICATE_FAILED", "iteration", "confirm", "--file", Request(Confirmation(Source, "complete")));
    }

    [TestMethod]
    public void BlockReturnsFindingReceipt_UsableByResume()
    {
        Create(Source);
        AddTask(Source, First);
        var result = Success("task", "block", "--iteration", Source, "--task", First, "--summary", "Waiting for review.");
        Assert.AreEqual("task block", (string?)result.Attribute("command"));
        var receipt = result.Element("record")!;
        Assert.AreEqual(First, (string?)receipt.Attribute("task"));
        Assert.AreEqual(Source + "/tasks.xml", (string?)receipt.Attribute("document"));
        Success("task", "resume", "--iteration", Source, "--task", First, "--finding", (string)receipt.Attribute("id")!, "--summary", "Review complete.");
        Assert.AreEqual("in-progress", (string?)Read(Source).Element("task")!.Attribute("status"));
        Success("validate");
    }

    [TestMethod]
    public async Task TaskRecords_RealProcessRedirectedBytesRoundTripStrictUtf8AndRedirectedInput()
    {
        Create(Source);
        AddTask(Source, First);
        const string summary = "Evidence — 中文 café ✓";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DogdouSpec.slnx"))) directory = directory.Parent;
        Assert.IsNotNull(directory);
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var cli = Path.Combine(directory.FullName, "src", "DogdouSpec.Cli", "bin", configuration, "net10.0", "dogdouspec.dll");
        async Task<XElement> RunProcess(string[] arguments, string? input = null)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = _root
            };
            foreach (var argument in new[] { cli }.Concat(arguments).Concat(["--workspace-root", _root, "--format", "xml"]))
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            using var stdout = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(stdout);
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                if (input != null)
                    await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                await copy;
                Assert.AreEqual(0, process.ExitCode, await error);
                var xml = new UTF8Encoding(false, true).GetString(stdout.ToArray());
                StringAssert.Contains(xml, "encoding=\"utf-8\"");
                return XElement.Parse(xml);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        var recordId = Id("unicode-evidence");
        var request = new XElement("task-update", new XAttribute("id", Id("unicode-update")),
            new XAttribute("actor", "agent"), new XAttribute("occurred_at", At()),
            new XElement("records", new XElement("record", new XAttribute("id", recordId), new XAttribute("kind", "discussion"),
                new XAttribute("status", "informational"), new XAttribute("actor", "agent"), new XAttribute("created_at", At()),
                new XElement("summary", summary))));
        await RunProcess(["task", "update", "--iteration", Source, "--task", First, "--expected-revision", Revision(Source), "--stdin"], request.ToString());
        var records = await RunProcess(["task", "records", "--iteration", Source, "--task", First]);
        Assert.AreEqual(summary, records.Descendants("record").Single(r => (string?)r.Attribute("id") == recordId).Element("summary")!.Value);
        Assert.AreEqual(summary, Read(Source).Descendants("record").Single(r => (string?)r.Attribute("id") == recordId).Element("summary")!.Value);
    }

    [TestMethod]
    public void TaskNextTaskFilter_ScopesBothCompletionAndStalenessWarnings()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        AddTask(Source, Second, start: false);
        foreach (var task in new[] { First, Second })
            Success("task", "record", "--iteration", Source, "--task", task, "--kind", "completion", "--summary", "Evidence only.");
        var fixture = Read(Source);
        foreach (var task in fixture.Elements("task"))
            task.SetAttributeValue("updated_at", _start.AddDays(-30).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        fixture.Save(PathFor(Source));
        var result = Success("task", "next", "--iteration", Source, "--task", First, "--stale-days", "7");
        var warnings = result.Elements("warning").ToArray();
        Assert.AreEqual(2, warnings.Length);
        Assert.IsTrue(warnings.All(w => (string?)w.Attribute("task") == First));
        Assert.IsTrue(warnings.Any(w => (string?)w.Attribute("code") == "OPEN_TASK_COMPLETION_RECORD"));
        Assert.IsTrue(warnings.Any(w => (string?)w.Attribute("code") == "STALE_OPEN_TASK"));
    }

    [TestMethod]
    public void LegacyActiveEvidenceAndStaleTaskAreAdvisoryOnly()
    {
        Create(Source);
        AddTask(Source, First, start: false);
        var legacy = Read(Source);
        var task = legacy.Element("task")!;
        var old = _start.AddDays(-30).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        task.SetAttributeValue("created_at", old);
        task.SetAttributeValue("updated_at", old);
        task.Element("records")!.Add(new XElement("record", new XAttribute("id", "20000101-legacy-evidence"),
            new XAttribute("kind", "verification"), new XAttribute("status", "active"), new XAttribute("created_at", old),
            new XAttribute("actor", "agent"), new XElement("summary", "Legacy evidence.")));
        legacy.Save(PathFor(Source));
        var validation = Success("validate", "--stale-days", "7");
        Assert.AreEqual("true", (string?)validation.Attribute("valid"));
        Assert.IsTrue(validation.Elements("warning").Any(w => (string?)w.Attribute("code") == "UNINTERPRETED_ACTIVE_RECORD"));
        Assert.IsTrue(validation.Elements("warning").Any(w => (string?)w.Attribute("code") == "STALE_OPEN_TASK"));
        Assert.IsTrue(Success("task", "next", "--iteration", Source, "--stale-days", "7")
            .Elements("warning").Any(w => (string?)w.Attribute("code") == "STALE_OPEN_TASK"));
        Success("task", "record", "--iteration", Source, "--task", First, "--kind", "discussion", "--summary", "Unrelated new history.");
        Assert.AreEqual("pending", (string?)Read(Source).Element("task")!.Attribute("status"));
    }
}
