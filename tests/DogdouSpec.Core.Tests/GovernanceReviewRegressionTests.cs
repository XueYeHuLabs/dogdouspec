using System.Globalization;
using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Iterations;
using DogdouSpec.Core.Tasks;
using DogdouSpec.Core.Time;
using DogdouSpec.Core.Validation;
using DogdouSpec.Core.Workspace;

namespace DogdouSpec.Core.Tests;

[TestClass]
public sealed class GovernanceReviewRegressionTests
{
    private const string Iteration = "20000101-fixture";
    private const string First = "20000102-task-first";
    private const string Second = "20000102-task-second";
    private string _root = null!;
    private string _workspace = null!;
    private readonly TestClock _clock = new(new DateTime(2000, 1, 2, 0, 0, 0, DateTimeKind.Utc));
    private string TasksPath => Path.Combine(_workspace, Iteration, "tasks.xml");

    [TestMethod]
    public void TaskClockSkew_UsesExactLimitWithoutOverflowingTheLastSecond()
    {
        const string subTickTime = "9999-12-31T23:59:59.99999991Z";
        var request = new XElement("task-update", new XAttribute("occurred_at", subTickTime));
        var max = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
        var clock = new TestClock(max - TaskTimestampPolicy.AllowedClockSkew);
        var diagnostic = TaskTimestampPolicy.ValidateRequest(request, clock, "tasks.xml");
        Assert.AreEqual(DiagnosticCodes.InvalidArgument, diagnostic?.Code);

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.IsNull(TaskTimestampPolicy.ValidateRequest(request, clock, "tasks.xml"));
    }

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "governance-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var (initialized, workspace, error) = WorkspaceInitializer.Initialize(_root, _root);
        Assert.IsTrue(initialized, error?.Message);
        _workspace = workspace;
        var (created, _, diagnostics) = IterationCreator.Create(_workspace, Iteration, "feature", _clock,
            activate: true, criteria: ["Fixture behavior is verified."]);
        Assert.IsTrue(created, string.Join("; ", diagnostics.Select(d => d.Message)));
        AddTask(First, "alpha");
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    private void AddTask(string id, string? agent = null)
    {
        var input = new QuickTaskInput("Fixture task", ["src/example.cs"], "Behavior is verified.", "Exercise behavior.",
            [], [], [], Iteration, null, false, false, id, "20000102T000000Z-quick-" + id, Agent: agent);
        var (ok, _, _, diagnostics) = TaskQuick.Create(_workspace, input, _clock);
        Assert.IsTrue(ok, string.Join("; ", diagnostics.Select(d => d.Message)));
    }

    private static XElement Record(string id, string kind, string status, string summary) => new("record",
        new XAttribute("id", id), new XAttribute("kind", kind), new XAttribute("status", status), new XAttribute("actor", "agent"),
        new XAttribute("created_at", "2000-01-02T00:00:00Z"), new XElement("summary", summary));

