using System.Xml;
using System.Xml.Linq;
using DogdouSpec.Core.Append;
using DogdouSpec.Core.Diagnostics;
using DogdouSpec.Core.Security;
using DogdouSpec.Core.Serialization;
using DogdouSpec.Core.Time;
using DogdouSpec.Core.Transactions;
using DogdouSpec.Core.Validation;

namespace DogdouSpec.Core.Tasks;

public static class TaskTransfer
{
    public static (bool Success, MutationEnvelope? Envelope, IReadOnlyList<Diagnostic> Diagnostics) Transfer(
        string workspaceRoot, string fromIteration, string taskId, string toIteration,
        int expectedFromRevision, int expectedToRevision, string operationId, string successorId,
        string successorTitle, string summary, bool carryFindings, IReadOnlyList<string> origins,
        string actor = "agent", IClock? clock = null, IFaultInjector? faultInjector = null, bool dryRun = false,
        string? recordedBy = null)
    {
        clock ??= SystemClock.Instance;
        if (fromIteration == toIteration || expectedFromRevision <= 0 || expectedToRevision <= 0 ||
            new[] { fromIteration, toIteration, taskId, operationId, successorId }.Any(id => !ProjectSemanticIndex.IsValidTimeFirstId(id)) ||
            !ProjectSemanticIndex.IsValidToken(actor) || (recordedBy != null && !ProjectSemanticIndex.IsValidToken(recordedBy)) ||
            string.IsNullOrWhiteSpace(successorTitle) || string.IsNullOrWhiteSpace(summary))
            return Failure(DiagnosticCodes.InvalidArgument, "Transfer requires distinct iterations, exact positive revisions, valid IDs and attribution tokens, a successor title, and a summary.");
        try
        {
            XmlConvert.VerifyXmlChars(successorTitle);
            XmlConvert.VerifyXmlChars(summary);
        }
        catch (XmlException)
        {
            return Failure(DiagnosticCodes.InvalidArgument, "Transfer text contains unsupported XML characters.");
        }
        if (origins.Any(origin => !ProjectSemanticIndex.IsValidTimeFirstId(origin)))
            return Failure(DiagnosticCodes.InvalidArgument, "Destination origins must use the time-first ID grammar.");
        if (dryRun && WorkspaceTransactionCommitter.GetDryRunBlocker(workspaceRoot) is { } blocker)
            return (false, null, new[] { blocker });
        var (safe, securityError) = PathSecurity.VerifyWorkspaceDirectorySecurity(workspaceRoot);
        if (!safe || securityError != null) return (false, null, new[] { securityError! });
        if (!dryRun)
        {
            var (inspected, pending, inspectionError) = StartupRecovery.InspectPending(workspaceRoot);
            if (!inspected || inspectionError != null) return (false, null, new[] { inspectionError! });
            if (pending)
            {
                var (acquired, recoveryLock, lockError) = WorkspaceLock.Acquire(workspaceRoot);
                if (!acquired || recoveryLock == null) return (false, null, new[] { lockError! });
                using (recoveryLock)
                {
                    var (recovered, recoveryError) = StartupRecovery.Run(workspaceRoot);
                    if (!recovered || recoveryError != null) return (false, null, new[] { recoveryError! });
                }
            }
        }
        var (loaded, index, diagnostics) = ProjectSemanticIndex.LoadConsistent(workspaceRoot, preserveWhitespace: true);
        if (!loaded || index == null) return (false, null, diagnostics);
        var fromPath = $"{fromIteration}/tasks.xml";
        var toPath = $"{toIteration}/tasks.xml";
        XDocument? Document(string path) => index.LoadedDocuments.FirstOrDefault(x => x.Document.RelativePath == path).XDoc;
        var fromDoc = Document(fromPath);
        var toDoc = Document(toPath);
        var fromSpec = Document($"{fromIteration}/spec.xml")?.Root;
        var toSpec = Document($"{toIteration}/spec.xml")?.Root;
        if (fromDoc?.Root == null || toDoc?.Root == null || fromSpec == null || toSpec == null)
            return Failure(DiagnosticCodes.DocumentNotFound, "Both iterations must have managed specification and task documents.");
        fromDoc = new XDocument(fromDoc);
        toDoc = new XDocument(toDoc);
        var fromRoot = fromDoc.Root!;
        var toRoot = toDoc.Root!;
        if (!int.TryParse((string?)fromRoot.Attribute("revision"), out var fromRev) ||
            !int.TryParse((string?)toRoot.Attribute("revision"), out var toRev) ||
            !int.TryParse((string?)fromSpec.Attribute("revision"), out var fromSpecRevision) ||
            !int.TryParse((string?)toSpec.Attribute("revision"), out var toSpecRevision))
            return Failure(DiagnosticCodes.InvalidArgument, "Iteration documents must have valid revisions.");
        if ((string?)fromSpec.Attribute("status") is not ("active" or "replanning") ||
            (string?)toSpec.Attribute("status") is not ("active" or "replanning" or "draft"))
            return Failure(DiagnosticCodes.TaskTransitionConflict, "Transfer requires an active or replanning source and a nonterminal destination.");
        var source = fromRoot.Elements("task").SingleOrDefault(t => (string?)t.Attribute("id") == taskId);
        if (source == null) return Failure(DiagnosticCodes.ResourceNotFound, "Source task was not found.", fromPath);
        var distinctOrigins = origins.Distinct(StringComparer.Ordinal).ToArray();
        var request = new XElement("transfer", new XAttribute("from", fromIteration), new XAttribute("task", taskId),
            new XAttribute("to", toIteration), new XAttribute("successor", successorId),
            new XAttribute("actor", actor), new XAttribute("carry", carryFindings),
            recordedBy == null ? null : new XAttribute("recorded_by", recordedBy),
            new XElement("title", successorTitle), new XElement("summary", summary),
            distinctOrigins.Select(o => new XElement("origin", o)));
        var fingerprint = RequestFingerprint.Canonical(request);
        var receiptId = operationId + "-receipt";
        var successorReceiptId = operationId + "-successor-receipt";
        var successorOperationId = operationId + "-successor";
        MutationRecord[] TransferRecords(int findingCount) =>
        [
            new(successorReceiptId, successorId, toPath),
            new(receiptId, taskId, fromPath),
            .. Enumerable.Range(1, findingCount).Select(n => new MutationRecord($"{operationId}-finding-{n}", successorId, toPath))
        ];
        var receipt = source.Element("records")?.Elements("record").SingleOrDefault(r => (string?)r.Attribute("id") == receiptId);
        var successor = toRoot.Elements("task").SingleOrDefault(t => (string?)t.Attribute("id") == successorId);
        if (receipt != null)
        {
            var stored = (string?)receipt.Element("index")?.Elements("term").SingleOrDefault(t =>
                (string?)t.Attribute("key") == "request-sha256")?.Attribute("value");
            // The title is checked against the successor below for both receipt formats.
            if (stored != fingerprint && (receipt.Element("summary")?.Value != summary ||
                !RequestFingerprint.MatchesLegacy(request, stored)))
                return Failure(DiagnosticCodes.IdempotencyConflict, "Transfer operation ID was already used with different intent.");
            if (fromRev != expectedFromRevision + 1 || toRev != expectedToRevision + 1)
                return Failure(DiagnosticCodes.RevisionConflict, "Transfer has already been applied but document revisions have drifted.");
            var carriedIds = receipt.Element("sources")?.Elements("ref")
                .Where(r => (string?)r.Attribute("scope") == "document")
                .Select(r => (string)r.Attribute("target")!).ToArray() ?? [];
            var successorRecords = successor?.Element("records")?.Elements("record").ToArray() ?? [];
            var sourceRecordsOnReplay = source.Element("records")?.Elements("record").ToArray() ?? [];
            var carriedMatch = carriedIds.Select((oldId, i) =>
            {
                var old = sourceRecordsOnReplay.SingleOrDefault(r => (string?)r.Attribute("id") == oldId && (string?)r.Attribute("status") == "superseded");
                var carried = successorRecords.SingleOrDefault(r => (string?)r.Attribute("id") == $"{operationId}-finding-{i + 1}");
                return old != null && carried != null && GenericAppender.AreElementsCanonicallyEqual(carried,
                    CreateCarriedFinding(old, operationId, i + 1, actor, recordedBy, (string)receipt.Attribute("created_at")!));
            }).All(x => x);
            if ((string?)source.Attribute("status") != "transferred" || (string?)receipt.Attribute("operation_id") != operationId ||
                (string?)receipt.Attribute("recorded_by") != recordedBy ||
                successor == null || (string?)successor.Attribute("status") != "pending" ||
                successor.Element("title")?.Value != successorTitle || !carriedMatch ||
                TaskFindingPolicy.ActiveFindings(successor).Count() != carriedIds.Length ||
                successor.Element("records")?.Elements("record").Any(r => (string?)r.Attribute("id") == successorReceiptId &&
                    (string?)r.Attribute("operation_id") == successorOperationId && (string?)r.Attribute("recorded_by") == recordedBy) != true)
                return Failure(DiagnosticCodes.IdempotencyConflict, "Transfer operation ID was already used with different effects.");
            return (true, new MutationEnvelope("task transfer", new[] { new MutatedDocument(fromPath, fromRev), new MutatedDocument(toPath, toRev) },
                alreadyApplied: true, dryRun: dryRun, records: TransferRecords(carriedIds.Length)), Array.Empty<Diagnostic>());
        }
        if (index.OperationReceiptsById.ContainsKey(operationId) || index.OperationReceiptsById.ContainsKey(successorOperationId) ||
            index.ObjectsById.ContainsKey(successorId))
            return Failure(DiagnosticCodes.IdempotencyConflict, "Transfer operation or successor ID is already in use.");
        if (fromRev != expectedFromRevision || toRev != expectedToRevision)
            return Failure(DiagnosticCodes.RevisionConflict, "Source or destination task revision does not match the expected revision.");
        if (TaskDependencyGate.IsTerminalStatus((string?)source.Attribute("status") ?? "pending"))
            return Failure(DiagnosticCodes.TaskImmutable, "Source task is terminal.", fromPath);

        var active = TaskFindingPolicy.ActiveFindings(source).ToArray();
        if (active.Length > 0 && !carryFindings)
            return Failure(DiagnosticCodes.TaskActiveFindingBlocksCompletion, "Source task has active findings. Resolve them first or explicitly request --carry-findings.", fromPath);
        var approved = toSpec.Element("product")?.Element("requirements")?.Elements("requirement")
            .Where(r => (string?)r.Attribute("status") == "approved").Select(r => (string?)r.Attribute("id")).ToHashSet(StringComparer.Ordinal);
        if (distinctOrigins.Any(o => approved?.Contains(o) != true))
            return Failure(DiagnosticCodes.OwnerDecisionRequired, "Every explicit destination origin must be an approved requirement.", toPath);
        var time = TaskTimestampPolicy.AutomaticMutationTime(source, clock.UtcNow).Utc;
        XElement Ref(string target, string relation = "related-to") => new("ref", new XAttribute("scope", "project"),
            new XAttribute("target", target), new XAttribute("relation", relation));
        XElement Record(string id, string operation, string kind, string status, string text) => new("record",
            new XAttribute("id", id), new XAttribute("operation_id", operation), new XAttribute("kind", kind),
            new XAttribute("status", status), new XAttribute("created_at", time), new XAttribute("actor", actor),
            recordedBy == null ? null : new XAttribute("recorded_by", recordedBy),
            new XElement("summary", text));
        var sourceRecords = source.Element("records")!;
        var destRecords = new XElement("records");
        var sourceReceipt = Record(receiptId, operationId, "handoff", "informational", summary);
        sourceReceipt.AddFirst(new XElement("index", new XElement("summary", "Task transfer receipt."),
            new XElement("term", new XAttribute("key", "request-sha256"), new XAttribute("value", fingerprint))));
        sourceReceipt.Add(new XElement("sources", Ref(successorId), active.Select(old =>
            new XElement("ref", new XAttribute("scope", "document"),
                new XAttribute("target", (string)old.Attribute("id")!), new XAttribute("relation", "related-to")))));
        sourceRecords.Add(sourceReceipt);
        var destReceipt = Record(successorReceiptId, successorOperationId, "handoff", "informational", summary);
        destReceipt.Add(new XElement("sources", Ref(taskId)));
        destRecords.Add(destReceipt);
        for (int n = 0; n < active.Length; n++)
        {
            var old = active[n];
            var finding = CreateCarriedFinding(old, operationId, n + 1, actor, recordedBy, time);
            destRecords.Add(finding);
            old.SetAttributeValue("status", "superseded");
        }
        var constraints = new XElement(source.Element("constraints")!);
        int constraintIndex = 0;
        foreach (var c in constraints.Elements("constraint")) c.SetAttributeValue("id", $"{successorId}-constraint-{++constraintIndex}");
        var acceptance = new XElement(source.Element("acceptance")!);
        int criterionIndex = 0;
        foreach (var c in acceptance.Elements("criterion"))
        {
            c.SetAttributeValue("id", $"{successorId}-criterion-{++criterionIndex}");
            c.SetAttributeValue("status", "pending");
        }
        var dependencies = source.Element("dependencies") is { } d
            ? new XElement("dependencies", d.Elements("ref").Select(r =>
            {
                var target = (string)r.Attribute("target")!;
                var reference = Ref(target, (string?)r.Attribute("relation") ?? "depends-on");
                if (index.ObjectsById.TryGetValue(target, out var objects) && objects.Count == 1)
                    reference.SetAttributeValue("scope", objects[0].Document.RelativePath == toPath ? "document" :
                        objects[0].Document.IterationId == toIteration ? "iteration" : "project");
                return reference;
            })) : null;
        var origin = distinctOrigins.Length == 0
            ? new XElement("origin", new XElement("ref", new XAttribute("scope", "iteration"), new XAttribute("target", toIteration), new XAttribute("relation", "supports")))
            : new XElement("origin", distinctOrigins.Select(o => new XElement("ref", new XAttribute("scope", "iteration"), new XAttribute("target", o), new XAttribute("relation", "implements"))));
        var newTask = new XElement("task", new XAttribute("id", successorId), new XAttribute("status", "pending"),
            new XAttribute("created_at", time), new XAttribute("updated_at", time),
            source.Attribute("agent") is { } agent ? new XAttribute(agent) : null,
            new XElement("index", new XElement("summary", successorTitle)),
            new XElement("title", successorTitle), new XElement(source.Element("objective")!), new XElement(source.Element("rationale")!),
            new XElement(source.Element("scope")!), origin, dependencies, constraints, acceptance,
            new XElement("context", new XElement("summary", summary)),
            source.Element("review") is { } review ? new XElement("review", new XAttribute("required", (string)review.Attribute("required")!)) : null,
            destRecords);
        source.SetAttributeValue("status", "transferred");
        source.SetAttributeValue("updated_at", time);
        StatusTermHelper.SynchronizeStatusTerm(source, "transferred");
        toRoot.Add(newTask);
        fromRoot.SetAttributeValue("revision", fromRev + 1);
        toRoot.SetAttributeValue("revision", toRev + 1);
        var operations = new[]
        {
            new TransactionDocumentOperation(fromPath, ManagedDocumentSerializer.Serialize(fromDoc), fromRev, fromRev + 1),
            new TransactionDocumentOperation(toPath, ManagedDocumentSerializer.Serialize(toDoc), toRev, toRev + 1)
        };
        var (success, envelope, errors) = WorkspaceTransactionCommitter.Commit(workspaceRoot, "task transfer", operations, clock, faultInjector,
            correlationId: operationId, readPreconditions: new[] { new TransactionReadPrecondition($"{fromIteration}/spec.xml", fromSpecRevision),
                new TransactionReadPrecondition($"{toIteration}/spec.xml", toSpecRevision) }, dryRun: dryRun);
        return success && envelope != null
            ? (true, new MutationEnvelope("task transfer", envelope.Documents, envelope.AlreadyApplied, envelope.DryRun,
                records: TransferRecords(active.Length)), errors)
            : (false, null, errors);
    }

    private static XElement CreateCarriedFinding(XElement source, string operationId, int number, string actor, string? recordedBy, string time)
    {
        var id = $"{operationId}-finding-{number}";
        var recorder = (string?)source.Attribute("recorded_by") ?? recordedBy;
        var finding = new XElement("record", new XAttribute("id", id), new XAttribute("operation_id", operationId + "-successor"),
            new XAttribute("kind", "finding"), new XAttribute("status", "active"), new XAttribute("created_at", time), new XAttribute("actor", actor),
            recorder == null ? null : new XAttribute("recorded_by", recorder),
            source.Elements().Where(e => e.Name.LocalName is "index" or "summary" or "context" or "options" or "impact" or "outcome" or "checks")
                .Select(e => new XElement(e)),
            new XElement("sources", new XElement("ref", new XAttribute("scope", "project"),
                new XAttribute("target", (string)source.Attribute("id")!), new XAttribute("relation", "related-to"))));
        int optionIndex = 0;
        foreach (var option in finding.Element("options")?.Elements("option") ?? [])
            option.SetAttributeValue("id", $"{id}-option-{++optionIndex}");
        return finding;
    }

    private static (bool, MutationEnvelope?, IReadOnlyList<Diagnostic>) Failure(string code, string message, string? document = null) =>
        (false, null, new[] { Diagnostic.Error(code, message, document) });
}