    [TestMethod]
    [DataRow("verification")]
    [DataRow("completion")]
    [DataRow("attempt")]
    public void ProspectiveWithoutExpectedRevision_RejectsNewUninterpretedActiveRecords(string kind)
    {
        var before = File.ReadAllBytes(TasksPath);
        var candidate = XDocument.Load(TasksPath);
        candidate.Root!.Element("task")!.Element("records")!.Add(Record("20000102-new-record", kind, "active", "Fixture evidence."));
        var result = SchemaValidator.ValidateProspective(_workspace,
            [new ProspectiveDocument(Iteration + "/tasks.xml", candidate.ToString(), ExpectedRevision: null)]);
        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Diagnostics.Any(d => d.Code == DiagnosticCodes.InvalidArgument && d.Message.Contains("active lifecycle", StringComparison.Ordinal)));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(TasksPath));
        candidate.Root.Element("task")!.Element("records")!.Elements("record").Last().SetAttributeValue("status", "informational");
        Assert.IsTrue(SchemaValidator.ValidateProspective(_workspace,
            [new ProspectiveDocument(Iteration + "/tasks.xml", candidate.ToString(), ExpectedRevision: null)]).IsValid);
    }

    [TestMethod]
    public void TaskNextWarnings_RespectTaskAndAgentFiltersAndFreezeClockAtAssessment()
    {
        AddTask(Second, "beta");
        var fixture = XDocument.Load(TasksPath);
        foreach (var task in fixture.Root!.Elements("task"))
            task.Element("records")!.Add(Record((string)task.Attribute("id")! + "-completion", "completion", "informational", "Evidence only."));
        fixture.Save(TasksPath);
        _clock.Advance(TimeSpan.FromDays(6));
        var (ok, early, diagnostics) = TaskNext.SelectNext(_workspace, Iteration, requestedTaskId: First, staleDays: 7, clock: _clock);
        Assert.IsTrue(ok, string.Join("; ", diagnostics.Select(d => d.Message)));
        var earlyXml = early!.ToXmlString();
        Assert.IsFalse(earlyXml.Contains("STALE_OPEN_TASK", StringComparison.Ordinal));
        Assert.AreEqual(1, XElement.Parse(earlyXml).Elements("warning").Count());
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual(earlyXml, early.ToXmlString());
        Assert.IsFalse(early.ToHumanString().Contains("STALE_OPEN_TASK", StringComparison.Ordinal));
        foreach (var filter in new[] { "task", "agent" })
        {
            var (selected, result, errors) = TaskNext.SelectNext(_workspace, Iteration,
                agentFilter: filter == "agent" ? "alpha" : null, requestedTaskId: filter == "task" ? First : null, staleDays: 7, clock: _clock);
            Assert.IsTrue(selected, string.Join("; ", errors.Select(d => d.Message)));
            var warnings = XElement.Parse(result!.ToXmlString()).Elements("warning").ToArray();
            Assert.AreEqual(2, warnings.Length);
            Assert.IsTrue(warnings.All(w => (string?)w.Attribute("task") == First));
            StringAssert.Contains(result.ToHumanString(), "STALE_OPEN_TASK");
            Assert.IsFalse(result.ToHumanString().Contains(Second, StringComparison.Ordinal));
        }
        var validation = SchemaValidator.Validate(_workspace, staleDays: 7, clock: _clock);
        Assert.AreEqual(2, validation.Diagnostics.Count(d => d.Code == "STALE_OPEN_TASK"));
        _clock.Advance(TimeSpan.FromDays(-1));
        Assert.IsFalse(SchemaValidator.Validate(_workspace, staleDays: 7, clock: _clock).Diagnostics.Any(d => d.Code == "STALE_OPEN_TASK"));
    }

    [TestMethod]
    public void CompactBlockerSummary_UsesFirstNonemptyLineAndTrimmedRetryTask()
    {
        var fixture = XDocument.Load(TasksPath);
        var finding = Record("20000102-finding", "finding", "active", "\n \r\n  Blocker overview  \r\nAdditional details.");
        finding.Add(new XElement("context", new string('x', 16000)));
        fixture.Root!.Element("task")!.Element("records")!.ReplaceNodes(finding);
        fixture.Save(TasksPath);
        var (ok, result, diagnostics) = TaskContextQuery.Query(_workspace, "  " + First + "  ", Iteration, maxBytes: 8000, noHistory: true, clock: _clock);
        Assert.IsTrue(ok, string.Join("; ", diagnostics.Select(d => d.Message)));
        var xml = XElement.Parse(result!.ToXmlString());
        Assert.AreEqual("false", (string?)xml.Attribute("context_complete"));
        Assert.AreEqual("true", (string?)xml.Attribute("truncated"));
        Assert.AreEqual("Blocker overview", xml.Descendants("blocker").Single().Element("summary")!.Value);
        StringAssert.Contains(result.ToHumanString(), "Blocker overview");
        StringAssert.Contains(result.FullContextCommand!, "--task " + First + " --iteration");
        var (full, complete, _) = TaskContextQuery.Query(_workspace, First, Iteration, maxBytes: 40000, noHistory: true, clock: _clock);
        Assert.IsTrue(full);
        Assert.IsFalse(complete!.CompactBlockers);

        var noHistory = new TaskContextResult
        {
            CompactBlockers = true, Truncated = true, ActiveBlockers = result.ActiveBlockers,
            TotalBlockers = 1, FullContextCommand = result.FullContextCommand
        };
        var noHistoryXml = XElement.Parse(noHistory.ToXmlString());
        Assert.AreEqual("true", (string?)noHistoryXml.Attribute("truncated"));
        Assert.AreEqual("false", (string?)noHistoryXml.Attribute("context_complete"));
        Assert.AreEqual("false", (string?)noHistoryXml.Element("supplemental")!.Attribute("truncated"));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void SelectionAdvisory_NormalizesTrailingSeparatorsAndStopsAtNearestGitEntry(int separatorCount)
    {
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: ../synthetic-metadata");
        var slash = new string(Path.DirectorySeparatorChar, separatorCount);
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", WorkspaceDiscovery.GetSelectionAdvisory(_workspace + slash, _workspace + slash)?.Code);
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", WorkspaceDiscovery.GetSelectionAdvisory(_workspace + slash, _workspace)?.Code);
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", WorkspaceDiscovery.GetSelectionAdvisory(_workspace, _root + slash)?.Code);
        var nested = Directory.CreateDirectory(Path.Combine(_root, "subproject", ".dogdouspec")).FullName;
        Assert.AreEqual("LINKED_CHECKOUT_WORKSPACE", WorkspaceDiscovery.GetSelectionAdvisory(nested + slash)?.Code);
        Assert.AreEqual("WORKSPACE_HOME_MISMATCH", WorkspaceDiscovery.GetSelectionAdvisory(nested + slash, _workspace + slash)?.Code);
        Directory.CreateDirectory(Path.Combine(_root, "subproject", ".git"));
        Assert.IsNull(WorkspaceDiscovery.GetSelectionAdvisory(nested + slash));
        Assert.IsNull(WorkspaceDiscovery.GetSelectionAdvisory(nested, nested + slash));
    }

    [TestMethod]
    public void SuccessfulValidation_RendersEveryWarningInBothFormats()
    {
        var result = new ValidationResult(true, "workspace", 0, [],
            [Diagnostic.Warning("SYNTHETIC_ADVISORY", "Review fixture state."), Diagnostic.Error("SYNTHETIC_ERROR", "Excluded from success warnings.")]);
        var warning = XElement.Parse(result.ToSuccessXmlString()).Elements("warning").Single();
        Assert.AreEqual("SYNTHETIC_ADVISORY", (string?)warning.Attribute("code"));
        StringAssert.Contains(result.ToSuccessHumanString(), "SYNTHETIC_ADVISORY");
        Assert.IsFalse(result.ToSuccessHumanString().Contains("SYNTHETIC_ERROR", StringComparison.Ordinal));
    }
}
